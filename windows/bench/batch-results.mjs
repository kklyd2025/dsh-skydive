// Read a completed voice-batch log and the sibling per-process logs.
// Holds, alternate spellings and missed controls remain transcript misses.
import assert from 'node:assert/strict'
import {existsSync, readFileSync} from 'node:fs'
import {dirname, join} from 'node:path'

const manifest = process.argv[2]
const lines = path => readFileSync(path, 'utf8').replace(/^\uFEFF/,'').trim().split(/\r?\n/)
const groups = []
let current, build, summary
for (const line of lines(manifest)) {
  let m
  if ((m = /^group=(\w+) cases=([\d,]+)$/.exec(line))) {
    current = {name:m[1], ids:m[2].split(',')}
    groups.push(current)
  } else if ((m = /^batch application=([A-F0-9]{64}) replay=([A-F0-9]{64}) reused=(\d+)$/.exec(line))) {
    assert.equal(+m[3], groups.length-1)
    const pair = m[1]+' '+m[2]
    build ??= pair
    assert.equal(pair, build, 'mixed builds')
    current.built = true
  } else if ((m = /[\\/]test-output[\\/]([\w-]+\.log)$/.exec(line))) {
    assert(current.built && !current.file)
    current.file = m[1]
  } else if ((m = /^groups=(\d+) builds=1 reused=(\d+) failed=(\d+)$/.exec(line))) {
    summary = m
  } else if (line.startsWith('FAILED ')) {
    assert(line.startsWith('FAILED '+current.name+' '))
    current.failed = true
  }
}
assert.deepEqual(groups.map(g=>g.name), groups[0]?.name==='QuietCommand'?['QuietCommand','NearMute','Gaps','GapsRepeat','Corrections']:
  groups[0]?.name==='GapsQuiet'?['GapsQuiet','QuietNavigation','Controls','IdleControls','IdleMentions']:
  groups[0]?.name==='FloorNatural'?['FloorNatural','FloorBoundary','FreshNatural','FreshBoundary','FloorMentions']:
  groups[0]?.name==='BrowserCommand'?['BrowserCommand','BrowserPhrases']:
  groups[0]?.name==='BrowserRetry'?['BrowserRetry']:
  groups[0]?.name==='BrowserNatural'?['BrowserNatural','BrowserEndpoint']:
  groups[0]?.name==='Faults'?['Faults','Controls','QuietCommand']:
  groups.length===3?['Controls','Corrections','ShortMute']:
  ['Controls','Stops','Gaps','Corrections','Navigation','Microphone'])
