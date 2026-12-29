// Compare the same five synthetic utterances, never across different seeds.
// Inputs are a disabled fast run, an enabled fast run and a paced queue run.
import { readFileSync } from 'node:fs'
import { basename } from 'node:path'
import assert from 'node:assert/strict'

const paths = process.argv.slice(2)
assert.equal(paths.length, 3, 'expected baseline, review, queue logs')
const gaps = [0, 200, 450, 650, 750]
const expected = '打开设置不对改成打开帮助'
const runs = paths.map((path, mode) => {
  const lines = readFileSync(path,'utf8').trim().split(/\r?\n/)
  const footer = /^matched=(\d)\/5 duplicates=0 elapsedMs=\d+ workerExit=0 workerJoinMs=\d+$/.exec(lines.pop())
  assert(footer && lines.length === gaps.length, 'missing clean decoder exit or wrong sample count')
  const rows = lines.map((line, i) => {
    assert(line.startsWith(i+' '))
    const r = Object.fromEntries(line.split(' ').slice(1).map(x => x.split('=')))
    assert.equal(r.expected, expected)
    assert.equal(r.gapMs, String(gaps[i]))
    assert.equal(+r.pcmBytes,115384+32*gaps[i])
    assert.equal(r.delayed,'0')
    assert.equal(r.stopConflicts,'0')
    assert.equal(r.firstControl,'-')
    assert.equal(+r.finalTailMs >= 0, mode === 2)
    assert.equal(+r.pcmTailMs >= 0, mode !== 2)
    const trace = r.trace.split('|')
    const only = key => {
      const events = trace.filter(t => t.startsWith(key+':'))
      assert(events.length <= 1, 'duplicate '+key)
      return events[0]?.slice(key.length+1).split('/')
    }
    assert(!only('navigation') && !only('endpoint') && !only('check'), 'unexpected endpoint or diagnostic probe')
    const [primary, count, minimum] = only('decoder')
    const review = only('correction'), cost = only('reviewMs')
    assert.equal(Boolean(review), Boolean(cost))
    if (!mode) assert(!review, 'baseline must not include a review')
    const hit = r.actual === expected
    assert(hit || r.actual.startsWith('HOLD:'), 'unexpected action '+r.actual)
    if (hit && +minimum < .70) {
      assert.equal(primary.replace('部队','不对'),expected)
      assert.equal(r.partials.split('|').at(-1),expected)
      assert.equal(count,'7')
      const parts = only('words')[0].split(',').map(w=>w.split('~'))
      assert.deepEqual(parts.map(p=>p[0]),['打开','设置',primary.slice(4,6),'改','成','打开','帮助'])
      assert(parts.every(([,s],j)=>+s<=1 && (j===2 ? +s>0 && +s<.70 : +s>=.90)))
      assert(review && review[0]===expected.slice(4) && review[1]==='6' && +review[2]>=.95 && +review[2]<=1)
      assert(cost[0]==='ms' && cost[1]==='3000' && +cost[2]>=0)
    }
    return {r, hit, minimum, score:review?.[2] ?? '-', ms:cost ? +cost[2] : '-'}
  })
  assert.equal(rows.filter(row=>row.hit).length,+footer[1])
  console.log(basename(path),footer[1]+'/5')
  return rows
})
console.log('id gapMs base fast queued minWord reviewScore reviewMs finalTailMs')
let last=0
for (let i=0;i<gaps.length;i++) {
  const [base,fast,queued] = runs.map(rows=>rows[i])
  const {r,minimum,score,ms} = queued
  assert(+r.sourceRound>last && +r.sourceRound<=4096 && +r.sourceRound%12===9)
  last=+r.sourceRound
  for(const run of [base,fast]) {
    assert.equal(run.r.sourceRound,r.sourceRound)
    assert.equal(run.r.noise,r.noise)
  }
  console.log(last,r.gapMs,...[base,fast,queued].map(row=>row.hit?'hit':'hold'),minimum,score,ms,r.finalTailMs)
}
console.log('queue backlog episodes',runs[2].at(-1).r.backlogEpoch,'peakMs',runs[2].at(-1).r.peakQueueMs)
if(runs.slice(1).some(rows=>rows.some(row=>!row.hit))) process.exitCode=1
