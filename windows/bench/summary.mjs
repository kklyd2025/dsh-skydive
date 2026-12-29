import { readFileSync, statSync } from 'node:fs'

const path = process.argv[2]
const stopPcm = process.argv.slice(3).find(v=>v.startsWith('--stop-pcm='))?.slice('--stop-pcm='.length)
const throughArg = process.argv.slice(3).find(v => v.startsWith('--through='))
if(stopPcm!==undefined&&(!stopPcm||!throughArg))throw Error('Use --stop-pcm=<original basic fixture> only with --soak --through')
const through = throughArg ? Number(throughArg.slice('--through='.length)) : undefined
if (throughArg && (!process.argv.includes('--soak') || !Number.isSafeInteger(through) || through<1 || through>4096))
  throw Error('--through requires --soak and the last basic sample number, 1 to 4096')
const raw = readFileSync(path, 'utf8')
// An active writer can be partway through appending the next row. Never
// advance the checkpoint from an unterminated row or assume a live run died.
const footerPattern=/^matched=(\d+)\/(\d+) duplicates=(\d+) elapsedMs=(\d+)(?: workerExit=0 workerJoinMs=(\d+))?$/
const lines = (throughArg && !raw.endsWith('\n') && !footerPattern.test(raw.split('\n').at(-1))
  ? raw.slice(0,raw.lastIndexOf('\n')+1) : raw).trim().split(/\r?\n/)
