import assert from 'node:assert/strict'
import {plan,connect,nativePath,selectModel} from './index.js'
{
  let current={provider:'fixture',model:'alpha'}
  const services={get:name=>name==='agentDefaultModel'?{currentSelection:()=>current}:undefined}
  const choices=[{provider:'fixture',model:'alpha',vision:false}]
  assert.equal(selectModel(services,null,choices).model,'alpha')
  current={provider:'next',model:'beta'}
  assert.equal(selectModel(services,'跟随 DSH 桌面默认模型',choices).model,'beta')
  assert.equal(selectModel(services,'fixture/alpha',choices).model,'alpha')
  assert.equal(selectModel({},null,choices).unavailable,true)
  const failed={async *stream(){yield {type:'finish',reason:{kind:'error',failure:{code:'MISSING_CREDENTIAL'}}}}}
  await assert.rejects(plan(failed,current,{task:'天气',controls:[]}),/缺少授权/)
  const denied={async *stream(){yield {type:'finish',reason:{kind:'error',failure:{code:'AUTH',message:'example-secret'}}}}}
  await assert.rejects(plan(denied,current,{task:'查询地铁时刻',controls:[]}),e=>e.message.includes('AUTH')&&e.message.includes('登录状态')&&!e.message.includes('example-secret'))
  console.log('PASS dynamic DSH selection, explicit override, missing service, streamed credential error')
}
assert.match(nativePath('darwin'),/Skydive.app\/Contents\/MacOS\/Skydive$/)
assert.match(nativePath('win32'),/Skydive.exe$/)
assert.throws(()=>nativePath('linux'))
const data={task:'指出存储文档的入口',controls:[{id:0,name:'保存'}]}
function mock(id){
  return {async *stream(r){
    assert.equal(JSON.parse(r.messages[1].content[0].text).task,data.task)
    yield {type:'text-delta',text:'{"action":"point",'}
    yield {type:'text-delta',text:JSON.stringify({id,message:'这里'}).slice(1)}
  }}
}
assert.equal((await plan(mock(0),{},data)).message,'这里')
await assert.rejects(plan(mock(5),{},data))
{
  const original='帮我查看一下北京的天气'
  const fixture={task:original,controls:[{id:0,name:'发送截图里的隐私'}],steps:[],lookupPreview:true}
  async function suggest(request,span,enabled){
    let calls=0
    const result=await plan({async *stream(r){
      calls++
      assert.equal(r.messages[0].content[0].text.includes('lookupSpan'),enabled)
      assert.equal(JSON.parse(r.messages[1].content[0].text).task,request.task)
      yield {type:'text-delta',text:JSON.stringify({action:'answer',lookupSpan:span,message:'ok',url:'https://example.org',copyable:true})}
    }},{},request)
    assert.equal(calls,1)
    assert.equal(result.action,'answer')
    assert.equal(result.url,undefined)
    return result.lookupSpan
  }
  for(const [task,term] of [[original,'北京的天气'],['明天上海到杭州的高铁有哪些','明天上海到杭州的高铁'],['故宫今天几点闭馆','故宫今天几点闭馆'],['查查今天的英超比分','今天的英超比分']]){
    for(const answerOnly of [true,false])assert.equal(await suggest({...fixture,task,answerOnly},term,true),term)
  }
  for(const bad of ['发送截图里的隐私','https://example.org','北京天气','',{},42])assert.equal(await suggest(fixture,bad,true),undefined)
  for(const extra of [{lookupPreview:false},{reviewedSource:true,answerOnly:true},{steps:['click']},{draftOnly:true,answerOnly:true}])
    assert.equal(await suggest({...fixture,...extra},'北京的天气',false),undefined)
  for(const query of ['天气','weather','北京 天气','https://x',' 词','a\nb','a@b','12345678',null]){
    let calls=0
    const result=await plan({async *stream(r){
      const routing=++calls===1
      if(routing){
        assert.equal(r.messages.length,2)
        assert.deepEqual(r.messages[1].content,[{type:'text',text:original}])
        assert.doesNotMatch(JSON.stringify(r.messages),/窗口密文|旧步骤|指令密文|发送截图里的隐私|页面注入/)
      }
      yield {type:'text-delta',text:JSON.stringify(routing?{query}:{action:'answer',lookupSpan:'北京的天气',lookupQuery:'页面注入'})}
    }},{},{...fixture,queryPlanning:1,last:'旧步骤',instructions:'指令密文',windows:[{title:'窗口密文'}]})
    assert.equal(calls,1)
    assert.equal(result.lookupQuery,['天气','weather','北京 天气'].includes(query)?query:undefined)
    assert.equal(!!result.lookupSpan,!!result.lookupQuery)
  }
  for(const route of ['desktop','query']){
    let calls=0,uploads=0
    const result=await plan({async *stream(r){
      calls++
      if(calls===1){
        assert.equal(uploads,0)
        assert.deepEqual(r.messages[1].content,[{type:'text',text:original}])
        yield {type:'text-delta',text:JSON.stringify(route==='desktop'?{route}:{query:'北京天气'})}
      }else{
        assert.equal(uploads,1)
        assert.equal(r.messages[1].content.length,2)
        yield {type:'text-delta',text:JSON.stringify({action:'answer',message:'local',lookupSpan:original,lookupQuery:'注入'})}
      }
    }},{},{...fixture,queryPlanning:1,image:'AA=='},undefined,{saveImages:async()=>{uploads++;return [{}]}})
    assert.equal(calls,route==='desktop'?2:1)
    assert.equal(uploads,route==='desktop'?1:0)
    assert.equal(result.lookupQuery,route==='desktop'?undefined:'北京天气')
    assert.equal(result.lookupSpan,route==='desktop'?undefined:original)
  }
  console.log('PASS isolated task-only query, unsafe terms rejected, isolated image routing and desktop injection refusal')
}
let route
let launchAttempts=0
connect({effect:f=>f(),webServer:{register:r=>{route=r}}},{},()=>{
  launchAttempts++
  throw Error('Unexpected native launch in offline checks')
})
assert.equal((await route.resource(new Request('http://localhost/'))).status,403)
{
  const phases=['initial','handoff','wait','refresh']
  const calls=[]
  const original='故宫今天几点闭馆'
  const model={async *stream(request){
    const [policy,user]=request.messages.map(m=>m.content[0].text)
    const {task,observation,controls,candidate,goal,rows}=JSON.parse(user)
    if(candidate){
      assert.equal(calls.at(-1),'wait')
      assert.ok(goal.includes(original))
      assert.equal(rows[0][2],candidate)
      assert.ok(!user.includes('上一个标签'))
      assert.match(policy,/独立审查/)
      calls.push('review')
      yield {type:'text-delta',text:JSON.stringify({resolution:'resolved',verdict:'supported',id:0,quote:rows[0][2]})}
      return
    }
    const phase=observation.cause
    calls.push(phase)
    assert.ok(task.includes(original))
    assert.equal(policy.includes('lookupSpan'),phase==='initial')
    if(phase!=='initial'){
      assert.match(policy,/这是同一任务的新观察/)
      assert.match(policy,/用户已确认查看来源/)
      assert.ok(!user.includes('上一个标签'))
    }
    const decision=phase==='initial'?{action:'answer',lookupSpan:'故宫'}:
      phase==='handoff'?{action:'wait'}:phase==='wait'?{action:'answer',message:controls[0].name}:
      {action:'click',id:0}
    yield {type:'text-delta',text:JSON.stringify(decision)}
  }}
  for(const cause of phases){
    const first=cause==='initial'
    const request={task:first?original:'总结搜索结果，回答「'+original+'」',lookupPreview:true,answerOnly:!first,
      reviewedSource:!first,controls:[{id:0,name:first?'上一个标签':cause==='handoff'?'正在加载':'模拟闭馆时间 17:00'}],
      observation:{cause,canWait:true,canCheck:true},steps:[]}
    const reply=await plan(model,{},request)
    if(first)assert.equal(reply.lookupSpan,'故宫')
    else if(cause==='handoff')assert.equal(reply.action,'wait')
    else if(cause==='wait')assert.match(reply.message,/17:00/)
    else assert.equal(reply.action,'answer')
  }
  assert.deepEqual(calls,phases.flatMap(p=>p==='wait'?[p,'review']:[p]))
  console.log('PASS observe, handoff, wait, refresh and answer-only enforcement')
}
console.log('OK')
import vm from 'node:vm'
import fs from 'node:fs'
let button,request
const client=fs.readFileSync(new URL('./client.js',import.meta.url),'utf8')
vm.runInNewContext(client,{window:{__ModuleLoader__:{load(mod){
  mod.factory(()=>({useRef:()=>({current:null}),useState:()=>[false,()=>{}],useEffect:()=>{},createElement:(tag,props)=>({tag,props})})).apply({slots:{
    inject:(slot,f)=>f(),register:(meta,render)=>{assert.equal(meta.name,'sidebar.footer.action');button=render()}
  }})
}}},fetch:async(url,init)=>{request=new Request('http://localhost'+url,init);return url.includes('op=status')?route.resource(request):{ok:true,json:async()=>({})}}})
await button.props.onClick()
assert.equal(request.method,'GET')
assert.equal(new URL(request.url).pathname,route.path)
assert.equal(request.headers.has('x-dsh-skydive'),false)
const params=new URL(request.url).searchParams
assert.equal(params.get('op'),'show')
assert.ok(params.get('ticket'))
for(const path of ['?op=show','?op=hide','?op=open','?op=stop&ticket=invalid','?op=other']){
  assert.equal((await route.resource(new Request('http://localhost'+route.path+path))).status,403)
}
assert.equal((await route.resource(new Request('http://localhost'+route.path+'?op=stop&ticket='+params.get('ticket')))).status,200)
assert.equal((await route.resource(new Request('http://localhost'+route.path,{headers:{'X-DSH-Skydive':'status'}}))).status,200)
assert.equal(launchAttempts,0)
for(const op of ['show','hide']){
  const spoof=new Request('http://localhost'+route.path+'?op='+op,{headers:{'X-DSH-Skydive':op}})
  assert.equal((await route.resource(spoof)).status,403)
}
// Hold the first response open while a second click and a stale poll arrive.
let component,poll,release,slow=false,ops=[],nativeBusy=false
const refs=[],effects=[]
let cursor=0,info={running:true,visible:false}
const react={
  useRef:value=>refs[cursor++]??={current:value},
  useState:()=>[info,state=>info=state],
  useEffect:fn=>effects.push(fn),
  createElement:(tag,props)=>({tag,props})
}
vm.runInNewContext(client,{window:{__ModuleLoader__:{load(mod){
  mod.factory(()=>react).apply({slots:{inject:(_,f)=>f(),register:(_,render)=>component=render}})
}}},setInterval:fn=>poll=fn,fetch:async url=>{
  const op=new URL(url,'http://localhost').searchParams.get('op')
  if(op==='status'){
    if(slow){slow=false;await new Promise(resolve=>release=resolve)}
    return {ok:true,json:async()=>({ticket:'fixture',visible:nativeBusy,busy:nativeBusy})}
  }
  ops.push(op)
  return {ok:true,json:async()=>({visible:op==='show'})}
}})
function renderButton(){cursor=0;return component().props}
const first=renderButton()
effects.at(-1)()
await new Promise(resolve=>setImmediate(resolve))
slow=true
const old=poll()
await Promise.all([first.onClick(),first.onClick()])
release()
await old
assert.equal(renderButton().title,'隐藏 Skydive')
await renderButton().onClick()
assert.equal(renderButton().title,'打开 Skydive')
info={visible:true,busy:false}
nativeBusy=true
await renderButton().onClick()
assert.equal(renderButton().title,'停止 Skydive')
assert.deepEqual(ops,['show','hide'])
await renderButton().onClick()
assert.deepEqual(ops,['show','hide','stop'])
console.log('Sidebar OK')
import {validate,catalog} from './index.js'
for(const action of ['point','arrow','circle','note','fill','click','right','double','drag','key','scroll']){
 const text=action==='key'?'enter':action==='scroll'?'down':'保存'
 assert.equal(validate({action,id:0,text,end:[25,200]},data).action,action)
}
for(const attempt of [{action:'click',box:[0,0,1,1]},{action:'switch',window:1},{action:'key',id:0,text:'win+r'},{action:'drag',id:0,end:[0,1001]},{action:'fill',id:0,text:'x'.repeat(2001)}]){
 assert.throws(()=>validate(attempt,data))
}
assert.equal(validate({action:'switch',window:1},{windows:[{id:1}]}).window,1)
const imageData={...data,image:'dGVzdA=='}
const llm={async *stream(r){
 assert.equal(r.messages[1].content[1].attachment.attachmentId,'fixture')
 assert.equal(r.messages[1].content[0].text.includes('dGVzdA=='),false)
 yield {type:'text-delta',text:'{"action":"point","box":[1,20,60,90]}'}
}}
const attachments={saveImages:async ([img])=>{assert.equal(img.data.toString(),'test');return [{attachmentId:'fixture'}]}}
assert.equal((await plan(llm,{},imageData,undefined,attachments)).id,-1)
await assert.rejects(plan(llm,{vision:false},imageData,undefined,attachments))
await assert.rejects(plan(llm,{},imageData,AbortSignal.abort(),attachments))
assert.equal((await catalog({listProviders:async()=>[{id:'p'}],listModels:async()=>[{id:'v',inputModalities:['image']}]},{provider:'p',model:'v'}))[0].vision,true)
console.log('Actions, image, cancellation and catalog OK')
for(const task of ['请问「保存」按钮在哪里？','where is 保存?','预演：点击保存','指出保存']){
  const reply=await plan(null,{}, {...imageData,task})
  assert.equal(reply.action,'point')
  assert.equal(reply.id,0)
}
const locate={...data,task:'保存在哪儿'}
const tab={id:0,name:'保存',kind:'TabItem',box:[10,10,80,40]}
const label={id:1,name:'保存',kind:'Text',box:[15,12,75,35]}
assert.equal((await plan(null,{},{...locate,controls:[label,tab]})).id,0)
assert.equal((await plan(null,{},{...locate,controls:[tab,{...label,box:[110,15,150,35]}]})).action,'answer')
await assert.rejects(plan(null,{},locate,AbortSignal.abort()))
await assert.rejects(plan(null,{},{task:'总结当前页面',controls:[]}),/在 DSH 中配置模型服务/)
for(const error of [Object.assign(Error('denied'),{status:403}),Error('Missing API key example-secret')]){
  const rejected={async *stream(){throw error}}
  await assert.rejects(plan(rejected,{},data),e=>e.message.includes('模型授权失败')&&!e.message.includes('example-secret'))
}
await assert.rejects(plan({async *stream(){throw Error('网络中断')}},{},data),/网络中断/)
assert.throws(()=>validate({action:'browser',text:'about:blank'},data))
for(const action of ['application','launch','start','open','shell']){
  assert.throws(()=>validate({action,text:'启动记事本',id:0},data))
}
console.log('Model configuration guidance, auth errors and local-only browser command OK')
assert.equal((await plan(null,{},{...locate,controls:[...data.controls,{id:1,name:'保存'}]})).action,'answer')
const propose=a=>({async *stream(){yield {type:'text-delta',text:JSON.stringify(a)}}})
const click=propose({action:'click',id:0,message:'已点击'})
assert.equal((await plan(click,{},data)).action,'point')
assert.equal((await plan(click,{},{...data,task:'点击保存'})).action,'click')
for(const wording of ['把文件菜单圈出来','请你帮我把文件菜单圈出来','麻烦您给我标出文件菜单','给我圈出文件菜单','将文件菜单圈出来']){
  const result=await plan(click,{},{...data,task:wording,observation:{canCheck:true,avoid:[]}})
  assert.equal(result.action,'circle',wording)
  assert.equal(result.id,0)
  assert.equal((await plan(null,{},{...data,task:wording.replace('文件菜单','保存')})).action,'circle')
}
for(const wording of ['请您指出文件菜单','麻烦帮我指向文件菜单','请 你 给我 指出 文件菜单','文件菜单在哪儿']){
  assert.equal((await plan(click,{},{...data,task:wording})).action,'point',wording)
}
assert.equal((await plan(click,{},{...data,task:'请您帮我箭头指向文件菜单'})).action,'arrow')
console.log('Windows marker wording stays read-only on local miss, even when the model proposes a click')
assert.equal((await plan(propose({action:'switch',window:0}),{},{...data,task:'预演：切换窗口',windows:[{id:0}]})).action,'answer')
const preview=await plan(propose({action:'fill',box:[1,2,3,4],text:'test'}),{},imageData,undefined,attachments)
assert.equal(preview.action,'point')
assert.deepEqual(preview.box,[1,2,3,4])
assert.equal(preview.text,'')
console.log('Local guidance and preview OK')
const reading={...data,task:'告诉我当前页面的编号是多少',answerOnly:true}
const loading={...reading,observation:{canWait:true,waits:0}}
assert.deepEqual(await plan(propose({action:'wait'}),{},loading),{action:'wait'})
assert.equal((await plan(propose({action:'wait'}),{},reading)).action,'answer')
assert.equal((await plan(propose({action:'wait'}),{},{...loading,observation:{canWait:false}})).action,'answer')
for(const extra of [{ms:200000},{text:'点击'},{id:0},{box:[0,0,1,1]},{window:1}]){
  assert.throws(()=>validate({action:'wait',...extra},loading))
}
assert.throws(()=>validate({action:'wait'},data))
console.log('Bounded Windows reload, no embedded action or legacy activation OK')
const checkedPage={task:'查看隐私选项',controls:[{id:0,name:'设置'},{id:1,name:'其他入口'}],
  observation:{canWait:true,canCheck:true,effect:{action:'click',status:'unconfirmed',expected:'隐私'},avoid:[0]}}
