import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const goal='把这份报表按时间排列'
const controls=[{id:4,name:'按时间升序',kind:'Button'}]
const run=async(stage,decisions,extra={})=>{
  const calls=[]
  const service={async *stream({messages}){
    calls.push(messages)
    assert.doesNotMatch(JSON.stringify(messages),/private-session-id|旧的输入/)
    assert.ok(decisions.length,'unexpected extra model call')
    yield {type:'text-delta',text:JSON.stringify(decisions.shift())}
  }}
  const first=stage==='plan'
  const data={task:goal,seq:1,queryOnly:first,queryPlanning:1,lookupPreview:false,canLaunch:true,
    controls:first?[]:controls,windows:[{id:0,title:'来源',active:true},{id:1,title:'目标'}],
    agent:{id:'private-session-id',stage,turn:3,remaining:37,history:first?[]:['switch:bound']},
    observation:{canWait:true,canCheck:true,avoid:[]},steps:first?[]:['旧的输入'],...extra}
  const result=await plan(service,{},data)
  assert.equal(decisions.length,0)
  if(first)assert.doesNotMatch(JSON.stringify(calls[0][1]),/来源|按时间升序/)
  return result
}
assert.equal((await run('plan',[{route:'desktop'}])).action,'desktopPlan')
assert.equal((await run('plan',[{route:'reply',message:'你好'}])).message,'你好')
assert.equal((await run('plan',[{route:'app',label:'画板'}],{task:'用画板缩小画布'})).action,'appPlan')
assert.notEqual((await run('plan',[{route:'app',label:'终端'}])).action,'appPlan')
assert.equal((await run('plan',[{route:'clarify',field:'target'}])).missingField,'target')
assert.equal((await run('plan',[{route:'desktop',continuesGoal:true}],{task:'第二份',priorGoal:goal,missingField:'target'})).continuesGoal,true)
const query={query:'开放课程',location:null,continueTask:true}
const compound={task:'找到开放课程然后打开下一节',lookupPreview:true}
assert.equal((await run('plan',[{...query,topic:'开放课程'}],compound)).lookupSpan,'开放课程')
assert.equal((await run('plan',[{...query,topic:'未指定的内容'}],compound)).lookupSpan,undefined)
assert.equal((await run('plan',[query])).lookupQuery,undefined)
assert.equal((await run('plan',[query],{lookupPreview:true})).continueTask,true)
assert.equal((await run('plan',[query],{lookupPreview:true,answerOnly:true})).continueTask,undefined)
assert.equal((await run('observe',[{action:'switch',window:1}])).window,1)
assert.equal((await run('observe',[{action:'click',id:4}])).id,4)
assert.equal((await run('verify',[{action:'wait'}])).action,'wait')
const done={action:'answer',outcome:'done',message:'已经按时间排列',evidenceId:7,evidence:'按时间升序'}
assert.match((await run('verify',[done,done])).message,/证据/)
assert.equal((await run('verify',[done,{action:'wait'}])).action,'wait')
const proof={...done,evidenceId:4}
assert.equal((await run('verify',[proof],{controls:[{id:4,kind:'Text',name:'状态：按时间升序'}]})).message,done.message)
for(const observation of [{effect:{status:'unconfirmed'}},{avoid:[4]}])
  assert.match((await run('verify',[proof,proof],{observation})).message,/证据/)
assert.match((await run('verify',[proof,proof],{controls:[{id:4,kind:'Button',name:'取消'}]})).message,/证据/)
assert.equal((await run('read',[{action:'click',id:4}],{answerOnly:true})).action,'answer')
console.log('PASS simulated planner: 19 cases covering application, clarification, scope, handoff, evidence, recovery and read-only')
const proposal={action:'requestWindow',label:'统计面板'}
const cross={task:'把统计面板中的总数告诉我',canRequestWindow:true}
assert.deepEqual(await run('observe',[proposal],cross),{action:'requestWindow',appLabel:'统计面板'})
for(const override of [{canRequestWindow:false},{task:'转换单位'},{answerOnly:true}]){
  const rejected=await run('observe',[proposal],{...cross,...override}).catch(()=>null)
  assert.notEqual(rejected?.action,'requestWindow')
}
const repeat={action:'click',id:4}
const reviewScope={agent:{turn:4,remaining:36,stage:'verify',history:['click:dispatched'],sources:[1],canReobserve:true},
  observation:{canWait:true,canCheck:true,avoid:[4],effect:{status:'unconfirmed'}}}
