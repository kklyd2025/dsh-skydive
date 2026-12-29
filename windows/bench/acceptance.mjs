import {connect} from '../../index.js'
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {readFileSync,existsSync} from 'node:fs'
import {fileURLToPath} from 'node:url'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'

// Only the isolated checks below are allowed here. No provider or credentials.
const projectRoot=new URL('../../',import.meta.url)
const suites={
  handoff:[['--verify-note','--note-focus','--note-handoff'],['note changed selection blocked','note source exact','note cancel verified','note handoff paused after one write','note handoff observed real foreground','note unsaved foreground verified','note append verified mouse clipboard disk unchanged','note undo restored']],
  notefocus:[['--verify-note','--note-focus'],['note changed selection blocked','note dispatched=True destination exact=True','note source exact','note cancel verified','note unsaved foreground verified','note append verified mouse clipboard disk unchanged','note undo restored']],
  note:[['--verify-note'],['note changed selection blocked','note dispatched=True destination exact=True','note source exact','note cancel verified','note unsaved alias verified','note append verified mouse clipboard disk unchanged','note undo restored']],
  slow:[['--verify-scroll','--slow-scroll'],['slow final queued during tab','slow action stopped ms=','late result ignored one tab zero scroll zero help']],
  midstop:[['--verify-scroll','--stop-scroll'],['speech stop visible after tab','speech stop one tab zero scroll zero help mouse unchanged']],
  repeated:[['--verify-scroll','--repeat-scroll'],['scroll sample moved before final=True','scroll readback 设置 1 滚动 2 帮助 1 偏移','scroll two early once mouse unchanged']],
  scroll:[['--verify-scroll'],['scroll early 打开设置/向下滚动','scroll two early once mouse unchanged']],
  marks:[['--verify-marks'],['dock edges expansion reopen avoidance mouse unchanged','three labels rendered','invalid ordinal blocked','reordered tab blocked','second tab once mouse unchanged','same target repeated without switching','spoken last tab verified','next beyond last blocked','spoken previous verified mouse unchanged','stale repeat blocked','expired group blocked','switch on confirmed repeat ignored','switch changed during preview no reversal','switch off verified four changes mouse unchanged','spoken switch waiting for approval','spoken correction kept switch without write','spoken stop cleared switch no write mouse unchanged','deliberate flight interrupted no write','three speeds verified mouse unchanged']],
  drag:[['--verify-drag'],['drag stale blocked','drag released mouse unchanged=True','drag arrived mouse unchanged=True']],
  layout:[['--verify-layout'],['layout cancel verified','layout stale blocked','layout halves verified','layout restored mouse=True']],
  selection:[['--verify-selection'],['selection cancel verified','selection mutation blocked','selection source changed blocked','selection verified mouse=True clipboard=True','batch duplicate rejected','batch handoff foreground observed','batch focus handoff no write','batch paused during write once next untouched','batch resume and cancel verified','batch original foreground verified','batch later mutation blocked','batch three windows two writes one tab verified']],
  interrupt:[['--verify-interrupt'],['queued text preempted by stop','button stale ignored','concurrent pause=True','voice stale ignored','inline controls verified','next phrase once=True','revision tab once=True original zero=True focus unchanged=True']],
  follow:[['--verify-follow'],['opened first=True','draft retarget=True','fast return=True','drift stopped=True','final only=True']],
  unfixed:[['--unfixed','--verify-chain','--exit-after-check'],['chain started pinned=False shared=0','chain action done','chain verified=True requests=1','进入次数 1']],
  chain:[['--verify-chain','--exit-after-check'],['chain verified=True requests=1','进入次数 1']],
  ole:[['--ole-only'],['OLE unapproved blocked','cancel verified','mutation blocked','OLE copy content verified mouse unchanged=True']],
  drop:[['--drop-only'],['cancel verified','mutation blocked','local route preview verified','child batch content verified mouse unchanged=True','content verified mouse unchanged=True']],
  guidance:[['--guidance-only'],['point verified, tab unchanged','selected=True restored=True','slider=85 mouse unchanged=True']],
  desktop:[['--desktop-only','--resume-check'],['resumed at leg 2','resume verified=True','desktop verified tab=True button=True']],
  speech:[['--speech-only'],['voice pause=True','stream tab changed=True endpoint=True before final=True']]
}
const requested=process.argv.slice(2)
const stopCheck=requested[0]==='--stop-check'
if(stopCheck){
  requested.shift()
  assert.ok(requested.length&&requested.every(name=>['marks','midstop'].includes(name)))
}
const log=new URL(stopCheck?'test-output/stop-check/diagnostic.log':'diagnostic.log',projectRoot)
for(const name of requested.length?requested:Object.keys(suites).filter(k=>!['follow','ole','note','notefocus','handoff'].includes(k))){
  assert.ok(Object.hasOwn(suites,name),'unknown suite')
  const [args,expected]=suites[name]
  const start=existsSync(log)?readFileSync(log).length:0
  let child,dispose
  const llm=["chain","unfixed"].includes(name)?{async *stream(request){
    const data=JSON.parse(request.messages[1].content[0].text)
    assert.equal(data.answerOnly,true)
    assert.ok(!data.task.includes("切换到")&&!data.task.includes("打开设置"))
    const row=data.controls.find(x=>x.name.startsWith("当前页面编号 "))
    assert.ok(row)
    yield {type:"text-delta",text:JSON.stringify({action:"answer",message:row.name})}
  }}:{}
  connect({llm,effect:f=>dispose=f(),webServer:{register:()=>()=>{}}},{tray:true},path=>{
    if(stopCheck){
      path=fileURLToPath(new URL('.scratch/stop-check/Skydive.exe',projectRoot))
      console.log('diagnostic sha256='+createHash('sha256').update(readFileSync(path)).digest('hex'))
    }
    child=spawn(path,['--tray',...(['chain','follow','unfixed','interrupt','selection','layout','drag','marks','scroll','repeated','midstop','slow','note','notefocus','handoff'].includes(name)?[]:['--verify-live']),...args,...(name==='handoff'&&process.env.DSH_MANUAL_FOCUS==='1'?['--manual-focus']:[])],{windowsHide:true})
    child.stderr.pipe(process.stderr)
    return child
  })
  const timeout=setTimeout(()=>child.kill(),name==='ole'?22000:['handoff','follow','marks'].includes(name)?145000:['unfixed','chain'].includes(name)?115000:65000)
  try{
    const [code]=await once(child,'close')
    const lines=readFileSync(log).subarray(start).toString('utf8')
    console.log(name,lines)
    assert.equal(code,0)
    assert.ok(lines.includes('BEGIN '+child.pid))
    assert.equal(lines.match(/BEGIN /g)?.length,1)
    assert.match(lines,/ END\s*$/)
    assert.doesNotMatch(lines,/ error /)
    if(stopCheck){
      assert.match(lines,name==='marks'
        ? /switch stop check clearedBeforeConfirm=True busy=False pending=False reference=False fourChanges=True cursorRead=True cursorChanged=False/
        : /speech stop check tab=True moved=False final=False busy=False queued=False live=False sameListener=True cursorRead=True cursorChanged=False/)
    }
    for(const item of expected)assert.ok(lines.includes(item),item)
  }finally{clearTimeout(timeout);dispose()}
}