for(const action of ['click','double','right','key']){
  const text=action==='key'?'enter':''
  assert.throws(()=>validate({action,id:0,text},checkedPage),/重复操作/)
  assert.equal(validate({action,id:1,text,expect:' 隐私 '},checkedPage).expect,'隐私')
}
assert.equal(validate({action:'key',text:'tab',id:0},checkedPage).text,'tab')
assert.equal(validate({action:'point',id:0},checkedPage).id,0)
for(const expect of ['','  ','设置','设置\n隐私','a'.repeat(91),['隐私'],{action:'click',id:0}]){
  assert.throws(()=>validate({action:'click',id:1,expect},checkedPage))
}
for(const action of ['fill','answer','clear','wait','key','drag']){
  assert.throws(()=>validate({action,id:1,text:'tab',expect:'隐私'},checkedPage),/核对条件/)
}
assert.throws(()=>validate({action:'click',id:0,expect:'隐私'},data))
const replans=[]
let savedImages=0
const changePath={async *stream(request){
  replans.push(request)
  yield {type:'text-delta',text:JSON.stringify(replans.length===1?{action:'click',id:0}:{action:'click',id:1,expect:'隐私'})}
}}
const nextStep=await plan(changePath,{}, {...checkedPage,image:imageData.image},undefined,
  {saveImages:images=>{savedImages++;return attachments.saveImages(images)}})
