import assert from 'node:assert/strict'
import {plan} from '../../index.js'
import {setTimeout as delay} from 'node:timers/promises'
const task='核实展馆开放时间'
const base={task,searchGoal:task,searchTerm:'展馆 时间',lookupBinding:'objective',canRefine:true,
  agent:{stage:'read',turn:1,remaining:39,history:[]},reviewedSource:true,answerOnly:true,allowRecall:true,
  controls:[{id:8,kind:'Text',name:'开馆时间为09点'}]}
const draft={action:'answer',message:'已核对，09点开放'}
const proof={resolution:'resolved',verdict:'supported',id:8,quote:'开馆时间为09点'}
const audit={consistent:true,applicable:true,sufficient:true}
for(const mode of ['serial','parallel','busy','stop','failure','reverse']){
 let active=0,peak=0,slots=0,requests=0,aborted=false
 const reserve=()=>{
   if(slots&&mode==='busy')throw Error('at capacity')
   slots++
   return {release(){slots--},track:p=>p}
 }
 const ac=new AbortController()
 const start=performance.now()
 const service={parallelReview:mode!=='serial',async *stream({messages,signal}){
   const index=++requests
   if(index===1){yield {type:'text-delta',text:JSON.stringify(draft)};return}
   const body=JSON.parse(messages[1].content[0].text)
   if(index===3)assert.ok(!JSON.stringify(body).includes(draft.message)&&!body.candidate)
   active++;peak=Math.max(peak,active)
   try{
     if(index===3&&mode==='stop')ac.abort()
     if(index===3&&mode==='failure')throw Error('unavailable')
     await delay(mode==='reverse'&&index===2?90:45,null,{signal})
     yield {type:'text-delta',text:JSON.stringify(index===2?proof:audit)}
   }finally{if(signal.aborted)aborted=true;active--}
 }}
 const run=plan(service,{},base,ac.signal,undefined,reserve)
 if(mode==='stop'||mode==='failure'){
   await assert.rejects(run,mode==='stop'?{name:'AbortError'}:/unavailable/)
   await delay(5)
   assert.ok(aborted)
 }else assert.equal((await run).message,draft.message)
 assert.equal(slots,0)
 assert.equal(active,0)
 assert.equal(requests,3)
 assert.equal(peak,['busy','serial'].includes(mode)?1:2)
 console.log('PASS',mode,'peak',peak,'ms',Math.round(performance.now()-start))
}
const source={...base,preferOriginal:true,carryRoute:'route',sourceChoices:[{id:5,host:'site-1'}],
 controls:[...base.controls,{id:5,kind:'Hyperlink',name:'公告'}]}
const events=[]
const script=[draft,proof,audit]
const result=await plan({parallelReview:true,reviewEvent:e=>events.push(e),async *stream(){
 assert.ok(script.length)
 yield {type:'text-delta',text:JSON.stringify(script.shift())}
}},{},source,AbortSignal.timeout(2000))
assert.equal(result.message,draft.message)
assert.equal(script.length,0)
assert.ok(events.includes('draft')&&events.includes('verify'))
const items=[[8,'09点'],[9,null]]
const rows=[draft,{verdict:'extract',items},{items}]
const joined=await plan({parallelReview:true,async *stream(){
 assert.ok(rows.length)
 yield {type:'text-delta',text:JSON.stringify(rows.shift())}
}},{},{...base,controls:[...base.controls,{kind:'Text',name:'闭馆16点',id:9}]})
assert.equal(rows.length,0)
assert.equal(joined.message,'09点')
console.log('PASS contextual draft still verified and two independent selections reused')
let count=0,discarded=false
const rejected=await plan({parallelReview:true,async *stream({signal}){
  const i=++count
  if(i===3){
    try{await delay(5000,null,{signal})}finally{discarded=signal.aborted}
    throw Error('a rejected draft waited for a redundant audit')
  }
  if(i===2)await delay(10)
  yield {type:'text-delta',text:JSON.stringify(i===1?draft:i===2?{verdict:'conflict'}:{query:'展馆 时间 公告',method:'primary',location:null})}
}},{},base,AbortSignal.timeout(1500))
assert.equal(rejected.action,'reviewQuery')
assert.equal(count,4)
assert.ok(discarded)
console.log('PASS negative verdict cancels a stalled peer before isolated rewrite')
for(const state of ['bound','unconfirmed']){
 const frame={...base,agent:{...base.agent,turn:4,remaining:36,history:['switch:bound','revision:changed','openLink:dispatched','openLink:'+state]}}
 let i=0
 const replies=[draft,proof,audit]
 const verified=await plan({parallelReview:true,async *stream({messages}){
   const data=JSON.parse(messages[1].content[0].text)
   assert.deepEqual(data.effects,[{tool:'openLink',state,dispatched:true}])
   if(i===2)assert.ok(!data.candidate&&!data.agent)
   yield {type:'text-delta',text:JSON.stringify(replies[i++])}
 }},{},frame)
 assert.equal(i,3)
 assert.equal(verified.message,draft.message)
}
console.log('PASS planner and independent readers receive matching scoped tool receipts without candidate leakage')