if (lines[0]?.startsWith('cycle=')) {
  if (process.argv.length !== 3) throw Error('Offline model lifetimes are separate from queue and transcript runs')
  const detailed=lines[1]?.startsWith('cycle=1 phase=verified ')
  const worker=lines[0].includes(' workerPid=')
  const checksResources=lines.some(line=>line.includes(' closedResources='))
  const stages=detailed?['before','verified','library','model','loaded','decoded','recognizerFreed','disposed']:
    ['before','loaded','decoded','disposed']
  const stride=stages.length+1
  const count = (lines.length-1)/stride
  if (!Number.isInteger(count) || count<1 || count>32 || lines.at(-1)!=='lifetime='+count+'/'+count+' exact='+count+'/'+count)
    throw Error('Incomplete release or recognition')
  const metrics=['privateMiB','workingMiB','managedKiB','handles','threads']
  const counters=['elapsedMs','cpuMs','fullGC']
  const cycles=[]
  let previous
  for(let i=0;i<count;i++){
    const cycle=stages.map((phase,j)=>{
      const row=Object.fromEntries(lines[i*stride+j].split(' ').map(field=>field.split('=')))
      if (+row.cycle!==i+1 || row.phase!==phase) throw Error('Wrong model lifetime order')
      for(const key of [...metrics,...counters]){
        if(!/^\d+$/.test(row[key]) || !Number.isSafeInteger(+row[key])) throw Error('Invalid '+key)
        row[key]=Number(row[key])
      }
      if(previous&&counters.some(key=>row[key]<previous[key])) throw Error('Counter decreased in cycle '+(i+1))
      previous=row
      return row
    })
    if(lines[(i+1)*stride-1]!=='cycle='+(i+1)+' released=True finals=1 actual=停止') throw Error('Unexpected terminal state for cycle '+(i+1))
    if(worker){
      const [before,loaded,decoded,disposed]=cycle
      if(checksResources&&(disposed.closedResources!=='4'||cycle.slice(0,-1).some(r=>r.closedResources!==undefined)))
        throw Error('Missing decoder resource release in cycle '+(i+1))
      if(detailed || before.workerPid!=='0'||before.workerExit!=='-'||
         !/^[1-9]\d*$/.test(loaded.workerPid)||loaded.workerPid!==decoded.workerPid||
         loaded.workerExit!=='-'||decoded.workerExit!=='-'||disposed.workerExit!=='0'||disposed.workerPid!=='0')
        throw Error('Decoder process not started and cleanly joined in cycle '+(i+1))
      for(const key of ['workerPrivateMiB','workerWorkingMiB','workerHandles','workerCpuMs']){
        if(before[key]!=='0'||disposed[key]!=='0'||![loaded,decoded].every(r=>/^[1-9]\d*$/.test(r[key])))
          throw Error('Invalid decoder measurement '+key)
      }
      console.log('decoder cycle',i+1,'pid',loaded.workerPid,'decoded privateMiB',decoded.workerPrivateMiB,
        'workingMiB',decoded.workerWorkingMiB,'handles',decoded.workerHandles,'exit',disposed.workerExit)
      if(lines[1].includes(' verifyMs=')||loaded.verifyMs!==undefined){
        const stages=['verify','library','model','recognizer','parser']
        let outside=loaded.elapsedMs-before.elapsedMs
        const costs=stages.map(key=>{
          const wall=loaded[key+'Ms'],cpu=loaded[key+'CpuMs']
          if(!/^\d+$/.test(wall)||!/^\d+$/.test(cpu))throw Error('Missing decoder load stage '+key)
          outside-=Number(wall)
          return key+'='+wall+'/'+cpu
        })
        if(outside<0)throw Error('Decoder stages longer than entire startup')
        console.log('startup wallMs/cpuMs',...costs,'otherWallMs='+outside)
      }
    }else if(cycle.some(r=>r.workerPid!==undefined))throw Error('Mixed worker and local lifetimes')
    cycles.push(cycle.filter(r=>['before','loaded','decoded','disposed'].includes(r.phase)))
    if(detailed)console.log('privateMiB cycle',i+1,...cycle.map(r=>r.phase+'='+r.privateMiB))
  }
  console.log('offline load/decode/dispose cycles',count,'elapsedMs',previous.elapsedMs,'fullGC',previous.fullGC)
  if(worker&&checksResources)console.log('process handle and three streams closed in all',count,'cycles')
  console.log('cycle loadMs decodeMs disposeMs privateMiB(before/loaded/decoded/disposed) workingMiB(before/loaded/decoded/disposed) handles(disposed)')
  cycles.forEach((cycle,i)=>console.log(i+1,...cycle.slice(1).map((r,j)=>r.elapsedMs-cycle[j].elapsedMs),
    ...metrics.slice(0,2).map(key=>cycle.map(row=>row[key]).join('/')),cycle[3].handles))
  for(const key of metrics){
    const values=cycles.map(c=>c[3][key])
    console.log('after dispose',key,{first:values[0],peak:Math.max(...values),last:values.at(-1),delta:values.at(-1)-values[0]})
  }
  process.exit(0)
}
let interrupted
const summary = footerPattern.exec(lines.at(-1))
if(summary?.[5]!==undefined&&!lines[0]?.includes(' workerPid='))throw Error('Unexpected decoder exit metadata')
if (summary) lines.pop()
if (!summary) {
  // Preserve all completed observations from a failed soak. Never count a
  // partial round or convert an exception / missing footer to a pass.
  const failure = lines.findIndex(line => /^(aborted=\d+ |System\.[\w.]+Exception:)/.test(line))
  if (failure >= 0) {
    const tail = lines.splice(failure)
    interrupted = tail[0]
    console.error('aborted after', lines.length, 'completed rounds', tail.slice(0, 2).join('\n'))
    process.exitCode = 1
    if (!lines.length) process.exit(1)
  }
}
if (lines.some(line => line.startsWith('round='))) {
  if (process.argv.includes('--soak') || process.argv.includes('--negative'))
    throw Error('Stop dispatch is a separate test, not a soak or a negative set')
  if (!lines.every(line => line.startsWith('round=') || line === '{"cancel":true}'))
    throw Error('Unexpected stop dispatch output')
  const samples = []
  let cancels = 0, previous = 0
  for (const line of lines) {
    if (line === '{"cancel":true}') { cancels++; continue }
    const index = samples.length
    const row = Object.fromEntries(line.split(' ').map(pair => pair.split('=')))
    const source = row.sourceRound === undefined ? index+1 : +row.sourceRound
    const fixture = row.fixture??'stop'
    const rescore = fixture==='rescore'
    const conflict = fixture==='conflict'||rescore
    const rejected=fixture==='basic'&&row.ok==='False'&&row.stopConflicts==='1'&&row.recognizedMs==='-1'
    const signal = fixture==='conflict'||rejected ? +row.conflictMs : +row.recognizedMs
    if (+row.round !== index || !Number.isInteger(source) || source<=previous || source>4096 ||
        !['stop','basic','conflict','rescore'].includes(fixture) ||
        (fixture!=='stop' && (row.selected!=='1'||(source-1)%3!==0)) ||
        +row.noise !== [0,140,300,480][Math.floor((source-1)/(fixture==='stop'?1:3))%4] ||
        (row.fixture!==undefined && !rejected && (conflict
          ? row.stopConflicts!=='1'||(!rescore&&row.recognizedMs!=='-1')||!(+row.conflictMs>=0)||+row.noise!==480
          : row.stopConflicts!=='0'||row.conflictMs!=='-1')) ||
        (row.fixture!==undefined && (row.cleared!=='True'||row.injected!==(conflict?'1':'0'))) ||
        (row.sourceRound !== undefined && (cancels!==1 || !['0','1'].includes(row.selected) ||
          row.selected==='0' && source!==index+1)) ||
        (!rejected&&row.ok !== 'True') || +row.finals !== (conflict||rejected?0:1) || !(+row.earlyMs >= 0 &&
        +row.pausedMs >= +row.earlyMs && signal >= 0 && +row.stoppedMs >= signal))
      throw Error('Invalid stop dispatch record ' + index)
    samples.push({...row, cancels, rejected, pauseDispatchMs: +row.pausedMs - +row.earlyMs,
      stopDispatchMs: +row.stoppedMs - signal})
    previous = source
    cancels = 0
  }
  if (cancels) throw Error('Unexpected cancellation after last round')
  if (samples.some(r=>r.selected!==samples[0].selected||r.fixture!==samples[0].fixture)) throw Error('Mixed stop dispatch modes')
  const rescore=samples[0].fixture==='rescore'
  const conflict=samples[0].fixture==='conflict'||rescore
  if (rescore) console.log('FAULT INJECTION ONLY: stop partial, competing final rejected')
  else if (conflict) console.log('FAULT INJECTION ONLY: stop conflict cleanup, no recognized stop')
  else if (samples[0].fixture==='basic') console.log('basic fixture noise sequence')
  if (samples[0].selected==='1') console.log('selected stop rounds', samples.map(r=>r.sourceRound).join(','))
  console.log('host cancel messages',samples.reduce((n,r)=>n+r.cancels,0))
  console.log('stop dispatch ms (n/p50/p95/max)')
  if (rescore) console.log('recognizedMs (partial)', latency(samples,'recognizedMs'))
  for (const key of ['earlyMs','pausedMs',conflict?'conflictMs':'recognizedMs','stoppedMs','pauseDispatchMs','stopDispatchMs'])
    console.log(key, latency(samples,key))
  const rejected=samples.filter(r=>r.rejected)
  for(const r of rejected)console.error('UNRECOGNIZED stop, controller cleared source='+r.sourceRound,
    'pausedMs='+r.pausedMs,'rejectedMs='+r.conflictMs,'clearedMs='+r.stoppedMs)
  if (!summary || +summary[1] !== (conflict?0:samples.length-rejected.length) || +summary[2] !== samples.length || +summary[3] !== 0)
    throw Error('Incomplete stop dispatch test')
  process.exit(rejected.length?1:0)
}
const rows = lines.map((line, index) => {
  const fields = Object.fromEntries(line.split(' ').slice(1).map(pair => pair.split('=')))
  if (!line.startsWith(index + ' ') || fields.actual === undefined || !fields.expected)
    throw Error('Invalid record ' + index)
  for (const key of ['noise','privateMB','handles','elapsedMs','cpuMs','firstPartialMs','finalTailMs']) {
    fields[key] = Number(fields[key])
    if (!Number.isFinite(fields[key])) throw Error('Missing ' + key + ' at ' + index)
  }
  return fields
})
const matched = rows.filter(r => r.expected === r.actual).length
const duplicates = rows.filter(r => r.actual.includes('|')).length
if (summary && (+summary[1] !== matched || +summary[2] !== rows.length || +summary[3] !== duplicates))
  throw Error('Inconsistent totals')
