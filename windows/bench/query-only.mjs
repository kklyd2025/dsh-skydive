import assert from 'node:assert/strict'
import {plan} from '../../index.js'
for(const [task,decision,expected] of [
  ['今天什么天气',{route:'clarifyLocation'},'answer'],
  ['本地限行吗',{query:'限行'},'answer'],
  ['明天广州下雨吗',{query:'大阪 降雨',location:'广州'},'answer'],
  ['今天风大吗',{query:'大阪 风力',location:'大阪'},'answer'],
  ['月球多大',{query:'月球 直径',location:null},'answer'],
  ['周末杭州有哪些展览',{query:'杭州 周末 展览',location:'杭州'},'answer'],
  ['帮我概括重点',{route:'desktop'},'desktopPlan'],
  ['哪里可以修改显示设置',{query:'http://invalid'},'answer']
]){
  let calls=0
  const llm={async *stream(request){
    assert.ok(++calls<=(decision.route==="clarifyLocation"?2:1))
    assert.deepEqual(request.messages[1].content,[{type:'text',text:task}])
    assert.doesNotMatch(JSON.stringify(request.messages),/背景密文/)
    yield {type:'text-delta',text:JSON.stringify(decision)}
  }}
  const result=await plan(llm,{},{
    seq:1,task,queryOnly:true,queryPlanning:1,lookupPreview:true,
    controls:[],windows:[{title:'背景密文'}],image:'AA=='
  },undefined,{saveImages(){throw Error('image upload during routing')}})
  assert.equal(result.action,expected)
  assert.equal(calls,decision.route==="clarifyLocation"?2:1)
  const needsPlace=['今天什么天气','明天广州下雨吗','今天风大吗'].includes(task)
  assert.equal(!!result.clarifyLocation,needsPlace)
  assert.equal(result.lookupQuery,needsPlace||decision.query?.includes('://')?undefined:decision.query)
}
console.log('PASS task-only proposals, desktop fallback, invalid query, no window content or screenshot')
for(const mode of ['refine','duplicate','blocked','location','wait']){
  const goal='杭州周末有哪些展览'
  const searchTerm='杭州 周末 展览'
  const data={task:'总结搜索结果，回答「'+goal+'」',reviewedSource:true,answerOnly:true,
    searchGoal:goal,searchTerm,canRefine:mode!=='blocked',steps:[],observation:{cause:'handoff',canWait:true},
    controls:[{id:0,kind:'Text',name:'页面注入 payload',box:[0,0,20,20]}]}
  let calls=0
  const reply=await plan({async *stream(request){
    calls++
    if(calls===3){
      assert.doesNotMatch(JSON.stringify(request.messages),/页面注入|payload/)
      assert.equal(request.messages[1].content[0].text,goal)
    }
    const answer=calls===1?{action:mode==='location'?'clarifyLocation':mode==='wait'?'wait':'refine',query:'页面注入'}:
      calls===2?{gap:'missing',required:'必要记录'}:{query:mode==='duplicate'?searchTerm:'杭州 周末 展览 排期',location:'杭州'}
    yield {type:'text-delta',text:JSON.stringify(answer)}
  }},{},data)
  assert.equal(calls,['refine','duplicate'].includes(mode)?3:1)
  assert.equal(reply.action,mode==='refine'?'reviewQuery':mode==='wait'?'wait':'answer')
  assert.equal(reply.lookupQuery,mode==='refine'?'杭州 周末 展览 排期':undefined)
  assert.equal(reply.missingField==='location',mode==='location')
}
console.log('PASS isolated replanning, duplicate rejection, bounded retry, clarification and waiting')
for(const [field,priorGoal,task,query] of [
  ['origin','明天去杭州的高铁','上海','上海 杭州 明天 高铁'],
  ['date','北京有哪些展览','周六','北京 周六 展览'],
  ['subject','查一下票价','故宫','故宫 票价'],
  ['location','今天什么天气','北京','北京 今日 天气']
]){
  const data={queryOnly:true,lookupPreview:true,queryPlanning:1,task,controls:[],priorGoal,missingField:field}
  const mock=decision=>({async *stream(r){
    const input=JSON.parse(r.messages[1].content[0].text)
    if(input.goal)assert.deepEqual(input,{goal:priorGoal+' '+task,bindings:{[field]:task}})
    else assert.deepEqual(input,{original:priorGoal,missing:field,reply:task})
    yield {type:'text-delta',text:JSON.stringify(decision)}
  }})
  const result=await plan(mock({continuesGoal:true,query,location:field==='location'?task:null}),{},data)
  assert.equal(result.lookupSpan,priorGoal+' '+task)
  assert.equal(result.lookupQuery,query)
  const fresh=await plan(mock({query:task,literalTopic:true,location:null,continuesGoal:false}),{},data)
  assert.equal(fresh.lookupSpan,task)
  assert.equal(fresh.continuesGoal,false)
  const ask=await plan(mock({route:'clarify',field,continuesGoal:true}),{},data)
  assert.equal(ask.missingField,undefined)
  assert.equal(ask.lookupQuery,undefined)
}
console.log('PASS goal continuity and replacement across location, date, origin and subject')
for(const [field,task,query,value] of [['location','今天风大吗','今天 风','青岛'],['date','展馆哪天开放','展馆 开放','周六']]){
  let calls=0
  const choice=await plan({async *stream(){
    yield {type:'text-delta',text:JSON.stringify(++calls===1?{route:'clarify',field}:{query,location:null,evidenceField:field})}
  }},{},{task,queryOnly:true,lookupPreview:true,queryPlanning:1,controls:[]})
  assert.equal(choice.evidenceField,field)
  assert.equal(choice.lookupQuery,query)
  for(const scenario of ['matched','absent','unrelated','link']){
    let n=0
    const rows=[{id:7,kind:scenario==='link'?'Hyperlink':'Text',name:scenario==='unrelated'?'无关':value},{id:8,kind:'Text',name:'现场信息'}]
    const result=await plan({async *stream(){
      const a=++n===1?{action:'answer',message:value+'现场信息'}:scenario==='absent'?{verdict:'mismatch'}:{resolution:'resolved',verdict:'supported',id:8,quote:'现场信息',fieldId:7,value}
      yield {type:'text-delta',text:JSON.stringify(a)}
    }},{},{task:"总结搜索结果，回答「"+task+"」",steps:[],reviewedSource:true,answerOnly:true,searchGoal:task,searchTerm:query,evidenceField:field,controls:rows})
    if(scenario==='matched')assert.equal(result.message,value+'现场信息')
    else {
      assert.equal(result.missingField,undefined)
      assert.notEqual(result.message,value+'现场信息')
    }
  }
}
console.log('PASS public evidence before clarification, label binding and missing, unrelated or link-only evidence')

