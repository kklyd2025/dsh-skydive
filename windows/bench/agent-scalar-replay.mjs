import assert from 'node:assert/strict'
import {plan} from '../../index.js'
for(const [task,rows,answer,variant] of [
 ['按当前公告，东馆周五几点闭馆？',['东馆本周一至周五闭馆时间为 18:30。','西馆每天 16:00 闭馆。'],'18:30','18：30'],
 ['查甲部件的代号',['甲部件的代号是 AB-07。','乙部件的代号是 CD-91。'],'AB-07','AB－07']
]){
 const frame={task,controls:rows.map((name,id)=>({id,name,kind:'Text'})),
   agent:{stage:'read',turn:1,remaining:39,history:[]},answerOnly:true,allowRecall:true,
   reviewedSource:true,publicLookup:true,searchTerm:task,searchGoal:task,lookupBinding:'objective',canRefine:true}
 for(const [label,message,single,value] of [
   ['overlap',answer,0,rows[0].slice(rows[0].indexOf(answer))],['exact',answer,0,answer],['wide',variant,0,answer],['longer',answer,0,rows[0]],
   ['wrong-row',answer,1,answer],['unbound',answer,0,'X'],['other-answer','无关',0,answer]
 ]){
   const events=[]
   const script=[{action:'answer',message},{resolution:'resolved',verdict:'supported',id:0,quote:label==='overlap'?rows[0].slice(0,-1):answer},{single,value}]
   if(['wide','longer','other-answer','overlap'].includes(label))script.push({id:0,fact:answer,equivalent:true})
   const out=await plan({parallelReview:true,reviewEvent:s=>events.push(s),async *stream(){
     assert.ok(script.length)
     yield {type:'text-delta',text:JSON.stringify(script.shift())}
   }},{},frame)
   const accepted=!!out.verifiedSnapshot
   if(['exact','longer','wide','overlap'].includes(label))assert.ok(accepted)
   if(['wrong-row','unbound','other-answer'].includes(label))assert.ok(!accepted)
   console.log(label,accepted,events.join(','))
 }
}
