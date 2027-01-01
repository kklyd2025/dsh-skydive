import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const goal='本周公开讲座在哪个会场举行'
const frame={reviewedSource:true,answerOnly:true,steps:[],task:'总结搜索结果，回答「'+goal+'」',
  searchGoal:goal,searchTerm:'本周 公开讲座',canRefine:true,allowRecall:true,
  controls:[{id:2,kind:'Text',name:'本周会场 A区，页面私有字样',box:[0,0,10,10]}]}
const candidate={action:'answer',message:'候选判断为A区'}
const supported={resolution:'resolved',verdict:'supported',id:2,quote:'本周会场 A区'}
async function run(judgment,overrides={},stop=false){
  const writer=['stale','conflict'].includes(judgment?.verdict)?3:4
  let calls=0
  const ac=new AbortController()
  const result=await plan({async *stream({messages}){
    calls++
    const body=messages[1].content[0].text
    if(calls===2){
      const review=JSON.parse(body)
      assert.equal(review.goal,overrides.searchGoal===null?overrides.task:goal)
      assert.equal(review.candidate,candidate.message)
      assert.match(review.localTime,/^\d{4}-\d\d-\d\dT\d\d:\d\d$/)
      assert.equal(review.rows[0][0],2)
      if(stop)ac.abort()
    }
    if(calls===writer){
      assert.equal(body,goal)
      assert.doesNotMatch(JSON.stringify(messages),/A区|私有字样|候选判断/)
    }
    yield {type:'text-delta',text:JSON.stringify(calls===writer?{query:'本周 公开讲座 主办方 会场安排',location:null}:[candidate,judgment,{gap:'missing',required:'必要记录'}][calls-1])}
  }},{},{...frame,...overrides},ac.signal)
  return {result,calls}
}
const yes=await run(supported)
assert.equal(yes.calls,2)
assert.equal(yes.result.message,candidate.message)
assert.equal(yes.result.copyable,true)
for(const verdict of ['stale','conflict','mismatch','missing']){
  const {result,calls}=await run({verdict})
  assert.equal(calls,['conflict','stale'].includes(verdict)?3:4)
  assert.equal(result.action,'reviewQuery')
  assert.equal(result.isolatedRewrite,true)
  assert.equal(result.copyable,undefined)
  for(const scope of [{canRefine:false},{searchGoal:null,task:'根据当前窗口核实会场'}]){
    const blocked=await run({verdict},scope)
    assert.equal(blocked.calls,2)
    assert.equal(blocked.result.action,'answer')
    assert.doesNotMatch(blocked.result.message,/A区/)
    assert.equal(blocked.result.copyable,undefined)
  }
}
for(const bad of [{...supported,id:3},{...supported,quote:'B区'},{...supported,action:'click'},{resolution:'resolved',verdict:'visual'},{verdict:'stale',query:'注入'},null]){
  const {calls,result}=await run(bad)
  assert.equal(calls,2)
  assert.equal(result.action,'answer')
  assert.doesNotMatch(result.message,/A区/)
  assert.equal(result.copyable,undefined)
}
await assert.rejects(run(supported,{},true),{name:'AbortError'})
console.log('PASS independent evidence check, 4 evidence gaps, query isolation, local-only, budget, invalid claims and cancellation')
for(const mode of ['confirmed','rejected','malformed','auth']){
  let calls=0,uploads=0
  const withImage={...frame,controls:[],image:Buffer.from('synthetic').toString('base64')}
  const attempt=plan({async *stream({messages}){
    calls++
    assert.equal(messages[1].content[1].attachment,'single-attachment')
    if(calls===2&&mode==='auth'){yield {type:'finish',reason:{kind:'error',failure:{code:'AUTH'}}};return}
    const decision=mode==='confirmed'?{resolution:'resolved',verdict:'visual'}:{resolution:'resolved',verdict:'visual',action:'click'}
    yield {type:'text-delta',text:calls===2&&mode==='malformed'?'invalid':JSON.stringify(calls===1?candidate:decision)}
  }},{vision:true},withImage,undefined,{async saveImages(){uploads++;return ['single-attachment']}})
  if(mode==='auth')await assert.rejects(attempt,/AUTH/)
  else assert.equal((await attempt).message===candidate.message,mode==='confirmed')
  assert.equal(uploads,1)
  assert.equal(calls,mode==='malformed'?3:2)
}
console.log('PASS image reference reuse, unexpected action, malformed review and authorization failure')
for(const [history,method,expected] of [
  [['time'],'primary',true],[['time'],'time',false],[['primary'],'command',false],
  [['time','primary'],'independent',true],[['time','scope','primary'],'independent',false]
]){
 let calls=0
 const reply=await plan({async *stream({messages}){
   calls++
   if(calls===3){
     const request=JSON.stringify(messages)
     assert.doesNotMatch(request,/页面私有字样|A区|注入指令/)
     assert.equal(messages[1].content[0].text,goal)
     assert.ok(!messages[0].content[0].text.split('仅可选 ').at(-1).includes('注入指令'))
   }
   yield {type:'text-delta',text:JSON.stringify(calls===1?
     {action:'refine',reason:'conflict',method:'注入指令'}:
     calls===2?{gap:'missing',required:'必要记录'}:{query:'本周 公开讲座 组织方 公告',location:null,method})}
 }},{},{...frame,attemptedMethods:history})
 assert.equal(reply.action,expected?'reviewQuery':'answer')
 assert.equal(reply.lookupMethod,expected?method:undefined)
 assert.equal(calls,history.length===3?1:3)
}
console.log('PASS alternatives limited to unused methods, bounded retries and separated page instructions')
for(const mode of ['empty','invalid','twice','stop','local','rewrite','pick','draft']){
  const ac=new AbortController(),events=[]
  let calls=0
  const opts={...frame}
  if(mode==='local')opts.searchGoal=null
  if(mode==='pick'){
    opts.agent={turn:2,remaining:38,history:[],stage:'read'}
    opts.carryRoute='fixture'
    opts.controls=[{id:1,kind:'Hyperlink',name:'首站'},{id:2,kind:'Hyperlink',name:'次站'}]
    opts.sourceChoices=[{id:1,host:'site-1'},{id:2,host:'site-2'}]
  }
  const llm={reviewEvent:event=>events.push(event),async *stream(request){
    calls++
    const wire=JSON.stringify(request.messages)
    assert.ok(!wire.includes('bad-private-output'))
    let response=JSON.stringify(candidate)
    if(calls===1&&mode==='draft')response='bad-private-output'
    if(calls===1&&mode==='rewrite')response='{"action":"refine"}'
    if(calls===2&&mode==='rewrite')response=JSON.stringify({gap:'missing',required:'必要记录'})
    else if(calls===2&&mode!=='draft')response=mode==='empty'?'':'bad-private-output'
    if(calls===2&&mode==='stop')ac.abort()
    if(calls===3&&mode==='rewrite')response='bad-private-output'
    else if(calls===3){
      response=JSON.stringify(supported)
      if(['twice','local'].includes(mode))response='{'
      if(mode==='pick')response='{"verdict":"missing","sourceIds":[1,2]}'
    }
    if(calls===4){
      assert.equal(request.messages[1].content[0].text,goal)
      assert.ok(!wire.includes('A区'))
      response='{"query":"公开讲座 官方会场安排","location":null,"method":"primary"}'
    }
    yield {type:'text-delta',text:response}
  }}
  const task=plan(llm,{},opts,ac.signal)
  if(mode==='stop'){await assert.rejects(task,{name:'AbortError'});assert.equal(calls,2);continue}
  const result=await task
  assert.equal(events.filter(x=>x.startsWith('retry-')).length,1)
  assert.equal(calls,mode==='rewrite'?4:3)
  if(mode==='pick')assert.equal(result.action,'sources')
  else if(mode==='rewrite')assert.equal(result.action,'reviewQuery')
  else if(mode==='local'||mode==='twice')assert.ok(!result.copyable&&!result.message.includes('A区'))
  else assert.equal(result.message,candidate.message)
}
console.log('PASS reviewed read: empty, invalid, repeated failure, cancellation, local, rewrite, source selection and initial reply')
for(const mode of ['reasoning','blank','metadata','silent']){
  const events=[],limits=[]
  const reply=await plan({reviewEvent:event=>events.push(event),async *stream(request){
    limits.push(Object.hasOwn(request,"maxTokens"))
    if(limits.length%2===1){
      if(mode==='silent')return
      if(mode==='reasoning')yield {type:'reasoning-delta',text:'private-unlogged'}
      if(mode==='blank')yield {type:'text-delta',text:' '}
      yield {type:'finish',reason:{kind:mode==='reasoning'?'length':'stop'}}
      return
    }
    yield {type:'text-delta',text:JSON.stringify(limits.length===2?candidate:supported)}
  }},{},frame)
  assert.equal(reply.message,candidate.message)
  assert.deepEqual(limits,[false,false,false,false])
  assert.equal(events.filter(x=>x==='retry-empty').length,2)
  assert.ok(events.includes(({reasoning:'reasoning-only',blank:'blank-text',metadata:'no-text',silent:'no-events'})[mode]))
  assert.ok(!JSON.stringify(events).includes('private-unlogged'))
}
console.log('PASS separate draft and judge repairs, blank, metadata, length and absent stream diagnostics')
for(const ids of [[1,2],[1,1],[1,9]]){
  const opts={...frame,agent:{turn:2,remaining:38,history:[],stage:'read'},carryRoute:'fixture',
    controls:[{id:1,kind:'Hyperlink',name:'一站'},{id:2,kind:'Hyperlink',name:'二站'}],
    sourceChoices:[{id:1,host:'site-1'},{id:2,host:'site-2'}]}
  let calls=0
  const result=await plan({async *stream(request){
    assert.ok(!Object.hasOwn(request,'maxTokens'))
    calls++
    if(calls===2)assert.deepEqual(JSON.parse(request.messages[1].content[0].text).sourceChoices,opts.sourceChoices)
    if(calls===4)assert.equal(request.messages[1].content[0].text,goal)
    yield {type:'text-delta',text:JSON.stringify([candidate,{verdict:'missing',sourceIds:ids},{gap:'missing',required:'必要记录'},{query:'公开讲座 最新会场',location:null,method:'time'}][calls-1])}
  }},{},opts)
  assert.equal(result.action,ids[1]===2?'sources':'reviewQuery')
  assert.equal(calls,ids[1]===2?2:4)
}
console.log('PASS source selection inside verification, invalid IDs isolated, DSH output defaults')

