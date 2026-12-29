// Audit completed basic PCM fixtures across separate capture processes.
// Never add their durations together or use this as continuous-run evidence.
import { readFileSync } from 'node:fs'
import { basename } from 'node:path'

const [start, end, ...logs] = process.argv.slice(2)
if (!logs.length || !Number.isInteger(+start) || !Number.isInteger(+end) ||
    +start < 1 || +start > +end || +end > 4096)
  throw Error('Usage: node windows/bench/coverage.mjs first last log1 [log2 ...]')

let next = +start, duplicates = 0, interrupted = 0
const misses = new Map()
for (const path of logs) {
  const rows = readFileSync(path, 'utf8').trim().split(/\r?\n/)
  let hits = 0, repeated = 0, count = 0
  const first = next
  for (const line of rows) {
    if (!/^\d+ /.test(line)) break
    const [index, ...tokens] = line.split(' ')
    const r = Object.fromEntries(tokens.map(token => token.split('=')))
    if (+index !== count || +r.sourceRound !== next || next > +end ||
        r.expected !== ['停止','打开设置','关闭麦克风'][(next-1)%3] ||
        +r.noise !== [0,140,300,480][Math.floor((next-1)/3)%4] ||
        r.selected !== undefined || r.maskedStops !== undefined || r.maskedMute !== undefined ||
        r.actual === undefined || !/^\d+$/.test(r.peakFrames) || !/^\d+$/.test(r.drainMs))
      throw Error('Expected consecutive unmodified queue sample ' + next + ' in ' + basename(path))
    if (r.actual === r.expected) hits++
    else misses.set(next, [r.expected, r.actual || '(empty)'])
    if (r.actual.includes('|')) repeated++
    count++
    next++
  }
  const footer = rows[count] ?? ''
  const finished = /^matched=(\d+)\/(\d+) duplicates=(\d+) elapsedMs=\d+(?: workerExit=0 workerJoinMs=(\d+))?$/.exec(footer)
  if(finished?.[4]!==undefined&&!rows[0]?.includes(' workerPid='))throw Error('Unexpected worker footer')
  const abort = /^aborted=(\d+) .* sourceRound=(\d+)(?: |$)/.exec(footer)
  if (!count || (!finished && !abort)) throw Error('Missing terminal record, check live process: ' + basename(path))
  if (finished && (rows.length !== count+1 || +finished[1] !== hits || +finished[2] !== count || +finished[3] !== repeated))
    throw Error('Inconsistent totals: ' + basename(path))
  if (abort) {
    if (+abort[1] !== count || +abort[2] !== next || rows.slice(count+1).some(line=>/^(?:\d+ |matched=|aborted=)/.test(line)))
      throw Error('Invalid interruption: ' + basename(path))
    interrupted++
  }
  duplicates += repeated
  console.log(basename(path), first+'-'+(next-1), hits+'/'+count, abort?'aborted at '+next:'finished')
}
const completed=next-start
console.log('fixture coverage only', completed+'/'+(end-start+1), 'matched', (completed-misses.size)+'/'+completed,
  'duplicates', duplicates, 'processes', logs.length, 'interruptions', interrupted)
for (const [source, [expected, actual]] of misses) console.log('mismatch', source, expected, actual)
if (next <= +end) console.log('uncovered', next+'-'+end)
if (next <= +end || duplicates || misses.size || interrupted) process.exitCode=1