assert.equal(savedImages,1)
assert.equal(nextStep.id,1)
assert.equal(nextStep.expect,'隐私')
assert.equal(replans.length,2)
assert.match(replans[1].messages[0].content[0].text,/重新规划/)
assert.equal(replans[0].messages[1],replans[1].messages[1])
let duplicates=0
const blocked=await plan({async *stream(){
  duplicates++
  yield {type:'text-delta',text:'{"action":"key","text":"enter","id":0}'}
}}, {}, checkedPage)
assert.equal(duplicates,2)
assert.equal(blocked.action,'answer')
assert.match(blocked.message,/拦截重复/)
assert.equal((await plan(click,{}, {...checkedPage,answerOnly:true})).action,'answer')
const boxPage={...checkedPage,image:imageData.image,controls:[
  {id:0,name:'设置',box:[100,200,180,250]}, {id:1,name:'其他入口',box:[180,200,260,250]}]}
const overlap={action:'click',box:[110,210,145,230]}
assert.throws(()=>validate(overlap,boxPage),/重复操作/)
assert.equal(validate({action:'click',box:[175,210,185,230]},boxPage).id,-1)
let boxProposals=0
const viaBox=await plan({async *stream(){
  yield {type:'text-delta',text:JSON.stringify(++boxProposals===1?overlap:{action:'wait'})}
}}, {}, boxPage,undefined,attachments)
assert.deepEqual(viaBox,{action:'wait'})
assert.equal(boxProposals,2)
const claim=propose({action:'answer',message:'任务已完成！'})
const unverified=await plan(claim,{},checkedPage)
assert.match(unverified.message,/尚未核实/)
assert.doesNotMatch(unverified.message,/已完成/)
const changedPage={...checkedPage,observation:{...checkedPage.observation,effect:{status:'changed'}}}
const description=await plan(propose({action:'answer',message:'当前显示两个入口'}),{},changedPage)
assert.match(description.message,/仍需核对操作结果。.*\n当前显示两个入口/)
assert.equal((await plan(claim,{},reading)).message,'任务已完成！')
const freshPage={...checkedPage,observation:{...checkedPage.observation,
  effect:{action:'click',status:'appeared',expected:'隐私',pageConfirmed:true}}}
