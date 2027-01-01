import assert from 'node:assert/strict'
import {plan} from '../../index.js'
const agent={stage:'observe',turn:1,remaining:39,managed:true,history:[],canClarify:true}
const frame={task:'把选中的图形涂成绿色',controls:[{id:0,kind:'Text',name:'没有选中图形'}],agent,observation:{canCheck:true}}
async function run(data,...responses){
  let n=0
  const result=await plan({async *stream({messages}){
    if(n&&!(n===1&&data.reviewedSource&&JSON.parse(messages[1].content[0].text).candidate))assert.doesNotMatch(JSON.stringify(messages),/禁止回传/)
    assert.ok(responses.length)
    n++
    yield {type:'text-delta',text:JSON.stringify(responses.shift())}
  }},{},data)
  assert.equal(responses.length,0)
  return result
}
const blocked={action:'answer',outcome:'blocked',message:'禁止回传'}
assert.deepEqual(await run(frame,blocked,{field:'target'}),{action:'clarify',missingField:'target'})
for(const choice of [{},{field:'target',id:0},{field:'password'}])
  assert.equal((await run(frame,blocked,choice)).action,'answer')
assert.equal((await run({...frame,bindings:{target:'图形'}},blocked,{field:'target'})).action,'answer')
assert.equal((await run({...frame,agent:{...agent,canClarify:false}},blocked)).action,'answer')
const goal='北岸码头何时开放'
const read={task:goal,lookupBinding:'objective',searchGoal:goal,searchTerm:'北岸码头 开放',controls:[{id:0,kind:'Text',name:'两份通告日期不一致'}],answerOnly:true,reviewedSource:true,canRefine:true,agent:{...agent,managed:false,stage:'read'},attemptedMethods:['time','scope']}
const stop={action:'stop'},gap={gap:'conflict',required:'生效公告'}
assert.equal((await run(read,stop,gap,{query:'北岸码头 开放 官方公告',method:'primary',location:null})).action,'reviewQuery')
assert.equal((await run(read,stop,gap,{route:'stop'})).action,'answer')
for(const extra of [{canRefine:false},{attemptedMethods:['time','scope','primary']}])
  assert.equal((await run({...read,...extra},stop)).action,'answer')
assert.equal((await run(read,{...stop,url:'禁止回传'})).action,'answer')
console.log('PASS independent terminal checks, typed choices, exhausted capabilities and writer veto')
const valid={consistent:true,applicable:true,sufficient:true,id:0}
const record={...read,allowRecall:true,controls:[{kind:'Text',id:0,name:'只对内部人员开放'}]}
const citation={resolution:'resolved',verdict:'supported',id:0,quote:record.controls[0].name}
const proposal={action:'answer',message:'禁止回传'}
for(const invalid of [{message:'另一种结论'},{...valid,consistent:false},{...valid,applicable:false},
  {...valid,sufficient:false},{...valid,id:1},{...valid,action:'click'}]){
  const rejected=await run(record,proposal,citation,invalid)
  assert.ok(!rejected.copyable&&!rejected.verifiedSnapshot&&!rejected.lookupQuery)
}
console.log('PASS full-record citation cannot bypass typed applicability, reference and consistency checks')
const flags={consistent:true,applicable:true,sufficient:true}
const clear={action:'answer',message:'只对内部人员开放'}
assert.ok((await run(record,clear,citation,flags)).verifiedSnapshot)
assert.ok((await run(record,clear,citation,{consistent:true},flags)).verifiedSnapshot)
assert.ok(!(await run(record,clear,citation,{},{consistent:true})).verifiedSnapshot)
console.log('PASS implicit unique record binding, one bounded schema repair and refusal')
