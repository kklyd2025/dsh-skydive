import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const goal='本次航程是否按计划抵达'
const base={searchGoal:goal,task:'总结搜索结果，回答「'+goal+'」',searchTerm:'航程 抵达',
  controls:[{id:1,kind:'Text',name:'原始记录：航行120分钟。'},{id:2,kind:'Hyperlink',name:'原站'},
    {id:3,kind:'Hyperlink',name:'次站'}],canRefine:true,allowRecall:true,answerOnly:true,reviewedSource:true,
  agent:{stage:'read',remaining:39,history:[],turn:1},observation:{cause:'handoff',canWait:true},
  sourceChoices:[{id:2,host:'site-1'},{id:3,host:'site-2'}],carryRoute:'test'}
const draft={action:'answer',message:'全程2小时'}
async function run(frame,...script){
  const seen=[]
  const result=await plan({async *stream({messages}){
    assert.ok(script.length,'unexpected dispatch')
    seen.push(messages)
    yield {type:'text-delta',text:JSON.stringify(script.shift())}
  }},{},frame)
  assert.equal(script.length,0)
  return {result,seen}
}
for(const next of [{action:'stop'},{action:'wait'},{action:'clarify',field:'origin'},
   {action:'sources',sourceIds:[2,3]},{action:'refine'},{action:'click',id:2},{action:'answer',message:'伪造'}]){
  const rewrite=['refine','clarify','stop'].includes(next.action)?[{gap:'conflict',required:'计划抵达记录'},{query:'航程 抵达 公告',method:'primary',location:null}]:[]
  const {result,seen}=await run(base,draft,{verdict:'conflict',next},...rewrite)
  const frame=JSON.parse(seen[0][1].content[0].text)
  assert.ok(frame.decision.actions.includes('wait'))
  assert.equal(frame.execution.goal,goal)
  assert.deepEqual(JSON.parse(seen[1][1].content[0].text).decision,frame.decision)
  assert.equal(result.action,({stop:'reviewQuery',wait:'wait',sources:'sources',refine:'reviewQuery',clarify:'reviewQuery'})[next.action]??'answer')
  if(rewrite.length)assert.equal(result.lookupGap,'conflict')
  assert.equal(result.missingField,undefined)
  assert.ok(!frame.decision.actions.includes('clarify'))
  assert.ok(!result.copyable&&!result.verifiedSnapshot)
  assert.doesNotMatch(JSON.stringify(result),/伪造|全程/)
  if(rewrite.length)assert.doesNotMatch(JSON.stringify(seen[3]),/航行120分钟|全程2小时|次站/)
}
const retry=await run({...base,attemptedMethods:['time','primary'],attemptedGaps:['stale','private-page-secret']},{action:'stop'},{gap:'missing',required:'记录'},{route:'stop'})
const state=JSON.parse(retry.seen[0][1].content[0].text).decision
assert.deepEqual(state.history,[{method:'time',reason:'stale'},{method:'primary',reason:'missing'}])
assert.doesNotMatch(JSON.stringify(retry.seen),/private-page-secret/)
const proof={resolution:'resolved',verdict:'supported',id:1,quote:'航行120分钟'}
const ok=await run(base,draft,proof,{consistent:true,applicable:true,sufficient:true,id:1})
assert.equal(ok.result.message,'全程2小时')
assert.equal(ok.result.verifiedSnapshot,true)
for(const invalid of [{...proof,quote:'伪造'},{...proof,id:99},{...proof,next:{action:'click'}}])
  assert.ok(!(await run(base,draft,invalid)).result.copyable)
for(const field of ['subject','location','date','origin','constraint']){
  const {result}=await run({...base,evidenceField:field},draft,{verdict:'missing',next:{action:'sources',sourceIds:[2,3]}})
  assert.equal(result.action,'sources')
}
for(const [field,value] of [['location','西区'],['date','周三'],['origin','甲站']]){
  const frame={...base,evidenceField:field,controls:[{id:1,kind:'Text',name:value+'班次按时抵达'}]}
  const ask={action:'clarify',field}
  const independent={message:value+'班次按时抵达'}
  const proof={resolution:'resolved',verdict:'supported',id:1,quote:independent.message,fieldId:1,value}
  const accepted=await run(frame,ask,independent,proof,{consistent:true,applicable:true,sufficient:true,id:1})
  assert.equal(accepted.result.verifiedSnapshot,true)
  assert.equal(JSON.parse(accepted.seen[1][1].content[0].text).candidate,undefined)
  assert.equal((await run(frame,ask,{gap:'missing',required:'缺少对应范围',userOnly:true})).result.missingField,field)
  assert.ok(!(await run(frame,ask,independent,{...proof,value:'伪造'})).result.copyable)
}
console.log('PASS independent missing-field audit, grounded evidence, unknown and forged fields')
const choice=await run({...base,bindings:{subject:'航程'}},{action:'clarify',field:'subject'},{gap:'missing',required:'必要记录'},{route:'stop'})
assert.equal(choice.result.missingField,undefined)
const denied=await run({...base,canRefine:false,observation:{}},draft,{verdict:'missing',next:{action:'wait'}})
assert.equal(denied.result.action,'answer')
console.log('PASS same observation, independent model choices, tool bounds, evidence references and conversion')

for(const resolution of ['conflict','stale','mismatch','missing']){
  const {result}=await run(base,draft,{...proof,resolution,next:{action:'sources',sourceIds:[2,3]}})
  assert.equal(result.action,'sources')
  assert.ok(!result.copyable&&!result.verifiedSnapshot&&!result.message)
}
for(const resolution of [undefined,'invented',false]){
  const {result}=await run(base,draft,{...proof,resolution})
  assert.ok(!result.copyable&&!result.verifiedSnapshot)
}
console.log('PASS accurate quote does not close unresolved tasks, unknown completion rejected')
