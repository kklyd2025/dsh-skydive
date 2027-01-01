import assert from 'node:assert/strict'
import {plan} from '../../index.js'

async function run(frame,...answers){
  const calls=[]
  const result=await plan({async *stream({messages}){
    calls.push(messages)
    assert.ok(answers.length,'unexpected model request')
    yield {type:'text-delta',text:JSON.stringify(answers.shift())}
  }},{},frame)
  assert.equal(answers.length,0)
  return {calls,result}
}
const agent={turn:1,stage:'read',remaining:39,history:[]}
const read={agent,task:'Read the latest record',lookupBinding:'objective',searchGoal:'哪个版本修复了导入问题',searchTerm:'导入 版本',
  answerOnly:true,allowRecall:true,reviewedSource:true,observation:{partial:true},controls:[{kind:'Text',id:3,name:'版本七修复了导入问题'}]}
const candidate={action:'answer',message:'版本七'}
const proof={resolution:'resolved',verdict:'supported',id:3,quote:'版本七'}
for(const task of ['阅读核对','Read the latest record','履歴を確認']){
  const {result,calls}=await run({...read,task},candidate,proof)
  assert.equal(result.verifiedSnapshot,true)
  const [planner,reviewer]=calls.map(m=>m[0].content[0].text)
  assert.match(planner,/不完整/)
  assert.doesNotMatch(planner,/sourceIds|refine |wait |click|fill/)
  assert.doesNotMatch(reviewer,/只从 decision.actions 选择一步|answer 附|sourceIds/)
  assert.ok(JSON.parse(calls[1][1].content[0].text).partial)
}
assert.equal((await run({...read,lookupBinding:'invalid'})).result.verifiedSnapshot,undefined)
const topic=await run({...read,lookupBinding:'topic',searchGoal:'不可共享的后续操作'},candidate,proof)
assert.doesNotMatch(JSON.stringify(topic.calls),/不可共享的后续操作/)
assert.ok(!topic.result.verifiedSnapshot)
const basic=await run({task:'这里写的是什么',controls:read.controls,answerOnly:true},candidate)
assert.doesNotMatch(basic.calls[0][0].content[0].text,/click|fill|drag|switch/)
console.log('PASS localized task labels, stale binding, narrow topic scope, partial evidence and read-only prompts')
const route={agent:{...agent,stage:'plan'},controls:[],queryOnly:true,queryPlanning:1,lookupPreview:true}
for(const task of ['如何','Who','Qu’est-ce que','何時']){
  const literal=await run({...route,task},{query:task,literalTopic:true})
  if(!task.includes('’'))assert.equal(literal.result.lookupQuery,task)
  else assert.equal(literal.result.lookupQuery,undefined)
}
for(const [task,query] of [['Wann startet die Messe','Messe Start'],['何時開場','開場 時刻'],['图书馆何时闭馆','图书馆 闭馆']]){
  const {calls,result}=await run({...route,task,priorGoal:'旧任务机密',missingField:'origin'},
    {query:task,continuesGoal:false},{query})
  assert.equal(result.lookupQuery,query)
  assert.doesNotMatch(JSON.stringify(calls[1]),/旧任务机密|continuesGoal/)
}
for(const [field,value,task] of [['subject','银杏','银杏的花期'],['origin','杭州','杭州出发的班次'],['date','周五','周五演出']]){
  const {calls,result}=await run({...route,task},{route:'clarify',field,constraints:{[field]:value}},{query:value+' 公告'})
  assert.equal(JSON.parse(calls[1][1].content[0].text).bindings[field],value)
  assert.equal(result.lookupQuery,value+' 公告')
  assert.equal(result.constraints[field],value)
}
console.log('PASS multilingual topic classification, retired context isolation and already supplied conditions')

for(const task of ['古代港口在哪里','Where is the old harbour?']){
  const frame={...route,task,canLaunch:true,windows:[{title:'私有窗口'}]}
  const pub=await run(frame,{query:'old harbour',scope:'public',continueTask:true})
  assert.equal(pub.result.lookupQuery,'old harbour')
  assert.ok(!pub.result.continueTask)
  assert.doesNotMatch(JSON.stringify(pub.calls),/私有窗口|route":"app/)
  for(const decision of [{route:'desktop'},{query:'私人'},{route:'app',label:'古代港口',scope:'public'}]){
    const {result}=await run(frame,decision)
    assert.ok(!result.lookupQuery&&!result.appLabel)
  }
}
for(const task of ['圈出设置','只标注保存在哪里','预演：点击确认']){
  const {result}=await run({...route,task})
  assert.equal(result.action,'desktopPlan')
}
console.log('PASS location questions disambiguated without window data, launch or continuation; explicit annotations remain local')
