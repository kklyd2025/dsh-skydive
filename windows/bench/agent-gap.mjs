import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const task='查青岚馆本周安排'
const frame={task,searchGoal:task,searchTerm:'青岚馆 安排',lookupBinding:'objective',publicLookup:true,
 canOpenLink:true,canRefine:true,agent:{history:['search:bound','reviewQuery:unconfirmed'],stage:'read',turn:3,remaining:37},
 answerOnly:true,allowRecall:true,reviewedSource:true,evidenceField:'date',carryRoute:'route',
 controls:[{id:5,kind:'Text',name:'上周的临时安排'},{id:6,kind:'Hyperlink',name:'本周的公告'},{id:7,kind:'Hyperlink',name:'公告存档'}],
 sourceChoices:[{id:6,host:'site-1'},{id:7,host:'site-2'}]}
for(const [phrase,offset,ok] of [['yesterday',-1,true],['yesterday',-4100,false],['other',0,false],['yesterday',0.2,false]]){
 const result=await run({task:'show yesterday attendance',controls:[],queryOnly:true,queryPlanning:1,lookupPreview:true,canResolveDate:true,
   hasWindow:true,canLaunch:true,agent:{stage:'plan',turn:1,remaining:39,history:[]}},
   {query:'yesterday attendance',location:null,relativeDate:{phrase,offset}})
 assert.equal(result.dayOffset,ok?offset:undefined)
}
const part={action:'partial',field:'date',message:'旧结果不能支撑答复'}
const open={action:'openLink',id:6}
async function run(data,...script){
 const phases=[]
 const result=await plan({reviewEvent:s=>phases.push(s),async *stream({messages}){
   assert.ok(script.length)
   if(phases.at(-1)==='gap-plan'){
     const body=JSON.parse(messages[1].content[0].text)
     assert.equal(body.goal,data.searchGoal)
     assert.ok(body.tools.includes('sources'))
     assert.ok(!JSON.stringify(body).includes(part.message))
     if(data.agent.history.length)assert.equal(body.effects.at(-1).state,'unconfirmed')
   }
   yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},data)
 assert.equal(script.length,0)
 return result
}
for(const proposal of [part,{action:'clarify',field:'date'},{action:'stop'}]){
 assert.deepEqual(await run(frame,proposal,open),{action:'openLink',sourceIds:[6],carryRoute:'route'})
 assert.equal((await run({...frame,canRefine:false},proposal,{action:'sources',sourceIds:[7]})).action,'sources')
}
for(const invalid of [{...open,id:5},{...open,url:'https://unknown.example'},{action:'sources',sourceIds:[7,7]},
 {action:'exhausted',reason:'userOnly',excluded:[]},{action:'click',id:6},{action:'wait'}]){
 const reply=await run(frame,part,invalid)
 assert.equal(reply.action,'answer')
 assert.ok(!reply.missingField&&!reply.verifiedPartial&&!reply.copyable&&!reply.sourceIds)
}
assert.equal((await run({...frame,observation:{canWait:true}},part,{action:'wait'})).action,'wait')
const shown={...frame,controls:[...frame.controls,{id:8,kind:'Text',name:'本周六开放至19点',box:[1,2,300,90]}]}
const candidate='本周六开放至19点'
const proof={verdict:'supported',resolution:'resolved',fieldId:8,value:'本周六',id:8,quote:candidate}
assert.ok((await run(shown,part,{action:'answer',message:candidate},proof)).verifiedSnapshot)
const filtered={...shown,sourceChoices:[]}
assert.ok((await run(filtered,{message:candidate},proof)).verifiedSnapshot)
assert.equal((await run({...filtered,repeatedEvidence:true},{gap:'missing',required:'缺少公告'})).lookupQuery,undefined)
assert.equal((await run({...filtered,repeatedEvidence:true},{message:candidate},{...proof,fieldId:6})).verifiedSnapshot,undefined)
const indexed={resolution:'resolved',verdict:'supported',fieldId:8,value:'本周六',supportIds:[8]}
assert.ok((await run(filtered,{message:candidate},indexed)).verifiedSnapshot)
for(const invalid of [{supportIds:[]},{supportIds:[8,8]},{supportIds:[9]},{supportIds:[6]},{supportIds:['8']},{fieldId:5},{value:'星期二'},{url:'https://example.org/'}])
 assert.equal((await run(filtered,{message:candidate},{...indexed,...invalid},
   ...(invalid.supportIds?.length===1?[{}]:[]))).verifiedSnapshot,undefined)
const literal={verdict:'supported',resolution:'resolved',texts:[candidate],fieldText:candidate,value:'本周六'}
const badReference={...indexed,supportIds:[6]}
for(const proof of [literal,{...literal,texts:['本周的公告']},{...literal,texts:['伪造']},{...literal,action:'click'},{...literal,fieldText:'上周的临时安排'}]){
 const out=await run(filtered,{message:candidate},badReference,proof)
 assert.equal(!!out.verifiedSnapshot,proof===literal)
}
const duplicates={...filtered,controls:[...filtered.controls,{id:90,kind:'Text',name:candidate}]}
assert.ok(!(await run(duplicates,{message:candidate},badReference,literal)).verifiedSnapshot)
const exhausted={action:'exhausted',reason:'userOnly',excluded:[6,7]}
const genuine=await run({...frame,task:'请选择我想去的日期',searchGoal:'请选择我想去的日期',agent:{...frame.agent,history:[]},controls:frame.controls},
 {action:'clarify',field:'date'},exhausted,{gap:'missing',required:'出行日期',userOnly:true})
assert.equal(genuine.missingField,'date')
console.log('PASS gap replan, non-dispatch after page change, scoped targets, unauthorized commands, actual user choice')
