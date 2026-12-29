// Compare two paired runs of the web search probe. No records are
// discarded, including missing finals, duplicate results and held text.
import { readFileSync } from "node:fs";
import { strict as assert } from "node:assert";

function load(name, mode) {
  assert.match(name, /^windows-web-search-voice-timing-(?:natural|trial)-\d+\.log$/);
  const read = f => readFileSync(new URL("../../test-output/" + f, import.meta.url), "utf8").replace(/^\uFEFF/, "");
  const note = read(name);
  assert.ok(note.includes("web endpoint=" + mode + " "));
  const path = note.match(/extended-queue-worker-cases-blas1-search-(natural|trial)-[\d-]+\.log/);
  assert.equal(path?.[1], mode);
  const lines = read(path[0]).trim().split(/\r?\n/);
  const stats = lines.pop();
  const summary = stats.match(/^matched=(\d+)\/(\d+) duplicates=(\d+) elapsedMs=\d+ workerExit=0 workerJoinMs=(\d+)$/);
  assert.equal(+summary?.[2], lines.length, stats);
  const rows = lines.map((line, index) => {
    assert.ok(line.startsWith(index + " "));
    const fields = Object.fromEntries(line.split(" ").slice(1).map(item => item.split("=")));
    const times = fields.partialMs.split(",").filter(Boolean).map(Number);
    const words = fields.partials.split("|").filter(Boolean);
    assert.equal(times.length, words.length);
    assert.ok(times.every((value, i) => Number.isFinite(value) && (!i || value >= times[i - 1])));
    const round = +fields.sourceRound;
    const key = (round - 1) % 12 + 1;
    const code = fields.searchEnd.split("/");
    const armed = code[0] !== "-";
    if (armed) {
      assert.equal(code[0], mode);
      assert.ok(+code[1] >= 850 && +code[2] >= 300);
      assert.ok(code[3]);
      assert.equal(code.length, mode === "trial" ? 8 : 4);
    }
    const end = Math.floor(+fields.pcmBytes / 32);
    const lastPartial = times.length ? times.at(-1) - end : null;
    const delay = +fields.finalTailMs;
    const afterPartial = fields.actual && times.length ? delay - lastPartial : null;
    const exact = fields.actual === fields.expected;
    return { ...fields, round, key, code, armed, times, lastPartial, delay, afterPartial, exact };
  });
  assert.equal(rows.filter(r => r.exact).length, +summary[1]);
  assert.equal(rows.filter(r => r.actual.includes("|")).length, +summary[3]);
  console.log(mode, path[0], stats);
  return { rows, app: note.match(/assembly SHA256=([A-F0-9]{64})/)?.[1],
    driver: note.match(/driver SHA256=([A-F0-9]{64})/)?.[1] };
}

function median(values) {
  const sorted = [...values].filter(x => x != null).sort((a,b) => a - b);
  const n = sorted.length;
  return n ? (sorted[(n - 1) >> 1] + sorted[n >> 1]) / 2 : "-";
}

const a = load(process.argv[2], "natural");
const b = load(process.argv[3], "trial");
assert.ok(a.app && a.driver);
assert.equal(a.app, b.app);
assert.equal(a.driver, b.driver);
console.log("app", a.app, "driver", a.driver);
assert.equal(a.rows.length, b.rows.length);
const pairs = a.rows.map((old, i) => {
  const run = b.rows[i];
  for (const field of ["sourceRound", "noise", "expected", "pcmBytes", "gapMs"]) assert.equal(old[field], run[field], field);
  assert.ok(i === 0 || old.round > a.rows[i - 1].round);
  const issue = [];
  if (!old.actual || !run.actual || old.actual.includes("|") || run.actual.includes("|")) issue.push("missing-or-split");
  if (+old.delayed || +run.delayed) issue.push("delayed");
  if (+old.stopConflicts || +run.stopConflicts) issue.push("stop-conflict");
  if (old.actual !== run.actual) issue.push("changed");
  if (old.firstControl !== run.firstControl) issue.push("control-changed");
  if (old.firstControl !== "-" && +run.controlMs > +old.controlMs + 150) issue.push("control-slower");
  if ([7,10,12].includes(run.key) && !run.firstControl.startsWith("stop")) issue.push("no-stop");
  if (run.armed && ![1,3].includes(run.key)) issue.push("premature");
  if (run.armed && (run.code[7] !== "agree" || !run.exact)) issue.push("unconfirmed");
  const delta = old.delay - run.delay;
  if (delta < -150) issue.push("final-slower");
  console.log("case=" + run.round, "noise=" + run.noise, "gap=" + (run.gapMs || 0),
    "base=" + old.actual, "trial=" + run.actual, "candidate=" + old.searchEnd, "probe=" + run.searchEnd,
    "tail=" + old.delay + "/" + run.delay, "saved=" + delta, "lastPartial=" + old.lastPartial + "/" + run.lastPartial,
    "control=" + old.firstControl + "/" + run.firstControl, "controlMs=" + old.controlMs + "/" + run.controlMs, "flags=" + (issue.join(",") || "-"));
  return {old, run, delta, issue};
});
for(const [label, subset] of Object.entries({
  all: pairs, simple: pairs.filter(p => [1,3].includes(p.run.key)),
  triggered: pairs.filter(p => p.run.armed), pauses: pairs.filter(p => +p.run.gapMs > 0),
  interruptions: pairs.filter(p => [7,10,12].includes(p.run.key))
})) {
  console.log(label, "n=" + subset.length,
    "medianFinalMs=" + median(subset.map(p => p.old.delay)) + "/" + median(subset.map(p => p.run.delay)),
    "medianSavedMs=" + median(subset.map(p => p.delta)),
    "medianAfterPartialMs=" + median(subset.map(p => p.old.afterPartial)) + "/" + median(subset.map(p => p.run.afterPartial)),
    "flagged=" + subset.filter(p => p.issue.length).length);
}
const flagged = pairs.filter(p => p.issue.length).map(p => p.run.round);
console.log("flaggedCases=" + (flagged.join(",") || "-"), "bench-only");
if (flagged.length || !pairs.some(p => p.run.armed)) process.exitCode = 1;
