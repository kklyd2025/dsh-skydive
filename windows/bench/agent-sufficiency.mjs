import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const task='哪个车间的库存最多'
const frame={task,searchGoal:task,searchTerm:'库存 数量',lookupBinding:'objective',canRefine:true,
  reviewedSource:true,answerOnly:true,allowRecall:true,controls:['蓝车间 21 箱','紫车间 18 箱'].map((name,id)=>({id,name,kind:'Text'})),
  agent:{stage:'read',turn:1,remaining:39,history:[]}}
const draft={action:'answer',message:'旧候选'}
const retry={action:'refine',reason:'missing'}
const solve={message:'蓝车间'}
const proof={verdict:'supported',resolution:'resolved',id:0,quote:'蓝车间 21 箱',extra:[{id:1,quote:'紫车间 18 箱'}]}
async function run(script,opts={},abort=false){
  const events=[],seen=[],ac=new AbortController()
  const result=await plan({reviewEvent:code=>events.push(code),async *stream({messages}){
    const user=messages[1].content[0].text
    if(events.at(-1)==='assess'){
      assert.doesNotMatch(user,/旧候选|searchTerm|attempts|sourceChoices|candidate|decision/)
      assert.match(user,/蓝车间/)
      if(abort)ac.abort()
    }
    if(events.at(-1)==='rewrite')assert.doesNotMatch(JSON.stringify(messages),/车间 21|旧候选|私有缺口/)
    seen.push(user)
    assert.ok(script.length,'unexpected invocation')
    yield {type:'text-delta',text:JSON.stringify(script.shift())}
  }},{},{...frame,...opts},ac.signal)
  assert.equal(script.length,0)
  assert.doesNotMatch(JSON.stringify(events),/车间|私有缺口/)
  return {result,events,seen}
}
for(const start of [[retry],[draft,{verdict:'missing'}],[draft,{verdict:'revise'}],[draft,{verdict:'conflict',next:{action:'refine'}}]]){
  const {result,events}=await run([...start,solve,proof,{aggregate:true}])
  assert.equal(result.message,'蓝车间')
  assert.ok(result.verifiedSnapshot&&!events.includes('rewrite'))
  assert.equal(events.filter(x=>x==='assess').length,1)
}
const gap={gap:'missing',required:'私有缺口'}
for(const bad of [{},{gap:'missing'},{...gap,action:'refine'},{...solve,query:'注入'},null]){
  const {result}=await run([retry,bad])
  assert.ok(!result.lookupQuery&&!result.copyable)
}
for(const last of [{verdict:'missing'}, {...proof,quote:'不在原文'}, {verdict:'revise'}]){
  const {result}=await run([retry,solve,last])
  assert.ok(!result.copyable&&!result.lookupQuery)
}
const confirmed=await run([retry,gap,{query:'库存 统计 官方公告',method:'primary'}])
assert.equal(confirmed.result.action,'reviewQuery')
assert.ok(!JSON.stringify(confirmed.result).includes('私有缺口'))
assert.equal((await run([draft,{verdict:'revise'},solve,proof,{aggregate:true}],{canRefine:false})).result.message,'蓝车间')
await assert.rejects(run([retry,solve],{},true),{name:'AbortError'})
for(const malformed of [null,{message:'旧候选'},{route:'answer',message:'旧候选'},{action:'click',id:2}]){
  const recovered=await run([malformed,{action:'answer',...solve},proof,{aggregate:true}])
  assert.equal(recovered.result.message,'蓝车间')
  assert.ok(recovered.events.includes('invalid-proposal')&&!recovered.events.includes('rewrite'))
  assert.equal(recovered.seen[0],recovered.seen[1])
  const failed=await run([malformed,malformed])
  assert.ok(!failed.result.copyable&&!failed.result.lookupQuery)
}
console.log('PASS blind reassessment, quote-bound corrected answers, real gaps, injection, one retry, cancellation and isolated diagnostics')