const last = rows.at(-1)
if (!last) throw Error('No observations')
const firstRound = +(rows[0].sourceRound ?? 1)
const selected = rows[0].selected === '1'
const tracked = rows[0].stopConflicts !== undefined
for (const [i,r] of rows.entries()) {
  if (tracked !== (r.stopConflicts!==undefined) || tracked !== (r.conflictMs!==undefined) ||
      tracked && (!/^\d+$/.test(r.stopConflicts) || !/^-?\d+$/.test(r.conflictMs) ||
        +r.stopConflicts>r.actual.split('|').filter(s=>s==='HOLD:').length ||
        +r.stopConflicts===0 && r.conflictMs!=='-1'))
    throw Error('Invalid stop conflict record at '+i)
}
const sourceList = filter => rows.flatMap((r,i)=>filter(r)?[r.sourceRound??i+1]:[]).join(',')||'none'
if (tracked) console.log('stop conflict callbacks (not dispatch)',sourceList(r=>+r.stopConflicts>0))
else if (rows.some(r=>r.actual==='HOLD:')) console.log('legacy empty hold, reason unknown',sourceList(r=>r.actual==='HOLD:'))
const masked = rows.filter(r=>r.maskedStops!==undefined||r.maskedMute!==undefined)
if (masked.length) {
  if (!selected||masked.length!==rows.length||process.argv.includes('--soak')||process.argv.includes('--negative'))
    throw Error('Injected decoder hypotheses are only valid in separate selected cases')
  const kind=rows[0].maskedMute!==undefined?'Mute':(rows[0].maskedMode??'Enabled')
  if (!['Mute','Enabled','Baseline','Conflict'].includes(kind)) throw Error('Unknown fault injection mode')
  let skipped=0
  for (const [i,r] of rows.entries()) {
    if (kind==='Mute') {
      if (+r.maskedMute!==i+1||r.maskedStops!==undefined||r.expected!=='关闭麦克风'||!r.partials?.endsWith('关闭麦克风'))
        throw Error('Inconsistent masked mute at '+i)
    } else {
      if (r.prefixAgeMs!==undefined) {
        if (r.partials!=='娘|娘子'||!/^\d+$/.test(r.prefixAgeMs)) throw Error('Invalid prefix age')
        if (+r.prefixAgeMs>150) {
          if (kind==='Conflict') throw Error('Missing conflict injection for late prefix')
          skipped++
        }
      }
      if ((r.maskedMode??'Enabled')!==kind||r.maskedMute!==undefined||r.expected!=='停止'||
          !['娘子','娘|娘子'].includes(r.partials)||r.partials!==rows[0].partials||
          +r.maskedStops!==(kind==='Enabled'?i+1-skipped:0)||
          (r.maskedMode!==undefined&&+r.maskedChecks!==(kind==='Baseline'?0:i+1-skipped))||
          tracked && +r.stopConflicts!==(kind==='Conflict'?1:0)||
          (kind==='Conflict'?r.actual!=='HOLD:'||r.firstControl!=='-':r.firstControl!=='stopFinal'))
        throw Error('Inconsistent masked stop at '+i)
    }
  }
  console.log('FAULT INJECTION ONLY',kind,rows.map(r=>r.sourceRound).join(','))
  if (skipped) console.log('late prefixes, main decoder only',skipped)
}
if (selected) {
  if (process.argv.includes('--soak')) throw Error('Selected fixtures do not establish continuous operation')
  if (rows.some((r,i) => r.selected !== '1' || !Number.isSafeInteger(+r.sourceRound) ||
      +r.sourceRound <= +(rows[i-1]?.sourceRound ?? 0) || +r.sourceRound > 4096))
    throw Error('Invalid selected fixture order')
  console.log('selected fixtures only', rows.map(r=>r.sourceRound).join(','))
} else if (!Number.isSafeInteger(firstRound) || firstRound < 1 || rows.some(r => r.selected) ||
    rows.some((r,i) => +(r.sourceRound ?? i+1) !== firstRound+i))
  throw Error('Non-contiguous source rounds')
