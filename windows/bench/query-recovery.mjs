import {plan,checkPlanner} from '../../index.js'
import assert from 'node:assert/strict'
for(const [task,span,query] of [['今天什么天气','天气','今日天气'],['今年有哪些新能源车展','新能源车展','新能源车展 今年'],['What time is it in Tokyo?','Tokyo','Tokyo time']]){
 for(const mode of ['echo','retry','cancel','refuse']){
  let calls=0
  const ac=new AbortController()
  const run=plan({async *stream(r){
   calls++
   {
    assert.equal(r.messages[1].content[0].text,task)
    assert.ok(!JSON.stringify(r.messages).includes('private-page'))
   }
   const answer={query:mode==='refuse'?null:calls===2&&mode==='retry'?query:task}
   yield {type:'text-delta',text:JSON.stringify(answer)}
   if(mode==='cancel'&&calls===1)ac.abort()
  }},{},{task,controls:[{name:'private-page'}],steps:[],lookupPreview:true,queryPlanning:1},ac.signal)
  if(mode==='cancel')await assert.rejects(run,{name:'AbortError'})
  else assert.equal((await run).lookupQuery,mode==='retry'?query:undefined)
  assert.equal(calls,['refuse','cancel'].includes(mode)?1:2)
 }
}
for(const body of ['','private-page']){
 const logs=[]
 await checkPlanner({get:()=>({currentSelection:()=>({provider:'test',model:'test'})}),llm:{async *stream(){yield {type:'text-delta',text:body}}}},new AbortController().signal,line=>logs.push(line))
 assert.ok(logs.includes('STAGE_END query')&&logs.includes('ERROR '+(body?'invalid-json':'empty')))
 assert.ok(!logs.join('').includes('private-page'))
}
console.log('PASS 12 query recovery cases, cancellation, no rewrite on refusal, 2 redacted diagnostics')
