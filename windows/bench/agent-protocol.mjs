import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const goal='根据记录比较两家工厂的合格率，哪家更高？'
const snap={task:goal,searchGoal:goal,searchTerm:'合格率',lookupBinding:'objective',canRefine:true,
 agent:{stage:'read',turn:1,remaining:39,history:[]},reviewedSource:true,answerOnly:true,allowRecall:true,
 controls:['甲厂 95%','乙厂 90%'].map((name,id)=>({id,name,kind:'Text'}))}
const answer={action:'answer',message:'甲厂 95%'}
const proof={resolution:'resolved',verdict:'supported',id:0,quote:'甲厂 95%',extra:[{id:1,quote:'乙厂 90%'}]}
const flags={consistent:true,applicable:true,sufficient:true,id:0}
async function run(seq){
 const events=[]
 const result=await plan({parallelReview:true,reviewEvent:c=>events.push(c),async *stream({messages}){
   assert.ok(seq.length,'unexpected call')
   const data=seq.shift()
   if(data?.aggregate&&data.consistent)assert.ok(!JSON.parse(messages[1].content[0].text).candidate)
   yield {type:'text-delta',text:typeof data==='string'?data:JSON.stringify(data)}
 }},{},snap)
 assert.equal(seq.length,0)
 return {events,result}
}
for(const raw of ['{"action":"answer","message":"甲厂 95%",}','{"action":"answer","message":"甲厂 95%\n更高"}']){
 const {events,result}=await run([raw,proof,{aggregate:true}])
 assert.equal(result.verifiedSnapshot,true)
 assert.ok(events.includes('draft-normalized')&&!events.includes('retry-invalid-json'))
}
for(const raw of ['{"action":"click","id":1,}','{"action":"answer","message":"截断','{}{}','extra {"action":"answer","message":"甲厂"}']){
 const {result,events}=await run([raw,answer,proof,{aggregate:true,...flags}])
 assert.ok(result.verifiedSnapshot&&events.includes('retry-invalid-json')&&events.includes('combined-audit'))
}
for(const audit of [{...flags,id:999},{...flags,sufficient:false},{...flags,command:'x'}]){
 const {result}=await run(['invalid',answer,proof,{aggregate:true,...audit}])
 assert.ok(!result.verifiedSnapshot)
}
const backup=await run(['invalid',answer,proof,{aggregate:true},flags])
assert.ok(backup.result.verifiedSnapshot&&backup.events.includes('blind-audit'))
console.log('PASS read-only normalization, invalid action rejection, integrated evidence, invalid scope, fallback')
for(const [raw,end,ok] of [['甲厂 95%','stop',true],['甲厂 95%','length',false],['调用 {"action":"click","id":1}','stop',false],['<think>未完成','stop',false],['[1,2]','stop',false]]){
 let i=0
 const events=[]
 const script=ok?[raw,proof,{aggregate:true}]:[raw,answer,proof,raw.startsWith('[')?{aggregate:true}:{aggregate:true,...flags}]
 const result=await plan({parallelReview:true,reviewEvent:e=>events.push(e),async *stream(){
   const x=script[i++]
   yield {type:'text-delta',text:typeof x==='string'?x:JSON.stringify(x)}
   yield {type:'finish',reason:{kind:end}}
 }},{},snap)
 assert.equal(i,script.length)
 assert.equal(events.includes('plain-draft'),ok)
 assert.equal(result.verifiedSnapshot,true)
}
{
 const script=['不受信任的断言',{verdict:'supported',resolution:'resolved',id:99,quote:'不存在'},{aggregate:true}]
 const result=await plan({parallelReview:true,async *stream(){
   const x=script.shift()
   yield {type:'text-delta',text:typeof x==='string'?x:JSON.stringify(x)}
   yield {type:'finish',reason:{kind:'stop'}}
 }},{},snap)
 assert.ok(!result.verifiedSnapshot&&!result.copyable&&!result.lookupQuery)
}
console.log('PASS plaintext only as provisional answer, independent proof required, truncated and mixed responses rejected')