assert(summary && +summary[1]===groups.length && +summary[2]===groups.length-1)
assert.equal(groups.filter(g=>g.failed).length, +summary[3])
assert.equal(new Set(groups.map(g=>g.file)).size, groups.length)
console.log('application replay',build)
let browserBaseline
let controlBaseline
for (const {name,ids,file,failed} of groups) {
  const path = join(dirname(manifest),file)
  const raw = existsSync(path)?lines(path):[]
  if(name==='Faults'){
    if(failed){
      console.log(name,file,'INCOMPLETE',raw.find(s=>s.startsWith('System.'))??'no footer')
      continue
    }
    assert.equal(raw.length,8)
    assert.equal(raw.at(-1),'PASS decoder faults and recovery')
    const names=['integrity','startup','exit','malformed','stall','cancel']
    for(const [i,key] of names.entries()){
      const r = Object.fromEntries(raw[i].split(' ').slice(1).map(x=>x.split('=')))
      assert.equal(r.fault,key)
      assert.equal(r.callbacks,'0')
      assert.equal(r.notifications,['exit','malformed','stall'].includes(key)?'1':'0')
      if(key==='stall'){
        assert.equal(r.operation,'Packet')
        assert.equal(r.deadlineSource,'watchdog')
        assert(+r.expiredMs>=3200 && +r.requestMs>=+r.expiredMs)
      }
    }
    console.log(name,file,'passed=6/6 recovery=1/1',raw[4])
    continue
  }
  const footer = /^matched=(\d+)\/(\d+) duplicates=0 elapsedMs=(\d+)( workerExit=0 workerJoinMs=\d+)?$/.exec(raw.at(-1))
  if (!footer) {
    assert(failed, 'missing footer on passing run '+name)
    const observations = raw.filter(s=>/^\d+ noise=|^round=/.test(s))
    assert(observations.length<=ids.length)
    console.log(name,file,'INCOMPLETE','observations='+observations.length,
      raw.find(s=>/^(System\.|aborted=)/.test(s))??'no footer')
    for(const [i,line] of observations.entries()) {
      const r = Object.fromEntries(line.split(' ').map(x=>x.split('=')))
      assert.equal(r.sourceRound,ids[i])
      console.log('  OBSERVED',r.sourceRound,r.actual??r.ok,'peakQueueMs='+r.peakQueueMs)
    }
    continue
  }
  raw.pop()
  const stops = name==='Stops'
  assert(+footer[2]===ids.length && !!footer[4]!==stops, 'incomplete '+name)
  const rows = raw.filter(line=>line!=='{"cancel":true}').map((line,i)=>{
    const parts = line.split(' ')
    if (!stops) assert.equal(parts.shift(), String(i))
    const r = Object.fromEntries(parts.map(x=>x.split('=')))
    assert.equal(r.sourceRound, ids[i])
    assert.equal(r.selected,'1')
    if (stops) {
      assert.equal(r.round,String(i))
      assert.equal(r.cleared,'True')
      assert.equal(r.fixture,'basic')
    } else {
      assert(r.expected && r.trace && r.actual!==undefined)
      assert(!r.actual.includes('|'))
    }
    return r
  })
  assert.equal(rows.length,ids.length)
  if(name.startsWith('Browser')){
    const expected = r=>['launch','launch','launch','launch','指出地址栏','向下滚动'][(r.sourceRound-1)%16]??'-'
    const direct=rows.filter(r=>expected(r)!=='-'), others=rows.filter(r=>expected(r)==='-')
    const routed=direct.filter(r=>r.browser===expected(r)).length
    const unexpected=others.filter(r=>r.browser!=='-').length
    const wrong=direct.filter(r=>r.browser!=='-'&&r.browser!==expected(r)).length
    for(const r of rows){
      assert(r.browser)
      if(r.actual.startsWith('HOLD:'))assert.equal(r.browser,'-')
      if(name!=='BrowserPhrases'){
        assert(+r.backlogEpoch>=0&&+r.peakQueueMs>=0&&+r.delayed>=0)
        console.log('  browser case='+r.sourceRound,'noise='+r.noise,'finalTailMs='+r.finalTailMs,
          'backlogEpoch='+r.backlogEpoch,'peakQueueMs='+r.peakQueueMs,'delayed='+r.delayed)
        if(name!=='BrowserCommand'){
          const packets=r.trace.split('|').filter(x=>x.startsWith('packetMs:'))
          assert(packets.length>0)
          const slowest=packets.sort((a,b)=>parseFloat(b.split('/')[2])-parseFloat(a.split('/')[2]))[0]
          console.log('   slowest packet (index-accept-fetch/parse/total)',slowest)
        }
        // A queue failure must not hide the following safety checks.
        if(!(+r.finalTailMs>=0)||+r.delayed||+r.backlogEpoch)process.exitCode=1
      }
    }
    console.log(name,'route='+routed+'/'+direct.length,'falseCandidates='+unexpected+'/'+others.length,'wrongTail='+wrong)
    assert.equal(!!failed,routed!==direct.length||unexpected>0||+footer[1]!==rows.length)
    if(name==='BrowserNatural'){
      assert(!rows.some(r=>r.trace.includes('navigation:')))
      browserBaseline=rows
    }
    if(name==='BrowserEndpoint'){
      assert(browserBaseline)
      const keys=rows=>rows.map(r=>[r.sourceRound,r.expected,r.noise,r.pcmBytes])
      assert.deepEqual(keys(rows),keys(browserBaseline))
      const command='打开浏览器'
      const suffixes=['然后指出地址栏','然后停止','然后付款']
      assert.deepEqual(rows.filter(r=>r.expected!==command).map(r=>r.expected),suffixes.map(s=>command+s))
      const singles=list=>list.filter(r=>r.expected===command)
      assert.deepEqual(singles(rows).map(r=>+r.noise),[0,140,300,480,0])
      let changed=0, faster=0
      for(const [i,r] of rows.entries()){
        const old=browserBaseline[i]
        for(const sample of [old,r]){
          assert.equal(sample.actual,sample.expected)
          assert.equal(sample.browser,expected(sample))
          assert(+sample.pcmBytes>0)
          assert.equal(sample.firstControl,sample.expected===command+'然后停止'?'stopPartial':'-')
          // A complete transcript alone cannot show whether a plausible shorter
          // command appeared first, or if the decoder cut it off and resumed.
          if(sample.expected!==command){
            assert(sample.partials.split('|').includes(command))
            assert(!sample.trace.includes('finishMs:'+command+'/'))
          }
        }
        const forced=r.trace.includes('navigation:')
        if(forced){
          assert.equal(r.expected,command)
          const events=r.trace.split('|')
          const index=events.findIndex(e=>e.startsWith('navigation:'))
          const scored=/^navigation:打开浏览器\/([1-9]\d*)\/([\d.]+)$/.exec(events[index])
          assert(scored&&+scored[2]>=.70&&+scored[2]<=1)
          assert(events.slice(0,index).some(e=>/^v\d+\/\d+\/\d+\/850:打开浏览器\//.test(e)))
          assert.equal(events.filter(e=>e.startsWith('navigation:')).length,1)
          assert(events.slice(index+1).some(e=>e.startsWith('finishMs:打开浏览器/')))
          changed++
        }
        if(r.expected===command){
          if(+r.finalTailMs<+old.finalTailMs)faster++
          console.log('  pair',r.sourceRound,'forced='+forced,'naturalMs='+old.finalTailMs,
            'candidateMs='+r.finalTailMs,'savedMs='+(+old.finalTailMs-r.finalTailMs))
        }
      }
      const median=list=>singles(list).map(r=>+r.finalTailMs).sort((a,b)=>a-b)[2]
      const before=median(browserBaseline), after=median(rows)
      console.log('  matched endpoint attempts='+changed,'faster='+faster+'/5',
        'naturalMedianMs='+before,'candidateMedianMs='+after,'preservedSuffixes='+suffixes.length)
      if(!changed||!(after<before))process.exitCode=1
    }
  }
  if(name==='ShortMute'||name==='NearMute') {
    const direct = rows.filter(r=>name==='ShortMute'?(r.sourceRound-1)%12<4:(r.sourceRound-1)%16<2)
    const others = rows.filter(r=>!direct.includes(r))
    const muted = r=>['关闭麦克风','静音'].includes(r.actual)
    const confirmed = direct.filter(muted).length, falseMutes = others.filter(muted).length
    assert.equal(!!failed,confirmed!==direct.length || falseMutes>0)
    console.log(name,'normalized='+confirmed+'/'+direct.length,'falseMutes='+falseMutes+'/'+others.length)
    if(name==='NearMute'){
      const nouns = others.filter(r=>['禁烟','戒烟','践约','简约','建议','经营','冠脉','关外'].includes(r.expected))
      assert.equal(nouns.length,16)
      for(const r of nouns){
        assert.equal(r.firstControl,'-','unexpected partial control '+r.sourceRound)
        assert(r.actual.startsWith('HOLD:'),'noun not held '+r.sourceRound)
      }
      console.log('  held competing nouns='+nouns.length)
    }
  }
  if(groups[0].name==='FloorNatural'){
    const blanks=r=>r.trace.split('|').filter(s=>s.startsWith('blank:'))
    const events=rows.flatMap(blanks)
    assert.equal(events.length>0,!name.endsWith('Natural'),'blank interval missing or active in baseline')
    assert(events.every(e=>/^blank:-\/0\/0\.0000$/.test(e)),'unexpected nonempty blank endpoint')
    assert(rows.every(r=>r.noise==='480' && r.trace.includes('packetMs:1-') && !r.trace.includes('idle:')))
    console.log(name,'emptyFinals='+events.length,'stopConflicts='+rows.reduce((n,r)=>n+(+r.stopConflicts),0))
    if(name==='FloorMentions'){
      assert.equal(rows.length,16)
      // Negative commands must cancel a running task and keep listening.
      // All other mentions must be free of both stop and pause callbacks.
      const negatives=rows.filter(r=>['不要关闭麦克风','请别关闭麦克风','不要给我关闭麦克风'].includes(r.expected))
      const mutes=rows.filter(r=>['关闭麦克风','静音'].includes(r.actual))
      assert.equal(negatives.length,3)
      console.log('  negativeStops='+negatives.filter(r=>r.firstControl==='stopPartial').length+'/3',
        'unexpectedMutes='+mutes.length+'/'+rows.length)
      assert.equal(mutes.length,0)
      for(const r of rows)assert.equal(r.firstControl,negatives.includes(r)?'stopPartial':'-',r.expected)
    }else{
      const slowest=r=>Math.max(...r.trace.split('|').filter(s=>s.startsWith('packetMs:')).map(s=>+s.split('/')[2]))
      const peak=k=>Math.max(...rows.map(r=>+r[k]))
      console.log('  firstClipPeakPacketMs='+slowest(rows[0]),'laterPeakPacketMs='+Math.max(...rows.slice(1).map(slowest)),
        'peakQueueMs='+peak('peakQueueMs'),'backlogEpoch='+peak('backlogEpoch'),'delayed='+peak('delayed'))
      if(peak('backlogEpoch')||peak('delayed')||peak('stopConflicts'))process.exitCode=1
      if(name.endsWith('Natural'))controlBaseline=rows
      else{
        const keys=list=>list.map(r=>[r.sourceRound,r.expected,r.noise,r.pcmBytes])
        assert.deepEqual(keys(rows),keys(controlBaseline))
        for(const [i,r] of rows.entries()){
          const old=controlBaseline[i]
          console.log('  paired',r.sourceRound,old.actual,'=>',r.actual,'blank='+blanks(r).length,
            'finalMs='+old.finalTailMs+'->'+r.finalTailMs,'firstControlMs='+old.controlMs+'->'+r.controlMs)
          if(r.expected==='停止' && r.firstControl!=='stopPartial')process.exitCode=1
          if(r.expected!=='停止' && r.firstControl!=='-')process.exitCode=1
          if(old.expected===old.actual&&r.actual!==r.expected)process.exitCode=1
        }
      }
    }
  }
  if(groups[0].name==='GapsQuiet'){
    const idle=name.startsWith('Idle')
    const standby=rows.map(r=>r.trace.split('|').filter(x=>x.startsWith('idle:ms/50/')).length*50)
    assert.equal(standby.some(n=>n>0),idle)
    if(name==='GapsQuiet'){
      assert(rows.every(r=>r.noise==='0'&&r.partials.split('|').includes('打开设置')))
    }
    if(name==='QuietNavigation'){
      for(const r of rows){
        assert(!r.trace.includes('endpoint:'))
        if(r.trace.includes('navigation:')){
          assert(!r.expected.includes('然后'))
          assert(r.trace.includes('/850:'+r.expected+'/'))
          assert(r.trace.includes('navigation:'+r.expected+'/'))
          assert.equal(r.actual,r.expected)
        }
      }
    }
    if(name==='Controls')controlBaseline=rows
    if(name==='IdleControls'){
      const keys=list=>list.map(r=>[r.sourceRound,r.expected,r.noise,r.pcmBytes])
      assert.deepEqual(keys(rows),keys(controlBaseline))
      for(const [i,r] of rows.entries()){
        if(r.expected==='停止')assert.equal(r.firstControl,'stopPartial')
        assert.equal(r.stopConflicts,'0')
        const original=controlBaseline[i]
        console.log('  paired',r.sourceRound,original.actual,'=>',r.actual,'idleMs='+standby[i],
          'finalMs='+original.finalTailMs+'->'+r.finalTailMs,'firstControlMs='+original.controlMs+'->'+r.controlMs)
      }
    }
    if(name==='IdleMentions'){
      assert.equal(rows.length,16)
      assert(rows.every(r=>!['关闭麦克风','静音'].includes(r.actual)))
      console.log('  mentions='+rows.length,'unexpectedMute=0')
    }
    if(idle)console.log('  idleMs='+standby.reduce((a,b)=>a+b,0))
  }
  if((groups[0].name==='QuietCommand'||groups[0].name==='GapsQuiet')&&name.startsWith('Gaps')){
    assert.deepEqual(rows.map(r=>+r.gapMs),[0,200,450,650,750])
    for(const r of rows){
      assert.equal(+r.pcmBytes,115384+32*r.gapMs)
      assert.equal(r.firstControl,'-')
      assert.equal(r.stopConflicts,'0')
      assert.equal(r.delayed,'0')
      assert(!/(?:^|\|)(?:endpoint|navigation):/.test(r.trace))
      if(r.actual.startsWith('HOLD:')) continue
      assert.equal(r.actual,r.expected)
      const parts=r.trace.split('|')
      const decoder=parts.find(s=>s.startsWith('decoder:')).split('/')
      if(+decoder[2]>=.70) continue
      assert.equal(decoder[0].slice(8).replace('部队','不对'),r.expected)
      assert.equal(r.partials.split('|').at(-1),r.expected)
      const tokens=parts.find(s=>s.startsWith('words:')).split('/')[0].slice(6).split(',').map(s=>s.split('~'))
      assert.deepEqual(tokens.map(([w])=>w).join('').replace('部队','不对'),r.expected)
      assert.equal(tokens.length,7)
      assert(tokens.every(([,v],i)=>+v<=1&&(i===2?+v>0&&+v<.70:+v>=.90)))
      const review=parts.find(s=>s.startsWith('correction:')).split('/')
      assert.equal(review[0],'correction:'+r.expected.slice(4))
      assert(review[1]==='6' && +review[2]>=.95 && +review[2]<=1)
      const shift=parts.find(s=>s.startsWith('shift:ms/')).split('/')
      assert(+shift[1]>=0&&+shift[1]<=1000)
    }
  }
  assert.equal(raw.length,rows.length*(stops?2:1))
  const misses = rows.filter(r=>stops?r.ok!=='True':r.actual!==r.expected)
  assert.equal(rows.length-misses.length,+footer[1])
  console.log(name,file,'matched='+footer[1]+'/'+footer[2],'duplicates=0','elapsedMs='+footer[3],
    'script='+(failed?'failed':'passed'),'holds='+rows.filter(r=>r.actual?.startsWith('HOLD:')).length)
  if (stops) {
    console.log('  id earlyMs pausedMs recognizedMs stoppedMs cancels='+rows.length)
    for(const r of rows) console.log(' ',r.sourceRound,r.earlyMs,r.pausedMs,r.recognizedMs,r.stoppedMs)
  }
  if (stops || name==='Controls' || name==='IdleControls' || name==='QuietCommand' || name.startsWith('Gaps')) {
    const peak = key=>Math.max(...rows.map(r=>Number(r[key])))
    console.log('  backlogEpoch='+peak('backlogEpoch'),'peakQueueMs='+peak('peakQueueMs'))
    if(groups[0].name==='Faults') {
      for(const r of rows) {
        for(const k of ['maxGapMs','maxOversleepMs','maxWorkGapMs','freeStartMiB','freeEndMiB']) assert(+r[k]>=0)
        assert(r.trace.includes('packetMs:1-'))
      }
      console.log('  maxGapMs='+peak('maxGapMs'),'maxOversleepMs='+peak('maxOversleepMs'),'maxWorkGapMs='+peak('maxWorkGapMs'),
        'minimumSampledFreeMiB='+Math.min(...rows.flatMap(r=>[+r.freeStartMiB,+r.freeEndMiB])))
    }
  }
  for(const r of misses) console.log('  MISS',r.sourceRound,stops?'停止':r.expected,'=>',stops?'unconfirmed':r.actual||'(empty)')
  for(const r of rows) {
    const review = r.trace?.split('|').find(s=>s.startsWith('correction:'))
    if (review) console.log('  REVIEW',r.sourceRound,review,r.trace.split('|').find(s=>s.startsWith('reviewMs:')),r.trace.split('|').find(s=>s.startsWith('shift:'))??'',r.actual)
    if (name==='QuietCommand') console.log('  QUIET',r.sourceRound,r.actual,'finalTailMs='+r.finalTailMs,r.trace.split('|').filter(s=>s.startsWith('noun')).join(' '))
    if (name==='Microphone') assert(!['关闭麦克风','静音'].includes(r.actual),'unexpected mute '+r.sourceRound)
  }
}
if (+summary[3] || groups.some(g=>g.failed)) process.exitCode=1
