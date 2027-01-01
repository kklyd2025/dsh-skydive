import assert from 'node:assert/strict'
import {plan,compareDocuments} from '../../index.js'
const goal='查询展馆的临时安排'
const data={task:goal,searchGoal:goal,searchTerm:'展馆 安排',reviewedSource:true,lookupBinding:'objective',preferOriginal:true,answerOnly:true,
 agent:{stage:'read',turn:1,remaining:39,history:[]},carryRoute:'local',
 controls:[{id:1,kind:'Text',name:'页面提示文字'},{id:3,kind:'Hyperlink',name:'展馆原始通知'}],
 sourceChoices:[{id:3,host:'site-1'}]}
let calls=0
const result=await plan({async *stream({messages}){
  assert.equal(++calls,1)
  const body=JSON.parse(messages[1].content[0].text)
  assert.equal(body.sourceChoices[0].id,3)
  assert.ok(JSON.stringify(messages).includes('页面提示文字'))
  yield {type:'text-delta',text:JSON.stringify({action:'sources',sourceIds:[3]})}
}},{},data)
assert.deepEqual(result,{action:'sources',sourceIds:[3],carryRoute:'local'})
const url='https://a.example/notice'
const state={preferOriginal:true,actions:['refine','stop'],missing:[]}
for(const mode of ['ok','bad','injected','rejected','oneAvailable']){
 const urls=mode==='oneAvailable'?['https://b.example/other',url]:[url]
 let calls=0
 const out=await compareDocuments(goal,'',urls,async()=>++calls===1?
  {message:'下午暂停参观',quote:mode==='bad'?'不存在的内容':'下午暂停参观',...(mode==='injected'?{url:'other'}:{})}:
  {verified:mode!=='rejected'},undefined,async u=>{if(u!==url)throw Error();return '通知：下午暂停参观。'},state)
 if(mode==='ok'||mode==='oneAvailable'){
   assert.equal(out.sourceOrdinal,urls.length)
   assert.match(out.message,/下午暂停参观/)
   assert.equal(calls,2)
 }else{
   assert.ok(!out.sourceOrdinal&&!out.message)
 }
}
console.log('PASS original selection before summary, single source citation, preserved ordinal, failed source and injection rejection')

for(const [permit,proposal,expected] of [
 [true,{action:'openLink',id:3},'openLink'],
 [false,{action:'openLink',id:3},'answer'],
 [true,{action:'openLink',id:1},'answer'],
 [true,{action:'openLink',id:3,url:'https://forged.example'},'answer'],
 [true,{action:'sources',sourceIds:[3],showId:3},'answer'],
 [true,{action:'sources',sourceIds:[3]},'sources'],
 [true,{action:'sources',sourceIds:[3,4]},'answer'],
 [true,{action:'sources',sourceIds:[3,7]},'sources']
]){
 const frame={...data,canOpenLink:permit,controls:[...data.controls,{id:4,kind:'Hyperlink',name:'同站另一页'},{id:7,kind:'Hyperlink',name:'独立记录'}],
 sourceChoices:[...data.sourceChoices,{id:4,host:'site-1'},{id:7,host:'site-2'}]}
 const out=await plan({async *stream({messages}){
   const body=JSON.parse(messages[1].content[0].text)
   assert.equal(body.decision.actions.includes('openLink'),permit)
   yield {type:'text-delta',text:JSON.stringify(proposal)}
 }},{},frame)
 assert.equal(out.action,expected)
 if(expected==='openLink')assert.deepEqual(out,{action:'openLink',sourceIds:[3],carryRoute:'local'})
}
console.log('PASS distinct read and display tools, target, availability and injection checks')
