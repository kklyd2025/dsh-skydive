import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const rows=['当前区域：海棠区','海棠区展览馆 当日开放安排','开放 09:00 闭馆 18:30','其他展馆：松山区分馆 16:30']
const goal='查本地展馆今天几点关门'
const frame={seq:41,task:goal,searchGoal:goal,searchTerm:goal,lookupBinding:'objective',answerOnly:true,reviewedSource:true,publicLookup:true,canOpenLink:true,allowRecall:true,canRefine:true,sourceChoices:[],agent:{stage:'read',turn:1,remaining:39,history:[]},carryRoute:'fixture',evidenceField:'location',environmentSource:'denied',controls:rows.map((name,id)=>({id,name,kind:id===3?'Hyperlink':'Text',box:[10,30*id,300,30*id+20]}))}
for(const ids of [[3],[4],['2'],[1,3]]){
 for(const valid of [true,false]){
  let n=0
  const replies=[{message:'海棠区展览馆今天 18:30 闭馆。'},{verdict:'supported',resolution:'resolved',fieldId:0,value:'海棠区',supportIds:ids},{verdict:'supported',resolution:'resolved',fieldText:rows[0],value:'海棠区',texts:[rows[1],rows[valid?2:3]]}]
  const result=await plan({parallelReview:true,async *stream({messages}){
    const body=JSON.parse(messages[1].content[0].text)
    if(n===1){assert.deepEqual(body.citableIds,[0,1,2]);assert.equal(body.rows[3][0],null)}
    if(n===2){assert.equal(body.records[3].eligible,false);assert.equal(body.records[3].text,rows[3]);assert.ok(!body.supportIds)}
    yield {type:'text-delta',text:JSON.stringify(replies[n++])}
  }},{},frame)
  assert.equal(n,3);assert.equal(!!result.verifiedSnapshot,valid)
  if(valid)assert.match(result.message,/18:30/)
 }
}
console.log('PASS 8 schedule replays for link, missing, noninteger and mixed citations')
