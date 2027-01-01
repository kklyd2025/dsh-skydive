import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const task='查今天展厅开放时段'
const frame={task,searchGoal:task,searchTerm:'展厅 时间',lookupBinding:'objective',canRefine:true,
  agent:{stage:'read',turn:1,remaining:39,history:[]},reviewedSource:true,answerOnly:true,allowRecall:true,
  controls:[{id:8,kind:'Text',name:'本馆今日开放时间09点至17点'},{id:9,kind:'Button',name:'其他场馆'}]}
const draft={action:'answer',message:'今日09点至17点'}
const proof={resolution:'resolved',verdict:'supported',id:8,quote:'今日开放时间09点至17点'}
const audit={consistent:true,applicable:true,sufficient:true}
async function run(data,...steps){
 const events=[]
 const result=await plan({reviewEvent:e=>events.push(e),async *stream({messages}){
   const body=data.queryOnly?{}:JSON.parse(messages[1].content[0].text)
   if(events.at(-1)==='source-recheck'){
     assert.deepEqual(body.sourceChoices.map(x=>x.id),[12,24])
     assert.ok(!body.rows&&!body.candidate&&!JSON.stringify(body).includes('forged'))
   }
   if(events.at(-1)==='assess')assert.ok(!body.candidate)
   assert.ok(steps.length,'unexpected request '+events)
   yield {type:'text-delta',text:JSON.stringify(steps.shift())}
 }},{},data)
 assert.equal(steps.length,0)
 return result
}
const good=await run(frame,draft,proof,{gap:'missing'},{message:draft.message},proof,audit)
assert.equal(good.message,draft.message)
assert.ok(!(await run(frame,draft,proof,{gap:'missing'},{action:'click',id:9})).verifiedSnapshot)
const linked={...frame,preferOriginal:true,carryRoute:'test',sourceChoices:[{id:12,host:'site-0'},{id:24,host:'site-1'}],
 controls:[{id:12,kind:'Hyperlink',name:'今日公告'},{id:24,kind:'Hyperlink',name:'场馆日程'}]}
const pick={action:'sources',sourceIds:[12,24]}
const invalid={action:'sources',sourceIds:[0,1]}
assert.deepEqual((await run(linked,invalid,pick)).sourceIds,pick.sourceIds)
for(const bad of [invalid,{...pick,url:'forged'},{action:'click',id:12},{action:'stop'}])
 assert.equal((await run(linked,invalid,bad)).action,'answer')
const ask={action:'clarify',field:'location'}
const exhausted={action:'exhausted',reason:'userOnly',excluded:[12,24]}
const scoped={...linked,evidenceField:'location',environmentSource:'denied',publicLookup:true}
assert.equal((await run(scoped,ask,exhausted,pick)).action,'sources')
assert.equal((await run(scoped,ask,exhausted,{action:'stop'},{gap:'missing',required:'个人偏好',userOnly:true})).missingField,'location')
console.log('PASS evidence arbitration, capability binding, refusal, public scope and personal choice')
for(const [goal,rows,value] of [
 ['按规则甲组属于哪一级，只给级别',['满80分为银级，满90分为金级','甲组最终成绩85分'],'银级'],
 ['哪个车站更远，只给名称',['南站距离三公里','北站距离六公里'],'北站']
]){
 const base={...frame,task:goal,searchGoal:goal,searchTerm:goal,controls:rows.map((name,id)=>({id,name,kind:'Text'}))}
 const candidate={action:'answer',message:value}
 const verified={verdict:'supported',resolution:'resolved',id:0,quote:rows[0],extra:[{id:1,quote:rows[1]}]}
 const derived={conclusion:value,ids:[1,0]}
 const verbose={...derived,conclusion:'结论为'+value}
 const same={answer:value,ids:[0,1],equivalent:true}
 for(const verdict of [same,{...same,ids:[1]},{...same,equivalent:false},{...same,answer:'另一项'},{...same,action:'click'}]){
   const out=await run(base,candidate,verified,verbose,verdict)
   assert.equal(!!out.verifiedSnapshot,verdict===same)
 }
 for(const audit of [derived,{...derived,ids:[0,0]},{...derived,ids:[0,2]},{...derived,conclusion:'其他结论'},{...derived,action:'click'}]){
  const result=await run(base,candidate,verified,audit)
  assert.equal(!!result.verifiedSnapshot,audit===derived)
 }
}
console.log('PASS independent inference from multiple records and citation validation')
const originalGoal='请查询本周展馆日程，打开原文核实'
const intent=await run({task:originalGoal,queryOnly:true,queryPlanning:1,lookupPreview:true,canLaunch:true,hasWindow:true,controls:[],
 agent:{stage:'plan',turn:1,remaining:39,history:[]}},{query:'展馆 日程',topic:'展馆',continueTask:true,delivery:'original'})
assert.ok(intent.requiresOriginal&&!intent.continueTask&&intent.lookupSpan===originalGoal)
const required={...scoped,requiresOriginal:true}
const selected=await run(required,draft,pick)
assert.deepEqual(selected.sourceIds,pick.sourceIds)
assert.ok(!(await run({...required,canRefine:false,sourceChoices:[]},draft)).verifiedSnapshot)
const {compareDocuments}=await import('../../index.js')
for(const path of ['資料','Überblick','東京','%2F','%25','%C0%AF','%E7%99%BB%E5%BD%95','%EF%BC%8F','%E2%80%AE','a?b=1']){
 const url=new URL('https://public.example/'+path).href
 let calls=0
 await compareDocuments(task,'',[url],async()=>null,undefined,async()=>{calls++;throw Error('offline')})
 assert.equal(calls,/^[\p{L}]+$/u.test(path)?1:0)
}
console.log('PASS read-only delivery, no summary substitution and encoded document paths')

const panel={...frame,publicLookup:true,evidenceField:'location',environmentSource:'denied',
 controls:[{kind:'Text',id:8,name:'本站服务范围：西区'},{kind:'Text',id:9,name:'西区展厅今日开放至17点'}]}
const evidence={verdict:'supported',resolution:'resolved',fieldId:8,value:'西区',id:9,quote:'今日开放至17点'}
for(const judgment of [evidence,{...evidence,fieldId:5},{...evidence,value:'东区'},{...evidence,quote:'今日开放至18点'}]){
 const out=await run(panel,{partialAnswer:'按本站西区安排，展厅今日开放至17点。'},judgment)
 assert.equal(!!out.verifiedSnapshot,judgment===evidence)
}
console.log('PASS independent scope resolution requires a bound scope and evidence')