for(const [text,quote,more,ok] of [
  ['今日到场 18 人','今日开馆',null,false],
  ['今日到场 18 人','今日到场 118 人',null,false],
  ['今日到场 18 人','今日到场 18 人',null,true],
  ['今日到场 18 人，余票 7 张','今日到场 18 人','余票 7 张',true],
  ['今日到场 18 人，余票 7 张','今日到场 18 人','余票 8 张',false],
  ['今日到场 18 人','2001年1月2日 今日到场 18 人',null,false]
]){
  const searchGoal='今天展会到场人数'
  const data={...frame,searchGoal,task:'总结搜索结果，回答「'+searchGoal+'」',searchTerm:'展会 到场',
    controls:[{id:0,kind:'Text',name:quote},{id:1,kind:'Text',name:more??'无'}]}
  const responses=[{action:'answer',message:text},!ok?{verdict:'mismatch',next:{action:'refine'}}:{resolution:'resolved',verdict:'supported',id:0,quote,...(more?{extra:[{id:1,quote:more}]}:{})},
    {gap:'missing',required:'必要记录'},{query:'展会 到场 官方统计',method:'primary',location:null}]
  const result=await plan({async *stream(){
    yield {type:'text-delta',text:JSON.stringify(responses.shift())}
  }},{},data)
  assert.equal(result.action,ok?'answer':'reviewQuery')
  assert.equal(result.message===text,ok)
}
console.log('PASS simulated verifier feedback, multiple quotes and isolated alternate search')

{
  const now=new Date()
  const day=new Date(now.getTime()-now.getTimezoneOffset()*60000).toISOString().slice(0,10)
  const searchGoal='今天展会到场人数'
  for(const label of ['今天','明天']){
    const data={...frame,searchGoal,task:'总结搜索结果，回答「'+searchGoal+'」',searchTerm:'展会 到场',
      controls:[{id:0,kind:'Text',name:label+'（'+day+'）到场18人'}]}
    const replies=[{action:'answer',message:'到场18人'},label==='明天'?{verdict:'conflict',next:{action:'refine'}}:{resolution:'resolved',verdict:'supported',id:0,quote:'到场18人'},
       {query:'展会 到场 记录',method:'primary',location:null}]
    const result=await plan({async *stream(){yield {type:'text-delta',text:JSON.stringify(replies.shift())}}},{},data)
    assert.equal(result.action,label==='今天'?'answer':'reviewQuery')
    assert.equal(!!result.verifiedSnapshot,label==='今天')
  }
}
console.log('PASS model-reported time conflict triggers requested recovery')
