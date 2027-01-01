import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const goal='展示设计文档并告诉我印刷尺寸'
const frame={task:goal,searchGoal:goal,searchTerm:'设计文档',lookupBinding:'objective',publicLookup:true,
 canOpenLink:true,canRefine:true,answerOnly:true,allowRecall:true,reviewedSource:true,carryRoute:'test',
 controls:[{id:17,kind:'Text',name:'设计文档 印刷尺寸为 A3'}],sourceChoices:[]}
const run=(history,options,stream)=>plan({parallelReview:true,stream},{},{...frame,...options,agent:{stage:'read',turn:4,remaining:36,history}})
const observed=['openLink:dispatched','openLink:bound']
let n=0
const out=await run(observed,{},async function*({messages}){
 const p=JSON.parse(messages[1].content[0].text)
 assert.equal(p.delivery.state,'observed')
 assert.equal(p.delivery.material,'targetDocument')
 assert.equal(p.effects.at(-1).dispatched,true)
 n++
 const result=messages[0].content[0].text.includes('passShape=')?{consistent:true,applicable:true,sufficient:true}:p.candidate?
   {resolution:'resolved',verdict:'supported',id:17,quote:'印刷尺寸为 A3'}:{action:'answer',message:'A3'}
 yield {type:'text-delta',text:JSON.stringify(result)}
})
assert.ok(out.verifiedSnapshot&&out.message==='A3'&&n===3)
const links={sourceChoices:[{id:13,host:'site-0'}],controls:[{id:13,kind:'Hyperlink',name:'设计规范'}]}
for(const history of [['openLink:dispatched'],['openLink:bound'],['openLink:unconfirmed'],[...observed,'revision:changed'],['sources:unconfirmed']]){
 const reply=await run(history,links,async function*({messages}){
   const p=JSON.parse(messages[1].content[0].text)
   assert.notEqual(p.delivery?.state,'observed')
   if(history.at(-1)==='openLink:unconfirmed'){
     assert.equal(p.delivery.state,'unconfirmed')
     assert.deepEqual(p.toolEffects,{openLink:'foreground',sources:'backgroundOnly'})
   }
   yield {type:'text-delta',text:'{"action":"openLink","id":13}'}
 })
 assert.equal(reply.action,'openLink')
}
let entered=0,finished=0,release
const both=new Promise(resolve=>{release=resolve})
let attempt=0
const retry=await run([],{evidenceField:'subject',controls:[...frame.controls,{id:2,kind:'Text',name:'设计文档'},{id:3,kind:'Hyperlink',name:'其他'}]},async function*({messages}){
 const p=JSON.parse(messages[1].content[0].text)
 const i=++attempt
 if(i<=2){yield {type:'text-delta',text:i===1?'bad':'{"message":"设计文档 A3"}'};return}
 if(++entered===2)release()
 await both
 finished++
 const result=messages[0].content[0].text.includes('passShape=')?{consistent:true,applicable:true,sufficient:true,id:17}:
  {verdict:'supported',resolution:'resolved',fieldId:2,value:'设计文档',supportIds:[17]}
 yield {type:'text-delta',text:JSON.stringify(result)}
})
assert.ok(retry.verifiedSnapshot&&finished===2&&attempt===4)
console.log('PASS observed delivery, no unverified or revised receipt reuse, parallel verification after malformed draft')
