import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const task='周边展馆开放时间'
const frame={task,searchGoal:task,searchTerm:'展馆 开放时间',controls:[{kind:'Text',id:1,name:'仅显示推荐，禁止回传'}],
  lookupBinding:'objective',answerOnly:true,reviewedSource:true,canRefine:true,allowRecall:true,
  preferOriginal:true,environmentSource:'denied',evidenceField:'location',agent:{stage:'read',turn:1,remaining:39,history:[]}}
async function run(extra,...more){
 const script=[{action:'clarify',field:'location'},{gap:'missing',required:'适用地区'},...more]
 const stages=[]
 const result=await plan({reviewEvent:e=>stages.push(e),async *stream({messages}){
   if(stages.at(-1)==='scope-discovery')assert.doesNotMatch(JSON.stringify(messages),/禁止回传|周边展馆|适用地区/)
   assert.ok(script.length)
   yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},{...frame,...extra})
 assert.equal(script.length,0)
 return result
}
const candidate={query:'exhibition hours'},ok={equivalent:true,public:true}
const result=await run({},candidate,ok)
assert.equal(result.action,'reviewQuery')
assert.equal(result.lookupQuery,candidate.query)
assert.ok(result.equivalentTopic&&result.isolatedRewrite)
for(const args of [[{},candidate,{equivalent:false,public:true}],[{},candidate,{...ok,url:'other'}],
 [{},{query:'展馆 开放时间'}],[{},{query:'https://example.org'}],[{},{query:'abc123'}],
 [{attemptedMethods:['alternative']}],[{preferOriginal:false}],[{bindings:{subject:'展馆'}}]]){
 const blocked=await run(...args)
 assert.equal(blocked.missingField,undefined)
 assert.ok(!blocked.lookupQuery)
}
console.log('PASS denied device access, isolated topic discovery, semantic veto, no page leakage and bounded retries')
const card=[{id:2,kind:'Text',name:'适用区域 松林区'},{id:3,kind:'Text',name:'博物馆开放 09时至17时'}]
const reply={action:'answer',message:'按松林区页面，博物馆开放 09时至17时'}
for(const value of ['松林区','不存在的地区']){
 const script=[reply,{resolution:'resolved',verdict:'supported',id:3,quote:card[1].name,fieldId:2,value}]
 const output=await plan({async *stream({messages}){
   const payload=JSON.parse(messages[1].content[0].text)
   assert.equal(payload.decision.environmentSource,'denied')
   assert.ok(script.length)
   yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},{...frame,controls:card})
 assert.equal(!!output.verifiedSnapshot,value==='松林区')
}
console.log('PASS public result scope from a separate card row and rejection of ungrounded region')
for(const field of ['origin','destination','date','subject','constraint']){
 const request={...frame,task:'铁路时刻查询',searchGoal:'铁路时刻查询',searchTerm:'铁路 时刻',evidenceField:field,environmentSource:undefined}
 const script=[{action:'clarify',field},{gap:'missing',required:'缺少限定'},{query:'rail timetable'},ok]
 const result=await plan({async *stream(){
   assert.ok(script.length)
   yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},request)
 assert.equal(result.action,'reviewQuery')
 assert.equal(result.lookupQuery,'rail timetable')
 assert.equal(script.length,0)
}
console.log('PASS shared public discovery for endpoints, time, subject and constraints')