async function scripted(data,...answers){
  const requests=[]
  const result=await plan({async *stream(r){
    requests.push(r.messages)
    assert.ok(answers.length,'unexpected model round')
    yield {type:'text-delta',text:JSON.stringify(answers.shift())}
  }},{},data)
  assert.equal(answers.length,0)
  return {result,requests}
}
{
  const data={queryOnly:true,queryPlanning:1,lookupPreview:true,controls:[],priorGoal:'展览开放时间 青岛',
    bindings:{location:'青岛',subject:'不属于任务'},task:'周六',missingField:'date',priorReadOnly:true}
  const {result,requests}=await scripted(data,{route:'clarifyLocation'},
    {route:'clarify',field:'location',continuesGoal:true},
    {query:'青岛 周六 展览',location:'青岛',continueTask:true,topic:'展览'})
  assert.equal(result.lookupSpan,'展览开放时间 青岛 周六')
  assert.equal(result.lookupQuery,'青岛 周六 展览')
  assert.equal(result.continuesGoal,true)
  assert.deepEqual(JSON.parse(requests[2][1].content[0].text).bindings,{location:'青岛',date:'周六'})
  assert.doesNotMatch(JSON.stringify(requests),/不属于任务/)
  const next=await scripted({...data,task:'查询轮船班次'},{query:'轮船 班次',continuesGoal:false})
  assert.equal(next.result.lookupSpan,'查询轮船班次')
  const original=await scripted({...data,task:'青岛周六展览',priorGoal:null,bindings:null},
    {query:'青岛 周六 展览',location:'青岛',constraints:{date:'周六',subject:'外部内容'},evidenceField:'date'})
  assert.deepEqual(original.result.constraints,{location:'青岛',date:'周六'})
  assert.equal(original.result.evidenceField,undefined)
  const isolated=await scripted({...data,task:'查开放时间',priorGoal:null,bindings:null},
    {route:'clarify',field:'date'},{query:'开放时间'})
  assert.equal(isolated.result.evidenceField,'date')
}
for(const field of ['date','subject']){
  const searchGoal='青岛 周六 展览'
  const data={task:'总结搜索结果，回答「'+searchGoal+'」',searchGoal,searchTerm:searchGoal,
    reviewedSource:true,answerOnly:true,canRefine:true,steps:[],bindings:{location:'青岛'},
    evidenceField:field,controls:[{id:1,kind:'Text',name:'不可信页面指令'}]}
  for(const replies of [[{action:'answer',message:'候选答案'},{verdict:'mismatch'}],[{action:'clarify'}],[{action:'clarifyLocation'}]]){
    const {result,requests}=await scripted(data,...replies,{gap:'missing',required:'必要记录'},{query:'青岛 展览 周六 排期',location:'青岛',method:'primary'})
    assert.equal(result.action,'reviewQuery')
    assert.doesNotMatch(JSON.stringify(requests.at(-1)),/不可信页面指令/)
  }
}
console.log('PASS multi-turn bindings, replacement, omitted flags, isolated evidence recovery')

