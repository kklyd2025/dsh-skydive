import {readFileSync} from 'node:fs'
import {createHash} from 'node:crypto'
import {pathToFileURL} from 'node:url'
const file=pathToFileURL(process.argv[2])
if(!process.argv[3]||createHash('sha256').update(readFileSync(file)).digest('hex')!==process.argv[3].toLowerCase())
  throw Error('Expected pinned package entry')
const {connect}=await import(file)
import {PassThrough} from 'node:stream'
import {EventEmitter} from 'node:events'
import assert from 'node:assert/strict'
import {setImmediate as tick} from 'node:timers/promises'
const p=Object.assign(new EventEmitter(),{stdin:new PassThrough(),stdout:new PassThrough(),kill(){this.emit('exit',0)}})
const messages=[],calls=[]
p.stdin.on('data',chunk=>messages.push(JSON.parse(chunk)))
const line=value=>p.stdout.write(JSON.stringify(value)+'\n')
const send=(seq,model)=>line({task:'帮我查看一下北京的天气',controls:[],lookupPreview:true,seq,model,steps:[]})
let current={provider:'A',model:'one'},dispose,release
const ctx={effect:cb=>dispose=cb(),webServer:{register:()=>()=>{}},
  get:k=>k==='agentDefaultModel'?{currentSelection:()=>current}:undefined,
  llm:{listProviders:async()=>['A','B'],listModels:async p=>[{id:p==='A'?'one':'two'}],
    async *stream(r){
      calls.push(r.provider+'/'+r.model)
      if(calls.length===1)await new Promise(done=>release=done)
      yield {type:'text-delta',text:JSON.stringify({action:'answer',lookupSpan:'北京的天气'})}
    }}}
connect(ctx,{tray:true},()=>p)
try{
  p.emit('spawn');line({visible:false,barProtocol:1,stopProtocol:1})
  for(let i=0;i<10;i++)await tick()
  const alias=messages.find(m=>m.models).models[0]
  assert.equal(alias,'跟随 DSH 桌面默认模型')
  send(1,alias);await tick()
  current={provider:'B',model:'two'};release();await tick()
  assert.match(messages.find(m=>m.seq===1).message,/忽略旧回复/)
  send(2,alias);await tick()
  assert.equal(messages.find(m=>m.seq===2).lookupSpan,'北京的天气')
  send(3,'A/one');await tick()
  current=null;send(4,alias);await tick()
  assert.match(messages.find(m=>m.seq===4).message,/不可用/)
  assert.deepEqual(calls,['A/one','B/two','A/one'])
  console.log('PASS packaged route: desktop switch during generation, old reply discarded, next request follows, manual override, no silent fallback')
  current={provider:'A',model:'one'}
  let turns=0
  ctx.llm.stream=async function*(r){
    turns++
    assert.doesNotMatch(JSON.stringify(r.messages),/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/)
    yield {type:'text-delta',text:JSON.stringify({route:'desktop'})}
  }
  const frame=(id,turn,seq)=>line({seq,model:alias,task:'整理报表',controls:[],queryOnly:true,queryPlanning:1,
    agent:{id:id.repeat(32),stage:'plan',turn,remaining:40-turn,history:[]}})
  frame('a',1,9001);await tick()
  frame('a',2,9002);frame('a',1,9003);await tick()
  frame('b',1,9004);frame('a',3,9005);await tick()
  assert.equal(turns,3)
  assert.deepEqual(messages.filter(m=>m.seq>=9001).map(m=>[m.seq,m.action]),
    [[9001,'desktopPlan'],[9002,'desktopPlan'],[9004,'desktopPlan']])
  console.log('PASS older turns and superseded task frames cannot cancel a newer generation')
  // Race a delayed plan against correction, stop and provider switch.
  // No child processes, real provider calls or device access.
  const start=performance.now()
  let outstanding=0,peak=0,late=0,seq=5,started=0
  ctx.llm.stream=async function*(r){
    const body=JSON.parse(r.messages[1].content[0].text)
    outstanding++;peak=Math.max(peak,outstanding);started++
    try{
      if(body.task==='旧任务'){
        await new Promise(done=>release=done)
        if(r.signal.aborted)late++
      }
      yield {type:'text-delta',text:JSON.stringify({action:'answer',message:body.task+' '+r.model})}
    }finally{outstanding--}
  }
  const task=text=>{const id=seq++;line({task:text,model:alias,controls:[],seq:id,answerOnly:true});return id}
  for(let i=0;i<1200;i++){
    current=i%2===0?{provider:'A',model:'one'}:{provider:'B',model:'two'}
    messages.length=0
    const old=task('旧任务');await tick()
    const resume=release;release=null
    assert.equal(typeof resume,'function')
    if(i%3===0)line({cancel:true})
    if(i%3===1)current={provider:'C',model:'three'}
    if(i%3===2)task('已被覆盖')
    const fresh=task('新任务'+i)
    if(i%2)await tick()
    resume();await tick();await tick()
    assert.ok(!messages.some(m=>m.seq===old))
    assert.equal(messages.length,1)
    assert.equal(messages[0].seq,fresh)
    assert.equal(messages[0].message,'新任务'+i+' '+current.model)
    assert.equal(outstanding,0)
  }
  assert.equal(started,2400);assert.equal(late,1200)
  console.log('PASS synthetic turns=1200 providerCalls='+started+' abortedLate='+late+' peakInFlight='+peak+' remaining='+outstanding+' ms='+Math.round(performance.now()-start))
}finally{p.kill();dispose()}
