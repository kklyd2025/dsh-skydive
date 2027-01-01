import assert from 'node:assert/strict'
import {plan} from '../../index.js'
async function replay(task,script,stop=false){
  const ac=new AbortController(),events=[]
  let calls=0
  const result=await plan({reviewEvent:e=>events.push(e),async *stream({messages}){
    assert.equal(messages[1].content[0].text,task)
    assert.doesNotMatch(JSON.stringify(messages),/隐藏控件/)
    if(events.at(-1)==='topic-recheck'){
      assert.match(messages[0].content[0].text,/terms/)
      assert.doesNotMatch(messages[0].content[0].text,/clarify|route|desktop|reply|app|previous/)
    }
    assert.ok(script.length,'unplanned request')
    calls++
    yield {type:'text-delta',text:JSON.stringify(script.shift())}
    if(stop&&calls===2)ac.abort()
  }},{},{task,queryOnly:true,queryPlanning:1,lookupPreview:true,controls:[{name:'隐藏控件'}],
    agent:{stage:'plan',turn:1,remaining:39,history:[]}},ac.signal)
  assert.equal(script.length,0)
  assert.ok(!events.join(',').includes(task))
  return {result,events,calls}
}
const ask=field=>({route:'clarify',field})
for(const [task,field] of [['今天天气','location'],['展览排期','date'],['列车时刻','origin'],['C++','subject'],['Library hours','location']]){
  for(const extraction of [{terms:[task]},{query:task}]){
    const {result,calls,events}=await replay(task,[ask(field),extraction])
    assert.equal(calls,2)
    assert.equal(result.lookupQuery,task)
    assert.equal(result.evidenceField,field)
    assert.deepEqual(events,['intent-clarify','missing-'+field,'extract-topic','topic-bound'])
  }
}
for(const task of ['12345678','http://example.org','a@b','名字\n内容','字'.repeat(97)]){
  const {result}=await replay(task,[ask('subject'),{terms:[task]}])
  assert.ok(!result.lookupQuery)
}
for(const terms of [[],['新内容'],['活动','额外内容']]){
  const {result}=await replay('活动',[ask('date'),{terms}])
  assert.ok(!result.lookupQuery)
}
for(const task of ['今天天气','附近展览','本月演出','Weekend markets']){
  const initial={query:task,evidenceField:'location'}
  const exact=await replay(task,[initial,{terms:[task]}])
  assert.equal(exact.result.lookupQuery,task)
  assert.equal(exact.result.evidenceField,'location')
  assert.equal(exact.calls,2)
  assert.deepEqual(exact.events,['intent-query','topic-recheck','topic-bound'])
  for(const invalid of [{route:'clarify',field:'date'},{terms:[task],action:'click'},{terms:[]},{terms:['伪造']}]){
    const denied=await replay(task,[initial,invalid])
    assert.ok(!denied.result.lookupQuery&&!denied.result.missingField)
  }
}
const first={query:'查询展览',evidenceField:'date'}
const {result}=await replay('查询展览',[first,{query:'展览'}])
assert.equal(result.evidenceField,'date')
assert.equal((await replay('查询展览',[first,{...ask('date'),userOnly:true}])).result.missingField,'date')
assert.equal((await replay('查询展览',[first,{route:'desktop'}])).result.action,'desktopPlan')
for(const task of ['今天天气','附近展览','图书馆开放时间']){
  const prompt={...ask('location'),userOnly:true}
  const cleared=await replay(task,[prompt,{public:true,terms:[task]}])
  assert.equal(cleared.result.lookupQuery,task)
  assert.equal(cleared.result.evidenceField,'location')
  for(const denied of [{terms:[task]},{query:task},{public:true,terms:[task],action:'click'},{terms:[]}]){
    const kept=await replay(task,[prompt,denied])
    assert.equal(kept.result.missingField,'location')
    assert.ok(!kept.result.lookupQuery)
  }
}
await assert.rejects(replay('展览',[ask('date'),{terms:['展览']}],true),{name:'AbortError'})
console.log('PASS 10 exact-topic variants, unsafe or invented terms, correction routes, required field retention and cancellation')
