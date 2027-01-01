import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const task='列出通过验收的设备名称'
const rows=[[21,'甲机 合格'],[9,'乙机 待核对'],[31,'丙机 合格']]
const data={task,searchGoal:task,searchTerm:'设备 验收',lookupBinding:'objective',canRefine:true,
  agent:{stage:'read',turn:1,remaining:39,history:[]},reviewedSource:true,answerOnly:true,allowRecall:true,
  controls:rows.map(([id,name])=>({id,name,kind:'Text'}))}
const full=[[21,'甲机'],[9,null],[31,'丙机']]
const missing=[[21,'甲机'],[9,null],[31,null]]
const extra=[[21,'甲机'],[9,'乙机'],[31,'丙机']]
async function replay(frame,script){
 const events=[]
 const result=await plan({reviewEvent:c=>events.push(c),async *stream({messages}){
   const raw=messages[1].content[0].text
   if(events.at(-1)?.startsWith('rows-')){
     assert.ok(!raw.includes('candidate')&&!raw.includes('items'))
     assert.equal(JSON.parse(raw).rows.length,3)
   }
   assert.ok(script.length,'extra call')
   yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},frame)
 assert.equal(script.length,0)
 return {result,events}
}
for(const items of [full,missing,extra,full.slice(0,1),[full[0],full[0],full[2]],[[21,'伪造'],...full.slice(1)]]){
 const script=[{action:'extract',items},{items:[...full].reverse()}]
 if(items!==full)script.push({items:full})
 const {result}=await replay(data,script)
 assert.equal(result.message,'甲机、丙机')
 assert.equal(result.verifiedSnapshot,true)
}
const recovered=await replay(data,[{action:'answer',message:'甲机，还排除了乙机'},{verdict:'extract',items:full},{items:full}])
assert.equal(recovered.result.message,'甲机、丙机')
for(const script of [
 [{action:'extract',items:full},{items:extra},{items:missing}],
 [{action:'extract',items:full},{items:full,action:'click'}],
 [{action:'extract',items:full},{items:[[21,'未提供'],...full.slice(1)]}],
 [{action:'extract',items:full,query:'不安全'}]]){
 const {result}=await replay(data,script)
 assert.ok(!result.verifiedSnapshot&&!result.copyable&&!result.lookupQuery)
}
const {result,events}=await replay(data,[{action:'partial',field:'date',message:'未核实'},
 {gap:'conflict',required:'冲突'},{query:'设备 验收 原始公告',method:'primary'}])
assert.equal(result.action,'reviewQuery')
assert.ok(events.includes('unbound-partial')&&!result.missingField)
console.log('PASS full partition, independent ordering, omissions, wrong inclusions, disagreement, unbound partial and invalid evidence')
const wrongDraft={action:'answer',message:'甲机，乙机不符合'}
const narrow={verdict:'supported',resolution:'resolved',id:21,quote:'甲机 合格'}
const audited=await replay(data,[wrongDraft,narrow,{items:full},{items:full}])
assert.equal(audited.result.message,'甲机、丙机')
assert.ok(audited.events.includes('rows-audit'))
console.log('PASS scope audit on unstructured candidate with a genuine but incomplete citation')
// Full citation coverage must not let a free-form draft bypass selection.
// The first review can cite both matches and exclusions, in any order.
const exhaustive={...narrow,extra:[{id:31,quote:'丙机 合格'},{id:9,quote:'乙机 待核对'}]}
for(const proposal of [wrongDraft,{action:'answer',message:'甲机、丙机。乙机除外。'}]){
 const checked=await replay(data,[proposal,exhaustive,{items:full},{items:[...full].reverse()}])
 assert.equal(checked.result.message,'甲机、丙机')
 assert.ok(checked.events.includes('rows-audit')&&checked.events.includes('rows-verified'))
}
const invalidAudit=await replay(data,[wrongDraft,exhaustive,{aggregate:true,items:extra}])
assert.ok(!invalidAudit.result.verifiedSnapshot&&!invalidAudit.result.copyable)
const revised=await replay(data,[wrongDraft,{verdict:'revise'},{message:'甲机、乙机、丙机'},exhaustive,{items:full},{items:full}])
assert.equal(revised.result.message,'甲机、丙机')
console.log('PASS all rows cited, explanations, rejected mixed schema and revised candidate')
for(const [goal,records] of [
 ['请列出开放报名的课程名',[[55,'陶艺 开放报名','陶艺'],[11,'写作 已满',null],[82,'摄影 开放报名','摄影']]],
 ['List the codes of active projects only',[[18,'AL active','AL'],[15,'BV inactive',null],[42,'CK active','CK']]]
]){
 for(const idx of [[0,1,2],[0,2,1],[1,0,2],[1,2,0],[2,0,1],[2,1,0]]){
  const ordered=idx.map(i=>records[i])
  const controls=ordered.map(([id,name])=>({id,name,kind:'Text'}))
  const items=ordered.map(([id,,value])=>[id,value])
  const [main,...rest]=ordered.map(([id,quote])=>({id,quote}))
  const review={verdict:'supported',resolution:'resolved',...main,extra:rest}
  const candidate={action:'answer',message:ordered.map(x=>x[1]).join(', ')}
  const checked=await replay({...data,task:goal,searchGoal:goal,searchTerm:goal,controls},
    [candidate,review,{items},{items:[...items].reverse()}])
  assert.equal(checked.result.message,ordered.map(x=>x[2]).filter(Boolean).join('、'))
  assert.ok(checked.result.verifiedSnapshot)
 }
}
console.log('PASS 12 permutations, two languages, nonsequential IDs, complete citations')
const scalarFrame={...data,task:'甲机的状态是什么',searchGoal:'甲机的状态是什么'}
for(const [audit,ok] of [[{single:21,value:'合格'},true],[{single:31,value:'合格'},false],[{single:21,value:'伪造'},false],[{single:21,value:'合格',query:'x'},false],[{single:21,value:''},false]]){
 const {result}=await replay(scalarFrame,[{action:'answer',message:'合格'},narrow,audit])
 assert.equal(!!result.verifiedSnapshot,ok)
}
const agree=await replay(data,[{action:'answer',message:'甲机、丙机'},exhaustive,{items:full}])
assert.ok(agree.result.verifiedSnapshot&&agree.events.includes('rows-agree'))
const weak=await replay(data,[{action:'answer',message:'甲机、丙机'},narrow,{items:full},{items:full}])
assert.ok(weak.events.includes('rows-verified')&&!weak.events.includes('rows-agree'))
console.log('PASS exact partition reuse, scalar row identity, incomplete proof, extra fields')