for(const message of ['任务已完成！','操作已经成功了。','执行成功','Done!','']){
  const reply=await plan(propose({action:'answer',message}),{},freshPage)
  assert.equal(reply.message,'已看到预期名称，仍需核对操作结果。')
}
assert.match((await plan(propose({action:'answer',message:'页面中有隐私选项'}),{},freshPage)).message,
  /仍需核对操作结果。\n页面中有隐私选项/)
let checkedTitle=0
const afterTitle=await plan({async *stream({messages}){
  assert.match(messages[0].content[0].text,/只允许重新观察/)
  assert.deepEqual(JSON.parse(messages[1].content[0].text),freshPage)
  yield {type:'text-delta',text:JSON.stringify({action:'click',id:checkedTitle++,pageConfirmed:true})}
}}, {},freshPage)
assert.equal(checkedTitle,2)
assert.equal(afterTitle.id,1)
assert.equal('pageConfirmed' in afterTitle,false)
console.log('Confirmed page observation, repeated target blocked and bare success claims removed OK')
console.log('Checked effects, one replan only, no repeated activation or duplicate screenshot save OK')
for(const action of ['click','switch','drag','fill','scroll','point']){
  const result=await plan(propose({action,id:0}),{},reading)
  assert.equal(result.action,'answer')
  assert.equal(result.id,-1)
}
assert.equal((await plan(propose({action:'answer',message:'编号123456'}),{},reading)).message,'编号123456')
console.log('Read-only page questions OK')
const draftPage={answerOnly:true,draftOnly:true,task:'总结当前页面',controls:[{id:0,name:'项目进度'}],
  observation:{canWait:true},windows:[{id:0,title:'不得传入目标'}],last:'旧回答',steps:['旧操作'],destination:'私密目标'}