assert.equal((await run('verify',[repeat,repeat],reviewScope)).action,'reobserve')
assert.equal((await run('verify',[done],reviewScope)).action,'reobserve')
assert.equal((await run('plan',[{route:'app',label:'画板',continuesGoal:true}],{priorGoal:'把画布缩小',missingField:'application',task:'画板'})).continuesGoal,true)
console.log('PASS exact window request, rejected scope expansion, bounded re-observation, application continuation')
const onward={task:'用甲面板和乙面板核对报表',canRequestApplication:true,canRequestWindow:true,
  agent:{managed:true,turn:5,remaining:35,stage:'verify',history:['launch:bound','select:verified']}}
const activate={action:'requestApplication',label:'乙面板'}
assert.deepEqual(await run('verify',[activate],onward),{action:'requestApplication',appLabel:'乙面板'})
for(const [data,change] of [[{agent:{...onward.agent,targetInputs:['甲面板']}},{}],[{canRequestApplication:false},{}],[{canRequestWindow:false},{}],[{}, {label:'其他软件'}],[{}, {args:'--run'}],[{}, {carryId:2}],[{answerOnly:true},{}]]){
  const response=await run('verify',[{...activate,...change}],{...onward,...data}).catch(()=>null)
  assert.notEqual(response?.action,'requestApplication')
}
console.log('PASS mid-task application proposal, exact user names only, no extra arguments, disabled and read-only scope')
const chosen={action:'switch',window:1}
const incomplete={...onward,observation:{partial:true,canWait:true}}
assert.deepEqual(await run('verify',[chosen],incomplete),{action:'wait'})
assert.equal((await run('verify',[chosen],{...incomplete,task:'切换到目标'})).action,'switch')
assert.equal((await run('verify',[chosen],{...incomplete,observation:{partial:true,canWait:false}})).action,'answer')
console.log('PASS incomplete view waits before speculative switch, respects explicit window, bounded stop')
assert.deepEqual(await run('verify',[chosen,activate],onward),{action:'requestApplication',appLabel:'乙面板'})
assert.equal((await run('verify',[chosen,chosen],onward)).action,'switch')
assert.equal((await run('verify',[chosen,{action:'switch',window:0}],onward)).action,'answer')
assert.equal((await run('verify',[chosen,{...activate,label:'其他软件'}],onward)).action,'answer')
assert.equal((await run('verify',[{...chosen,carryId:4},activate],onward)).action,'answer')
console.log('PASS ambiguous target rechecked, disagreement and carrying a quote into another app blocked')
for(const mode of ['once','twice','partial','cancel']){
  let calls=0
  const ac=new AbortController()
  const pending=plan({async *stream(){
    calls++
    if(calls===2&&mode==='once'){yield {type:'text-delta',text:JSON.stringify({action:'answer',message:'ok'})};return}
    if(mode==='partial')yield {type:'text-delta',text:'{'}
    if(mode==='cancel')ac.abort()
    yield {type:'finish',reason:{kind:'error',failure:{code:'TIMEOUT'}}}
  }},{},{seq:1,task:'概述',controls,answerOnly:true},ac.signal)
  if(mode==='once')assert.equal((await pending).message,'ok')
  else await assert.rejects(pending,mode==='cancel'?{name:'AbortError'}:/TIMEOUT/)
  assert.equal(calls,['once','twice'].includes(mode)?2:1)
}
console.log('PASS one empty timeout retry only, no retry after partial generation or cancellation')