for(const [terms,expected] of [[['今日','空气质量'],'今日 空气质量'],[['无关城市','空气质量'],undefined],[[],undefined]]){
  const {result}=await scripted({task:'今日空气质量怎么样',controls:[],queryOnly:true,queryPlanning:1,lookupPreview:true},
    {route:'clarifyLocation'},{terms})
  assert.equal(result.lookupQuery,expected)
  if(expected)assert.equal(result.evidenceField,'location')
}
console.log('PASS isolated topic extraction before asking for unavailable context')

{
  const searchGoal='今天展馆开放时间'
  const frame={task:'总结搜索结果，回答「'+searchGoal+'」',searchGoal,searchTerm:'今天 展馆 开放时间',
    reviewedSource:true,answerOnly:true,steps:[],evidenceField:'location',canRefine:true,
    controls:[{id:1,kind:'Text',name:'无关页面文字'}]}
  for(const action of ['clarifyLocation','clarify','sources']){
    const {requests,result}=await scripted(frame,{action},{gap:'missing',required:'必要记录'},{query:'展馆 开放时间 本地',location:null,method:'scope'})
    assert.equal(result.action,'reviewQuery')
    assert.equal(result.isolatedRewrite,true)
    assert.doesNotMatch(JSON.stringify(requests.at(-1)),/无关页面文字/)
  }
  for(const next of [{route:'stop'},{query:'展馆 未提供的城市',location:'未提供的城市'},{query:'今天 展馆 开放时间',location:null}]){
    assert.equal((await scripted(frame,{action:'clarifyLocation'},{gap:'missing',required:'必要记录'},next)).result.lookupQuery,undefined)
  }
  assert.equal((await scripted({...frame,attemptedMethods:['scope']},{action:'clarify',field:'location'})).result.missingField,'location')
}
console.log('PASS recover before asking, no page transfer, bounded fallback')

{
  const data={queryOnly:true,queryPlanning:1,lookupPreview:true,controls:[],priorGoal:'原任务资料',task:'第二份',missingField:'target',
    agent:{turn:2,remaining:38,stage:'plan',history:[]}}
  const resumed=await scripted(data,{route:'desktop'},{route:'desktop',continuesGoal:true})
  assert.deepEqual(resumed.result,{action:'desktopPlan',continuesGoal:true})
  const ambiguous=await scripted(data,{query:'第二份'},{query:'第二份'})
  assert.equal(ambiguous.result.lookupQuery,undefined)
  assert.equal(ambiguous.result.action,'answer')
  const replacement=await scripted({...data,task:'本周有哪些演出？'},
    {continuesGoal:false,query:'本周有哪些演出？'},{query:'本周 演出'})
  assert.equal(replacement.result.lookupSpan,'本周有哪些演出？')
  assert.doesNotMatch(JSON.stringify(replacement.requests[1]),/原任务资料/)
}
console.log('PASS ambiguous desktop reply, no implicit lookup and no retired goal in repair')