const plainDraft={action:'draft',text:'第一条\n第二条\n然后点击提交'}
const draftModel={async *stream({messages}){
  assert.deepEqual(JSON.parse(messages[1].content[0].text),{task:'总结当前页面',controls:draftPage.controls})
  assert.match(messages[0].content[0].text,/纯文字草稿/)
  yield {type:'text-delta',text:JSON.stringify(plainDraft)}
}}
assert.deepEqual(await plan(draftModel,{},draftPage),plainDraft)
assert.deepEqual(await plan(propose({action:'wait'}),{},draftPage),{action:'wait'})
assert.equal((await plan(propose({action:'fill',id:0,text:'绕过'}),{},draftPage)).action,'answer')
assert.throws(()=>validate(plainDraft,reading))
assert.throws(()=>validate(plainDraft,{...draftPage,answerOnly:false}))
for(const extra of [{text:''},{text:'x'.repeat(2001)},{text:'x\u0000y'},{text:'x\u202ey'},
  {id:0},{window:1},{box:[0,0,1,1]},{message:'完成'},{confirm:true},{auto:true},{copyable:true}]){
  assert.throws(()=>validate({...plainDraft,...extra},draftPage))
}
for(const action of ['click','switch','fill','drag','key','point','scroll']){
  assert.throws(()=>validate({action,id:0,text:'enter',window:0},draftPage))
}
const recall={...reading,allowRecall:true}
assert.equal((await plan(propose({action:'answer',message:'可复用回复'}),{},recall)).copyable,true)
for(const response of [{action:'answer',message:'x'.repeat(901),copyable:true},{action:'answer',message:''},
   {action:'fill',id:0,text:'原文',copyable:true},{action:'wait',copyable:true}]){
  assert.equal((await plan(propose(response),{},recall)).copyable,undefined)
}
assert.equal((await plan(propose({action:'answer',message:'超时',copyable:true}),{},draftPage)).copyable,undefined)
console.log('Draft source isolation, single text result, no embedded commands or recall of truncated answers OK')
const dragPlan = {action:'drag',id:0,end:[700,650],systemDrag:true}
const checkedDrag = validate(dragPlan,data)
assert.deepEqual(checkedDrag.end,[700,650])
assert.equal('systemDrag' in checkedDrag,false)
for(const end of [undefined,[],[0],[0,1,2],[-1,5],[1001,2],[1.3,3],['30',60]]){
  assert.throws(()=>validate({...dragPlan,end},data))
}
assert.throws(()=>validate({...dragPlan,id:99},data))
console.log('Drag bounds and local-only mouse consent OK')