if (!selected && firstRound > 1) console.log('fixture subset, fresh engine', firstRound, 'through', firstRound+rows.length-1)
console.log(summary ? 'finished' : 'incomplete', { matched, rounds: rows.length, duplicates,
  elapsedMs: last.elapsedMs, cpuDeltaMs: last.cpuMs - rows[0].cpuMs, logBytes: statSync(path).size })
if (last.loadMs) console.log('loadMs', +last.loadMs)
if (last.parserMs) console.log('parserMs (included in load)', +last.parserMs, 'firstDecodeMs', last.firstDecodeMs || 'NA')
if (rows.some(r=>r.workerPid!==undefined)) {
  if(rows.some(r=>!/^\d+$/.test(r.workerPid)||+r.workerPid===0||r.workerPid!==rows[0].workerPid||r.workerExit!=='-'))
    throw Error('Expected one active decoder process for this queue')
  console.log('decoder process',rows[0].workerPid,'separate from controller counters')
  if(summary?.[5]!==undefined)console.log('decoder exit 0, disposal ms',+summary[5])
  else console.log('no decoder shutdown measurement in this log')
  for(const key of ['workerPrivateMiB','workerWorkingMiB','workerHandles','workerCpuMs']){
    const values=rows.map(r=>+r[key])
    if(values.some((v,i)=>!Number.isSafeInteger(v)||v<=0||key==='workerCpuMs'&&i>0&&v<values[i-1]))
      throw Error('Invalid decoder metric '+key)
    console.log(key,{first:values[0],peak:Math.max(...values),last:values.at(-1)})
  }
}
for (const key of ['privateMB', 'handles', 'threads','workingMiB','managedKiB']) {
  if (last[key] === undefined) continue
  const values = rows.map(r => +r[key])
  if (values.some(v=>!Number.isSafeInteger(v)||v<0)) throw Error('Invalid resource measurement '+key)
  console.log(key, { start: values[0], peak: Math.max(...values), end: values.at(-1) })
}
for (const key of ['fullGC','readBytes','writeBytes']) {
  if (!rows.some(r=>r[key]!==undefined)) continue
  const values=rows.map(r=>Number(r[key]))
  if (values.some((v,i)=>!Number.isSafeInteger(v)||v<0||i>0&&v<values[i-1]))
    throw Error('Missing or non-monotonic process counter '+key)
  console.log('process '+key,{first:values[0],last:values.at(-1),delta:values.at(-1)-values[0]})
}
if (last.peakFrames) {
  const late = rows.filter(r => r.maxLateMs !== undefined)
  const backlog = rows.filter((r,i) => +r.backlogEpoch > +(rows[i-1]?.backlogEpoch ?? 0))
  const rejected = rows.filter((r,i) => +r.delayed > +(rows[i-1]?.delayed ?? 0))
  const missing = rows.filter(r => r.earlyMs==='-1'||r.startedMs==='-1')
  console.log('queue', {peakFrames:+last.peakFrames, peakQueueMs:last.peakQueueMs?+last.peakQueueMs:'NA', episodes:+last.backlogEpoch,
    affectedRounds:backlog.length, peakWaitMs:last.peakWaitMs?+last.peakWaitMs:'NA',
    capacityWaits:last.capacityWaits?+last.capacityWaits:'NA', rejectedReviews:+last.delayed,
    rejectedWithoutFinal:rejected.filter(r=>!r.actual).length, missingOnsetRounds:missing.length})
  console.log('queue ms (n/p50/p95/max)', {early:latency(rows,'earlyMs'), started:latency(rows,'startedMs'),
    sendLate:latency(late,'maxLateMs'), drain:latency(rows,'drainMs'), drainCpu:latency(rows,'drainCpuMs'),
    stop:latency(rows.filter(r=>r.expected==='停止'),'controlMs')})
  if (+last.delayed || missing.length) process.exitCode=1
  // Control callbacks use the start of the clip. Signed offsets from its
  // end make clear how much of that time was the utterance itself. Preserve
  // -1 ms as a valid offset and count missing or conflicting controls apart.
  const stops=rows.filter(r=>r.expected==='停止')
  if(stops.length&&(stopPcm||stops.some(r=>r.pcmBytes!==undefined))){
    const original=stopPcm?statSync(stopPcm).size:null
    const offsets=[]
    let miss=0,unconfirmed=0
    for(const r of stops){
      const bytes=r.pcmBytes===undefined?original:Number(r.pcmBytes)
      if(!Number.isSafeInteger(bytes)||bytes<=0||bytes%2||original!==null&&bytes!==original)
        throw Error('Invalid stop PCM length at '+r.sourceRound)
      if(!/^stop(Partial|Final)$/.test(r.firstControl)||!/^\d+$/.test(r.controlMs)){miss++;continue}
      if(r.actual!=='停止'||+r.stopConflicts>0){unconfirmed++;continue}
      offsets.push(+r.controlMs-bytes/32)
    }
    offsets.sort((a,b)=>a-b)
    const q=p=>offsets.length?Math.round(offsets[Math.max(0,Math.ceil(offsets.length*p)-1)]):'NA'
    console.log('stop offset from PCM end (ms), callback only', {
      lengthSource:original===null?'recorded':'provided '+original+' bytes',
      exact:offsets.length,total:stops.length,noStopCallback:miss,heardButUnconfirmed:unconfirmed,
      rejectedStopCallbacks:tracked?stops.reduce((count,r)=>count+Number(r.stopConflicts),0):'untracked',
      min:q(0),p50:q(.50),p95:q(.95),max:q(1)})
  }
}
if (process.argv.includes('--soak') && !selected) {
  if (throughArg) {
    const commands=['停止','打开设置','关闭麦克风']
    const next=firstRound+rows.length
    const remaining=through-next+1
    if (remaining<0 || !last.peakFrames || rows.some((row,i)=>{
      const source=firstRound+i-1
      return +row.sourceRound!==source+1 || row.expected!==commands[source%3] ||
        row.noise!==[0,140,300,480][Math.floor(source/3)%4] || !/^\d+$/.test(row.drainMs)
    })) throw Error('Expected contiguous complete basic capture queue rows ending at or before --through')
    if (interrupted && (!interrupted.startsWith('aborted='+rows.length+' ') ||
        !interrupted.includes(' sourceRound='+next+' '))) throw Error('Unverified interrupted fixture number')
    const state=interrupted?'interrupted':summary?'finished':'open'
    console.log('coverage',state,firstRound+'-'+(next-1),'completed='+rows.length,
      'remaining='+remaining,'through='+through,'mismatches='+ (rows.length-matched))
    if (remaining) {
      process.exitCode=1
      if (state==='open') {
        const count=Math.min(rows.length,24)
        const duration=last.elapsedMs-(rows.at(-count-1)?.elapsedMs??0)
        if (duration<=0) throw Error('Non-monotonic clock')
        console.log('open log, do not relaunch','next='+next,'estimatedMinutes='+Math.ceil(duration*remaining/count/60000))
      } else {
        console.log('untested range only, separate process','-StartRound',next,'-Rounds',remaining)
      }
    }
  }
  // Print the exact fixtures to pass to -Cases, with no repeat of the
  // preceding recognizer history implied by those fixture numbers.
  const fixtures=filter=>rows.flatMap((row,i)=>filter(row,i)?[firstRound+i]:[]).join(',')||'none'
  console.log('mismatched source rounds',fixtures(r=>r.actual!==r.expected))
  console.log('stop recognized at final only',fixtures(r=>r.expected==='停止'&&r.firstControl==='stopFinal'))
  if (last.peakFrames) console.log('backlog onset source rounds',
    fixtures((r,i)=>+r.backlogEpoch>+(rows[i-1]?.backlogEpoch??0)))
  // A complete basic noise cycle has three commands at four levels.
  // Compare disjoint windows after one warm-up cycle, never different PIDs.
  if(throughArg && rows.length>=36){
    const first=rows.slice(12,24),recent=rows.slice(-12)
    const median=(block,key)=>{
      const values=block.map(r=>+r[key]).sort((a,b)=>a-b)
      return (values[5]+values[6])/2
    }
    console.log('12-round medians after warmup',first[0].sourceRound+'-'+first.at(-1).sourceRound,
      'vs',recent[0].sourceRound+'-'+recent.at(-1).sourceRound)
    for(const key of ['privateMB','workingMiB','managedKiB','handles','threads','workerPrivateMiB','workerWorkingMiB','workerHandles']){
      if(!rows.some(r=>r[key]!==undefined))continue
      if(rows.some(r=>!Number.isSafeInteger(+r[key])||+r[key]<0))throw Error('Incomplete resource series '+key)
      const a=median(first,key),b=median(recent,key)
      console.log('  '+key,a,b,'delta',b-a)
    }
  }
  console.log('rounds elapsedSeconds cpuSeconds maxRoundMs privateMiB(end) handles(end) mismatches')
  for (let i=0; i<rows.length; i+=120) {
    const block = rows.slice(i,i+120)
    const end = block.at(-1)
    const start = rows[i-1]
    const gaps = block.map((r,j) => r.elapsedMs - (rows[i+j-1]?.elapsedMs ?? 0))
    if (gaps.some(ms => ms<0)) throw Error('Non-monotonic clock')
    const misses = block.filter(r => r.expected!==r.actual)
    console.log([firstRound+i,firstRound+i+block.length-1].join('-'), (end.elapsedMs-(start?.elapsedMs??0))/1000,
      start ? (end.cpuMs-start.cpuMs)/1000 : 'NA', Math.max(...gaps),end.privateMB,end.handles,misses.length)
    for (const r of misses) console.log('  mismatch',lines[rows.indexOf(r)])
  }
}
if (process.argv.includes('--negative')) {
  const triggers = rows.filter(r => +r.stopConflicts>0 || /^(stop|pause)/.test(r.firstControl) ||
    /^(停止|取消|静音|暂停|关闭麦克风)$/.test(r.actual))
  const unobserved = rows.filter(r => r.firstControl === undefined).length
  const held = rows.filter(r => /^HOLD:.+/.test(r.actual)).length
  console.log({held,
    controlTriggers:triggers.length, withoutPartialChecks:unobserved})
  for (const row of triggers) console.log(row)
  process.exit(summary && !duplicates && !triggers.length && !unobserved && held === rows.length ? 0 : 1)
}
function latency(group, key) {
  const values = group.map(r => Number(r[key])).filter(v => Number.isFinite(v)&&v!==-1).sort((a,b) => a-b)
  const percentile = p => values[Math.ceil(values.length*p)-1] ?? 'NA'
  return [values.length,percentile(.5),percentile(.95),percentile(1)].join('/')
}
console.log('command noise matched/total firstPartialMs(n/p50/p95/max) finalTailMs(n/p50/p95/max) controlMs(n/p50/p95/max)')
for (const word of new Set(rows.map(r => r.expected))) {
  for (const noise of [0,140,300,480]) {
    const group = rows.filter(r => r.expected === word && r.noise === noise)
    if (!group.length) continue
    const good = group.filter(r => r.actual === word)
    console.log(word, noise, good.length+'/'+group.length, latency(good,'firstPartialMs'), latency(good,'finalTailMs'),
      latency(good.filter(r => r.controlMs !== undefined),'controlMs'))
  }
}
if (!summary || duplicates || matched !== rows.length) process.exitCode=1
