import assert from 'node:assert/strict'
import {pathToFileURL} from 'node:url'
const {plan}=await import(process.env.SKYDIVE_FIXTURE_ENTRY?pathToFileURL(process.env.SKYDIVE_FIXTURE_ENTRY):'../../index.js')
const agent={turn:1,remaining:39,stage:'plan',history:[]}
async function run(frame,replies){
  const trace=[],inputs=[]
  const result=await plan({reviewEvent:e=>trace.push(e),async *stream({messages}){
    const payload=messages[1].content
    inputs.push(payload)
    if(trace.at(-1)==='rewrite'||trace.at(-1)==='rewrite-route-clarify'){
      assert.doesNotMatch(JSON.stringify(messages),/隐私片段|伪造词|内部原文/)
    }
    assert.ok(replies.length,'unexpected retry')
    yield {type:'text-delta',text:JSON.stringify(replies.shift())}
  }},{},{agent,controls:[],...frame})
  return {result,trace,inputs}
}
const route={queryOnly:true,queryPlanning:1,lookupPreview:true,hasWindow:true}
const read=(searchGoal,searchTerm,rows)=>({task:searchGoal,searchGoal,searchTerm,lookupBinding:'objective',answerOnly:true,allowRecall:true,
  reviewedSource:true,canRefine:true,agent:{...agent,stage:'read'},controls:rows.map((name,id)=>({id,name,kind:'Text'}))})
const probe=await run({...route,task:'今天天气'},[{query:'今日 天气预报',evidenceField:'location'},{terms:['今天','天气']}])
const expired=read('展览开放时间','展览 时间',['过期公告，隐私片段'])
const rewrite={query:'展览 最新开放公告',method:'primary'}
const stale=[{action:'refine',reason:'stale'},{gap:'stale',required:'内部原文'}, {route:'clarify',field:'date'},rewrite]
const fallback=await run(expired,stale)
const disputed=read('货物是否到仓','到仓 记录',['货物状态：已到仓；同时标记尚未送达'])
const doubt={action:'refine',reason:'conflict'}
const draft={message:'已到仓'}
const proof={verdict:'supported',resolution:'resolved',id:0,quote:'已到仓'}
const other={query:'到仓 物流确认',method:'primary'}
const conflict=await run(disputed,[doubt,draft,process.env.SKYDIVE_FIXTURE_ENTRY?proof:other])
console.log('expanded topic:',probe.result.lookupQuery,'stale:',fallback.result.missingField??fallback.result.action,'conflict:',conflict.result.action,'copyable:',!!conflict.result.copyable)
if(process.env.SKYDIVE_FIXTURE_ENTRY){
  assert.equal(probe.result.lookupQuery,'今日 天气预报')
  assert.equal(fallback.result.missingField,'date')
  assert.ok(conflict.result.copyable)
}else{
  assert.equal(probe.result.lookupQuery,'今天 天气')
  assert.equal(probe.result.evidenceField,'location')
  assert.equal(fallback.result.action,'reviewQuery')
  assert.equal(fallback.result.lookupGap,'stale')
  assert.ok(!JSON.parse(fallback.inputs.at(-1)[1].text).allowed.includes('clarify'))
  assert.equal(conflict.result.action,'reviewQuery')
  assert.equal(conflict.result.lookupGap,'conflict')
  assert.ok(!conflict.result.copyable)
  const repeated=await run(expired,[{action:'refine',reason:'stale'},{gap:'stale',required:'新证据'},{route:'clarify',field:'location'},{route:'clarify',field:'subject'}])
  assert.ok(!repeated.result.lookupQuery&&!repeated.result.missingField)
  const multi=read('货物是否到仓','到仓 记录',[disputed.controls[0].name,'内部原文：标题'])
  const repeat=await run(multi,[doubt,draft,proof,other])
  assert.equal(repeat.result.action,'reviewQuery')
  assert.equal(JSON.parse(repeat.inputs[2][0].text).challenge,'conflict')
  const invented=await run({...route,task:'附近书店'},[{query:'远处 书店'},{terms:['伪造词']}])
  assert.ok(!invented.result.lookupQuery)
  const inferred=await run({...route,task:'附近书店'},[{query:'外地 书店',location:'外地'},{terms:['附近','书店']}])
  assert.equal(inferred.result.lookupQuery,'附近 书店')
  assert.equal(inferred.result.evidenceField,'location')
  console.log('PASS independent topic binding, source-only rewrite, unresolved challenge, bounded recovery and privacy')
}

if(!process.env.SKYDIVE_FIXTURE_ENTRY){
  const audit=await run(disputed,[{action:'answer',message:'已到仓'},proof,{gap:'conflict'},other])
  assert.equal(audit.result.action,'reviewQuery')
  assert.equal(audit.result.lookupGap,'conflict')
  assert.ok(!audit.result.copyable)
  assert.equal(JSON.parse(audit.inputs[2][0].text).candidate,undefined)
  const desktop={task:'移动所选项目',agent:{...agent,managed:true,stage:'observe',canClarify:true},observation:{cause:'refresh'},controls:[]}
  const fixed=await run(desktop,[{action:'askUser'},{field:'target'}])
  assert.equal(fixed.result.missingField,'target')
  const invalid=await run(desktop,[{action:'unknown'},{field:'target',action:'click'}])
  assert.equal(invalid.result.action,'answer')
  console.log('PASS blind source challenge and non-executable clarification repair')
}
