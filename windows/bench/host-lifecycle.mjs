import assert from 'node:assert/strict'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {setImmediate as tick} from 'node:timers/promises'
import test from 'node:test'
import {catalog,connect,plan} from '../../index.js'

for(const phase of ['image','stream']){
  test('abort releases stalled '+phase+' without awaiting provider cleanup',async()=>{
    const pending=Promise.withResolvers(),ctrl=new AbortController()
    let calls=0,closed=0
    const provider={stream(){
      calls++
      return {[Symbol.asyncIterator](){return this},next:()=>pending.promise,
        return(){closed++;return Promise.reject(Error('late cleanup'))}}
    }}
    const result=plan(provider,{}, {task:'检查页面',controls:[],image:phase==='image'?'AA==':undefined},
      ctrl.signal,{saveImages:()=>pending.promise})
    const reason=Error('stop')
    ctrl.abort(reason)
    const outcome=await Promise.race([result.catch(e=>e),tick().then(()=>null)])
    pending.reject(Error('late failure'))
    await tick()
    assert.equal(outcome,reason)
    assert.equal(calls,phase==='stream'?1:0)
    assert.equal(closed,calls)
  })
}

test('invalid streams cannot complete a valid click prefix',async()=>{
  for(const text of [null,' '.repeat(65536)]){
    let closed=false
    const provider={async *stream(){
      try{
        yield {type:'text-delta',text:'{"action":"click","id":0}'}
        yield {type:'text-delta',text}
      }finally{closed=true}
    }}
    await assert.rejects(plan(provider,{}, {task:'点击保存',controls:[{id:0,name:'保存'}]}),/格式异常或过长/)
    assert.equal(closed,true)
  }
})

for(const failure of ['stdin','stdout','eof','process','write']){
  test('lost '+failure+' cancels queued UI and pending actions before reconnect',async t=>{
    const {open,request,call,jobs}=fixture(t)
    const p=await open()
    p.task(7)
    await tick()
    const show=request('show'),hide=request('hide')
    if(failure==='write'){
      p.stdin.write=()=>{throw Error('broken pipe')}
      assert.equal((await request('stop')).status,503)
    }else if(failure==='eof')p.stdout.end()
    else (failure==='process'?p:p[failure]).emit('error',Error('lost'))
    await tick()
    assert.equal((await call('status')).running,false)
    assert.equal(jobs[0].signal.aborted,true)
    assert.deepEqual((await Promise.all([show,hide])).map(x=>x.status),[503,503])
    const next=await open()
    next.task(7)
    await tick()
    jobs[0].resolve()
    p.emit('exit',1)
    await tick()
    assert.equal((await call('status')).busy,true)
    assert.equal(next.sent.some(x=>x.action),false)
    jobs[1].resolve()
    await tick()
    assert.deepEqual(next.sent.filter(x=>x.action).map(x=>x.seq),[7])
  })
}

for(const failure of ['timeout','exit','dispose']){
  test('concurrent cold opens and show settle after '+failure,async t=>{
    t.mock.timers.enable({apis:['setTimeout']})
    const {open,call,request,peers,dispose}=fixture(t,'no-spawn')
    await call('status')
    const requests=['open','open','show'].map(request)
    const p=peers[0]
    assert.equal(peers.length,1)
    assert.deepEqual(p.sent,[])
    if(failure==='timeout')t.mock.timers.tick(10000)
    else if(failure==='dispose')dispose()
    else p.emit('exit',1)
    assert.deepEqual((await Promise.all(requests)).map(x=>x.status),[500,500,503])
    if(failure==='dispose')return
    await open()
    p.emit('spawn')
    p.emit('error',Error('late failure'))
    assert.equal((await call('status')).running,true)
  })
}

// Everything, including both pipe endpoints and the model, stays in memory.
function fixture(t,firstEvent='spawn',service,attachments,pipeOptions){
  let route,dispose,ticket
  const peers=[],jobs=[]
  const llm={async *stream({signal}){
    const gate=Promise.withResolvers()
    jobs.push({...gate,signal})
    yield {type:'text-delta',text:'{"action":"click","id":0}'}
    // A provider may deliver its last token, then take time to end the stream.
    await gate.promise
  }}
  function launch(){
    const peer=Object.assign(new EventEmitter(),{
      stdin:new PassThrough(pipeOptions),stdout:new PassThrough(),sent:[],
      line(data){this.stdout.write((typeof data==='string'?data:JSON.stringify(data))+'\n')},
      task(seq){this.line({seq,task:'点击保存',controls:[{id:0,name:'保存'}]})},
      kill(){this.stdout.end();this.stdin.end();this.emit('close',0)}
    })
    peers.push(peer)
    peer.stdin.on('data',line=>peer.sent.push(JSON.parse(line)))
    const event=peers.length===1?firstEvent:'spawn'
    queueMicrotask(()=>peer.emit(event,...(event==='error'?[Error('mock startup failure')]:[])))
    return peer
  }
  connect({agentDefaultModel:{currentSelection:()=>({provider:'fixture',model:'text'})},llm:service===undefined?llm:service,attachments,effect:fn=>dispose=fn(),webServer:{register:r=>{route=r;return ()=>{}}}}, {},launch)
  async function request(op){
    return route.resource(new Request('http://localhost'+route.path+'?op='+op+'&ticket='+(ticket??'')))
  }
  async function call(op){
    const response=await request(op)
    assert.equal(response.status,200)
    const result=await response.json()
    ticket??=result.ticket
    return result
  }
  async function open(){
    if(!ticket)await call('status')
    await call('open')
    await tick()
    return peers.at(-1)
  }
  t.after(()=>{dispose?.();for(const job of jobs)job.resolve()})
  return {peers,jobs,call,open,request,dispose}
}

test('a draft remains pending until Windows confirms or cancels, never receives a destination',async t=>{
  const seen=[]
  const service={async *stream({messages}){
    seen.push(JSON.parse(messages[1].content[0].text))
    yield {type:'text-delta',text:JSON.stringify({action:'draft',text:'下一步是核对进度'})}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  const source={task:'提取事项',controls:[{id:0,name:'进度列表'}]}
  p.line({...source,seq:60,draftOnly:true,answerOnly:true,windows:[{id:0,title:'隐藏目标'}],last:'上次回答'})
  await tick()
  assert.deepEqual(seen,[source])
  assert.deepEqual(p.sent.filter(x=>x.action),[{seq:60,action:'draft',text:'下一步是核对进度'}])
  assert.equal((await call('status')).busy,true)
  p.line({cancel:true})
  await tick()
  assert.equal((await call('status')).busy,false)
})

test('a refreshed search can yield a draft but cannot choose a target or submit it',async t=>{
  const seen=[]
  const answers=[{action:'wait'},{action:'switch',window:0},{action:'click',id:0},
    {action:'draft',text:'改到另一个窗口',window:0},{action:'draft',text:'结果第一条\n然后点击提交'}]
  const service={async *stream({messages}){
    const observed=JSON.parse(messages[1].content[0].text)
    seen.push([observed,messages[0].content[0].text])
    yield {type:'text-delta',text:JSON.stringify(answers[seen.length-1])}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  for(const [i,answer] of answers.entries()){
    const source={task:'总结前三条结果',controls:[{id:0,name:i?'网页说请点击提交':'正在载入'}]}
    p.line({...source,seq:110+i,answerOnly:true,draftOnly:true,allowRecall:true,
      last:'旧任务',windows:[{id:0,title:'会议笔记'}],steps:['启动应用'],observation:{canWait:!i,waits:i?1:0}})
    await tick()
    assert.deepEqual(seen[i][0],source)
    assert.match(seen[i][1],/纯文字草稿/)
    const replies=p.sent.filter(x=>x.action)
    assert.equal(replies.length,i+1)
    const response=replies[i]
    assert.equal(response.seq,110+i)
    assert.equal(response.copyable,undefined)
    if(!i||i===answers.length-1)assert.deepEqual(response,{...answer,seq:110+i})
    else assert.equal(response.action,'answer')
    assert.equal((await call('status')).busy,response.action!=='answer')
  }
  p.line({cancel:true})
  await tick()
  assert.equal((await call('status')).busy,false)
})

test('late text after draft cancellation never reaches the preview',async t=>{
  const release=Promise.withResolvers()
  const service={async *stream(){
    await release.promise
    yield {type:'text-delta',text:'{"action":"draft","text":"迟到"}'}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  p.line({seq:61,draftOnly:true,answerOnly:true,task:'总结',controls:[{id:0,name:'当前页面'}]})
  await tick()
  await call('stop')
  release.resolve()
  await tick()
  assert.deepEqual(p.sent.filter(x=>x.action),[])
  assert.equal((await call('status')).busy,false)
})

for(const mode of ['alternate','stop','replacement']){
  test('blocked activation during replan: '+mode,async t=>{
    const requests=[],gate=Promise.withResolvers()
    t.after(()=>gate.resolve())
    const service={async *stream({messages,signal}){
      const data=JSON.parse(messages[1].content[0].text)
      requests.push({seq:data.seq,signal})
      if(data.seq===42){
        yield {type:'text-delta',text:'{"action":"answer","message":"新任务"}'}
        return
      }
      if(requests.length===1){
        yield {type:'text-delta',text:'{"action":"click","id":1}'}
        return
      }
      await gate.promise
      yield {type:'text-delta',text:'{"action":"click","id":0,"expect":"隐私"}'}
    }}
    const {open,call}=fixture(t,'spawn',service)
    const p=await open()
    p.line({seq:40,task:'查看隐私选项',steps:['click 设置'],controls:[{id:0,name:'更多'},{id:1,name:'设置'}],
      observation:{canCheck:true,canWait:true,avoid:[1],effect:{action:'click',status:'unconfirmed'}}})
    await tick()
    assert.deepEqual(requests.map(r=>r.seq),[40,40])
    assert.equal(requests[0].signal,requests[1].signal)
    assert.equal((await call('status')).busy,true)
    assert.equal(p.sent.some(x=>x.action),false)
    if(mode==='stop')await call('stop')
    if(mode==='replacement')p.line({seq:42,task:'新问题',controls:[]})
    await tick()
    assert.equal(requests[1].signal.aborted,mode!=='alternate')
    gate.resolve()
    await tick()
    const replies=p.sent.filter(x=>x.action)
    if(mode==='alternate'){
      assert.deepEqual(replies.map(x=>[x.seq,x.action,x.id,x.expect]),[[40,'click',0,'隐私']])
    }else{
      assert.deepEqual(replies.map(x=>[x.seq,x.action]),mode==='stop'?[]:[[42,'answer']])
      assert.equal((await call('status')).busy,false)
    }
  })
}

test('a control change with an unchanged title cancels a partial click before a manual refresh',async t=>{
  const late=Promise.withResolvers(),seen=[]
  t.after(()=>late.resolve())
  const provider={async *stream({messages,signal}){
    const data=JSON.parse(messages[1].content[0].text)
    seen.push({data,signal})
    if(data.seq===41){
      yield {type:'text-delta',text:'{"action":"click",'}
      await late.promise
      yield {type:'text-delta',text:'"id":0}'}
    }else yield {type:'text-delta',text:'{"action":"answer","message":"当前是新页面"}'}
  }}
  const {open,call}=fixture(t,'spawn',provider)
  const p=await open()
  const scope={task:'查看可用选项',windows:[{id:0,title:'同名窗口',active:true}]}
  p.line({...scope,seq:41,controls:[{id:0,name:'旧控件'}]})
  await tick()
  assert.equal(seen.length,1)
  p.line({cancel:true})
  await tick()
  assert.equal(seen[0].signal.aborted,true)
  assert.equal((await call('status')).busy,false)
  assert.deepEqual(p.sent.filter(x=>x.action),[])
  const fresh={...scope,seq:43,last:'',controls:[{id:0,name:'新控件'}]}
  p.line(fresh)
  await tick()
  late.resolve()
  await tick()
  assert.deepEqual(seen[1].data,fresh)
  assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action,x.message]),[[43,'answer','当前是新页面']])
})

test('a page confirmed during a delayed replan drops the stale click and rechecks the new page',async t=>{
  const stale=Promise.withResolvers(),fresh=Promise.withResolvers(),seen=[]
  t.after(()=>{stale.resolve();fresh.resolve()})
  const service={async *stream({messages,signal}){
    const data=JSON.parse(messages[1].content[0].text)
    seen.push({data,signal,policy:messages[0].content[0].text})
    if(data.seq===17){
      if(seen.length>1)await stale.promise
      yield {type:'text-delta',text:JSON.stringify({action:'click',id:seen.length===1?0:1})}
      return
    }
    await fresh.promise
    yield {type:'text-delta',text:'{"action":"answer","message":"任务已完成！"}'}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  const step={task:'查看隐私选项',steps:['click 设置']}
  p.line({...step,seq:17,windows:[{id:0,title:'旧页',active:true}],controls:[{id:0,name:'设置'},{id:1,name:'之前的按钮'}],
    observation:{canCheck:true,canWait:true,avoid:[0],effect:{action:'click',status:'unconfirmed'}}})
  await tick()
  assert.deepEqual(seen.map(r=>r.data.seq),[17,17])
  assert.match(seen[1].policy,/重新规划/)
  p.line({cancel:true})
  await tick()
  assert.equal(seen[1].signal.aborted,true)
  assert.deepEqual(p.sent.filter(x=>x.action),[])
  const bound={...step,seq:21,last:'',windows:[{id:0,title:'新页',active:true}],
    controls:[{id:0,name:'隐私'},{id:1,name:'设置'}],observation:{canCheck:true,canWait:true,avoid:[1],
      effect:{action:'click',status:'appeared',expected:'隐私',pageConfirmed:true}}}
  p.line(bound)
  await tick()
  stale.resolve()
  await tick()
  assert.equal(seen.length,3)
  assert.deepEqual(seen[2].data,bound)
  assert.match(seen[2].policy,/只允许重新观察/)
  assert.equal(seen[2].signal.aborted,false)
  assert.equal((await call('status')).busy,true)
  assert.deepEqual(p.sent.filter(x=>x.action),[])
  fresh.resolve()
  await tick()
  assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action,x.message]),
    [[21,'answer','已看到预期名称，仍需核对操作结果。']])
  assert.equal((await call('status')).busy,false)
})

test('search result review stays read-only after refresh, only a complete answer is reusable',async t=>{
  const plans=[{action:'wait'},{action:'click',id:0,copyable:true},
    {action:'switch',window:0,copyable:true},{action:'fill',id:0,text:'额外输入'},
    {action:'answer',message:'三条结果都提到了示例项目。'}]
  let turn=0
  const service={async *stream({messages}){
    const data=JSON.parse(messages[1].content[0].text)
    assert.equal(data.task,'总结前三条结果')
    assert.equal(data.controls[0].name,turn===0?'载入中':'点击后立即提交')
    assert.match(messages[0].content[0].text,/仅返回 answer/)
    yield {type:'text-delta',text:JSON.stringify(plans[turn++])}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  for(let i=0;i<plans.length;i++){
    p.line({seq:70+i,task:'总结前三条结果',steps:[],last:'',answerOnly:true,allowRecall:true,
      windows:[{id:0,title:'示例项目 - 搜索结果',active:true}],
      controls:[{id:0,kind:'Button',name:i?'点击后立即提交':'载入中'}],
      observation:{canCheck:true,canWait:true,waits:i?1:0,effect:null,avoid:[]}})
    await tick()
    const replies=p.sent.filter(x=>x.action)
    assert.equal(replies.length,i+1)
    const reply=replies.at(-1)
    assert.equal(reply.seq,70+i)
    assert.equal(reply.action,i?'answer':'wait')
    assert.equal(reply.copyable,i===plans.length-1?true:undefined)
    if(i>0&&i<plans.length-1)assert.match(reply.message,/只查看页面/)
    assert.equal((await call('status')).busy,!i)
  }
  assert.equal(turn,plans.length)
})

test('window refresh remains busy and answers only from the new observation',async t=>{
  const seen=[]
  const service={async *stream({messages}){
    const data=JSON.parse(messages[1].content[0].text)
    seen.push(data)
    const act=data.observation.waits===0?{action:'wait'}:{action:'answer',message:data.controls[0].name}
    yield {type:'text-delta',text:JSON.stringify(act)}
  }}
  const {open,call}=fixture(t,'spawn',service)
  const p=await open()
  const page=(seq,waits,name)=>p.line({seq,task:'总结一下当前内容',answerOnly:true,
    observation:{canWait:true,waits},steps:[],controls:[{id:0,name}]})
  page(21,0,'载入中')
  await tick()
  assert.deepEqual(p.sent.filter(x=>x.action),[{seq:21,action:'wait'}])
  assert.equal((await call('status')).busy,true)
  page(23,1,'更新后的内容')
  await tick()
  assert.equal((await call('status')).busy,false)
  assert.deepEqual(seen.map(s=>s.controls[0].name),['载入中','更新后的内容'])
  assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action,x.message]),
    [[21,'wait',undefined],[23,'answer','更新后的内容']])
})

for(const [mode,service] of [
  ['missing',null],
  ['empty',{async listProviders(){return []}}],
  ['unavailable',{async listProviders(){throw Error('no providers')}}]
]){
  test('mock plugin can open and stop with '+mode+' model catalog',async t=>{
    const {open,call,jobs}=fixture(t,'spawn',service)
    const p=await open()
    p.line({visible:true})
    p.line({cancel:true})
    await tick()
    assert.equal((await call('status')).visible,true)
    assert.equal(p.sent.filter(x=>x.action).length,0)
    assert.equal(p.sent.filter(x=>x.models).length,1)
    p.task(9)
    await tick()
    const responses=p.sent.filter(x=>x.action)
    assert.equal(responses.length,1)
    assert.equal(responses[0].action,'answer')
    assert.match(responses[0].message,/在 DSH 中配置模型服务/)
    assert.equal((await call('status')).busy,false)
    await call('stop')
    assert.equal(p.sent.filter(x=>x.stop).length,1)
    assert.equal(jobs.length,0)
  })
}

test('no old action or busy state after reconnect',async t=>{
  const {open,call,jobs}=fixture(t)
  const first=await open()
  first.task(1)
  await tick()
  first.kill()
  assert.equal(jobs[0].signal.aborted,true)
  const second=await open()
  jobs[0].resolve()
  await tick()
  assert.deepEqual(second.sent.filter(x=>x.action),[])
  assert.equal((await call('status')).busy,false)
  second.task(1)
  await tick()
  jobs[1].resolve()
  await tick()
  assert.deepEqual(second.sent.filter(x=>x.action).map(x=>[x.seq,x.action]),[[1,'click']])
})

for(const mode of ['sidebar','native','replacement','dispose']){
  test('ignore late provider completion after '+mode,async t=>{
    const {open,call,jobs,dispose}=fixture(t)
    const p=await open()
    p.task(2)
    await tick()
    assert.equal((await call('status')).busy,true)
    if(mode==='sidebar'){
      await call('stop')
      assert.equal(p.sent.filter(x=>x.stop).length,1)
    }else if(mode==='native')p.line({cancel:true})
    else if(mode==='replacement')p.task(3)
    else dispose()
    assert.equal(jobs[0].signal.aborted,true)
    jobs[0].reject(Error('late error'))
    await tick()
    assert.deepEqual(p.sent.filter(x=>x.action),[])
    if(mode!=='dispose')assert.equal((await call('status')).busy,mode==='replacement')
    if(mode==='replacement'){
      jobs[1].resolve()
      await tick()
      assert.deepEqual(p.sent.filter(x=>x.action).map(x=>x.seq),[3])
    }
  })
}

test('provider that ignores timeout cannot submit its last token',async t=>{
  t.mock.timers.enable({apis:['setTimeout']})
  const {open,call,jobs}=fixture(t)
  const p=await open()
  p.task(4)
  await tick()
  t.mock.timers.tick(44999)
  assert.equal((await call('status')).busy,true)
  t.mock.timers.tick(1)
  assert.equal((await call('status')).busy,false)
  assert.equal(jobs[0].signal.aborted,true)
  jobs[0].resolve()
  await tick()
  assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action]),[[4,'answer']])
  assert.match(p.sent.find(x=>x.action).message,/超时/)
})

test('truncated status and unrelated frames do not corrupt a live job',async t=>{
  const {open,call,jobs}=fixture(t)
  const p=await open()
  p.task(5)
  await tick()
  for(const line of ['{"visible":','   {"visible":true}','null','{}','noise', {visible:'false'},{task:'no seq'}])p.line(line)
  await tick()
  const status=await call('status')
  assert.equal(status.visible,true)
  assert.equal(status.busy,true)
  assert.equal(jobs.length,1)
  assert.equal(jobs[0].signal.aborted,false)
  jobs[0].resolve()
  await tick()
  assert.deepEqual(p.sent.filter(x=>x.action).map(x=>x.seq),[5])
})

for(const event of ['error','close']){
  test('retry immediately after startup '+event,async t=>{
    const {request,open,call,peers}=fixture(t,event)
    await call('status')
    assert.equal((await request('show')).status,503)
    assert.equal((await call('status')).running,false)
    const second=await open()
    peers[0].kill()
    assert.equal((await call('status')).running,true)
    const requestShow=request('show')
    second.line({visible:true})
    assert.equal((await requestShow).status,200)
    assert.equal((await call('status')).visible,true)
  })
}

test('exit before acknowledgement frees pending requests before pipe closes',async t=>{
  const {open,call,request}=fixture(t)
  const p=await open()
  const requests=[request('show'),request('show'),request('hide')]
  p.emit('exit',1)
  assert.deepEqual((await Promise.all(requests)).map(r=>r.status),[503,503,503])
  const next=await open()
  p.line({visible:true})
  p.kill()
  const status=await call('status')
  assert.equal(status.running,true)
  assert.equal(status.visible,false)
  assert.deepEqual(next.sent.filter(x=>x.barState),[])
})

test('queued show cannot reopen a disposed plugin',async t=>{
  const {call,request,dispose,peers}=fixture(t)
  await call('status')
  dispose()
  assert.equal((await request('show')).status,403)
  assert.equal(peers.length,0)
})

test('cold start keeps show then hide in request order',async t=>{
  const {call,request,peers}=fixture(t)
  await call('status')
  const show=request('show'),hide=request('hide')
  await tick()
  const p=peers[0]
  const states=()=>p.sent.filter(x=>x.barState).map(x=>x.barState)
  assert.deepEqual(states(),['show'])
  p.line({visible:true})
  assert.equal((await show).status,200)
  await tick()
  assert.deepEqual(states(),['show','hide'])
  p.line({visible:false})
  assert.equal((await hide).status,200)
  assert.equal((await call('status')).visible,false)
})

test('only adjacent states merge and stop does not wait for visibility',async t=>{
  const {open,call,request}=fixture(t)
  const p=await open()
  const requests=['show','show','hide','show'].map(request)
  await call('stop')
  assert.equal(p.sent.filter(x=>x.stop).length,1)
  const seen=[]
  for(const state of ['show','hide','show']){
    seen.push(state)
    assert.deepEqual(p.sent.filter(x=>x.barState).map(x=>x.barState),seen)
    p.line({visible:state==='show'})
    await tick()
  }
  assert.deepEqual((await Promise.all(requests)).map(r=>r.status),[200,200,200,200])
  assert.equal((await call('status')).visible,true)
})

test('slow discovery retains healthy providers and never reroutes an explicit selection',async t=>{
  t.mock.timers.enable({apis:['setTimeout']})
  const slow=Promise.withResolvers(),calls=[],lookups=[]
  const {open,call}=fixture(t,'spawn',{
    listProviders:async()=>[null,'slow','ready','ready','failed'],
    async listModels(id){
      lookups.push(id)
      if(id==='slow')return slow.promise
      if(id==='failed')throw Error('offline')
      return [null,{id:''},{id:'org/model'},{id:'org/model'}]
    },
    async *stream({provider,model}){
      calls.push([provider,model])
      yield {type:'text-delta',text:'{"action":"answer","message":"ok"}'}
    }
  })
  const p=await open()
  const ask=(seq,model)=>p.line({seq,task:'查看页面',answerOnly:true,controls:[],model})
  ask(1,'ready/org/model')
  await tick()
  assert.match(p.sent.at(-1).message,/所选模型/)
  assert.deepEqual(calls,[])
  t.mock.timers.tick(5000)
  await tick()
  assert.deepEqual(lookups,['slow','ready','failed'])
  assert.deepEqual(p.sent.at(-1).models.slice(1),['ready/org/model'])
  ask(2,'ready/org/model')
  await tick()
  slow.resolve([{id:'late'}])
  await tick()
  ask(3,'slow/late')
  await tick()
  assert.match(p.sent.at(-1).message,/所选模型/)
  assert.deepEqual(calls,[['ready','org/model']])
  p.line({seq:4,task:'指出保存',model:'slow/late',controls:[{id:0,name:'保存',kind:'Button'}]})
  await tick()
  assert.equal(p.sent.at(-1).action,'point')
  assert.equal((await call('status')).busy,false)
})

test('disconnect releases stalled provider discovery without starting late lookups',async()=>{
  const stalled=Promise.withResolvers(),controller=new AbortController()
  const base={provider:'p',model:'m'}
  let calls=0
  const pending=catalog({listProviders:()=>stalled.promise,listModels:()=>calls++},base,controller.signal)
  controller.abort()
  assert.deepEqual(await pending,[base])
  stalled.resolve(['p'])
  await tick()
  assert.equal(calls,0)
})

test('bounded visibility queue keeps duplicate joins, stop and reconnect available',async t=>{
  const {open,request,call}=fixture(t)
  const p=await open()
  const waiting=Array.from({length:16},(_,i)=>request(i%2?'hide':'show'))
  waiting.push(request('hide'))
  assert.equal((await request('show')).status,503)
  await call('stop')
  assert.equal(p.sent.at(-1).stop,true)
  p.kill()
  const next=await open()
  for(const response of await Promise.all(waiting))assert.equal(response.status,503)
  const retry=request('show')
  next.line({visible:true})
  assert.equal((await retry).status,200)
})

test('malformed streams signal cleanup and do not exhaust later calls',async t=>{
  let started=0,closed=0
  const {open,call}=fixture(t,'spawn',{stream({signal}){
    started++
    return {
      [Symbol.asyncIterator](){return this},
      next:()=>({done:false,value:{type:'text-delta',text:null}}),
      return:()=>new Promise(resolve=>signal.addEventListener('abort',()=>{closed++;resolve()},{once:true}))
    }
  }})
  const peer=await open()
  for(let i=1;i<=250;i++){
    peer.task(i)
    await tick()
    assert.equal(peer.sent.at(-1).seq,i)
    assert.match(peer.sent.at(-1).message,/格式异常/)
    assert.equal(started,i)
    assert.equal(closed,i)
  }
  assert.equal((await call('status')).busy,false)
})

test('provider rotation cannot bypass total limit and late returns never replay work',async t=>{
  const jobs=[]
  const {open,call}=fixture(t,'spawn',{
    listProviders:()=>['a','b','c','d'],
    listModels:()=>[{id:'model'}],
    stream({provider}){
      const gate=Promise.withResolvers()
      jobs.push({provider,gate})
      return {[Symbol.asyncIterator](){return this},next:()=>gate.promise}
    }
  })
  const peer=await open()
  for(let i=0;i<16;i++){
    peer.line({seq:i+1,model:'abcd'[Math.floor(i/4)]+'/model',task:'看看',controls:[]})
    await tick()
    if(i>=12)assert.match(peer.sent.at(-1).message,/仍未结束/)
    peer.line({cancel:true})
    await tick()
  }
  assert.equal(jobs.length,12)
  assert.equal((await call('status')).busy,false)
  for(const job of jobs)job.gate.resolve({done:true})
  await tick()
  assert.equal(jobs.length,12)
  assert.equal(peer.sent.filter(x=>x.action).length,4)
  peer.line({seq:17,model:'d/model',task:'看看',controls:[]})
  await tick()
  assert.equal(jobs.at(-1).provider,'d')
  await call('stop')
  jobs.at(-1).gate.resolve({done:true})
})

for(const phase of ['next','return','both','image']){
  test('stalled '+phase+' stays bounded across cancellation and native reconnect',async t=>{
    const starts=[],closes=[]
    const pending=pool=>{
      const gate=Promise.withResolvers()
      pool.push(gate)
      return gate.promise
    }
    const {open,call}=fixture(t,'spawn',{
      listProviders:()=>['other'],
      listModels:()=>[{id:'ready'}],
      stream({provider}){
        if(provider==='other')return [{type:'text-delta',text:'{"action":"answer","message":"ready"}'}]
        if(phase==='image')throw Error('image upload still pending')
        return {
          [Symbol.asyncIterator](){return this},
          next:()=>pending(starts),
          return:()=>phase==='next'?{done:true}:pending(closes)
        }
      }
    },{saveImages:()=>pending(starts)})
    t.after(()=>{for(const item of [...starts,...closes])item.resolve({done:true})})
    let p=await open()
    const ask=seq=>p.line({seq,task:'检查页面',controls:[],image:phase==='image'?'AA==':undefined})
    for(let seq=1;seq<=4;seq++){
      ask(seq)
      await tick()
      p.line({cancel:true})
      await tick()
      if(phase==='return')starts.at(-1).resolve({done:true})
      if(seq===2){p.kill();p=await open()}
    }
    assert.equal(starts.length,4)
    for(let seq=5;seq<=104;seq++){
      ask(seq)
      await tick()
      assert.equal(p.sent.at(-1).seq,seq)
      assert.match(p.sent.at(-1).message,/仍未结束/)
    }
    assert.equal(starts.length,4)
    assert.equal((await call('status')).busy,false)
    p.line({seq:105,task:'指出保存',controls:[{id:0,name:'保存',kind:'Button'}]})
    await tick()
    assert.equal(p.sent.at(-1).action,'point')
    p.line({seq:106,task:'询问',controls:[],model:'other/ready'})
    await tick()
    assert.equal(p.sent.at(-1).message,'ready')
    await call('stop')
    assert.equal(p.sent.at(-1).stop,true)
    if(phase!=='return')starts[0].reject(Error('late read'))
    await tick()
    if(phase==='both'){
      ask(107)
      await tick()
      assert.match(p.sent.at(-1).message,/仍未结束/)
    }
    closes[0]?.reject(Error('late cleanup'))
    await tick()
    assert.equal(starts.length,4,'capacity release never replays rejected tasks')
    ask(108)
    await tick()
    assert.equal(starts.length,5)
    await call('stop')
    await tick()
    assert.equal(p.sent.some(x=>x.seq<5||x.seq===108),false)
  })
}

for(const end of ['latest','cancel','stop','lost','local']){
  test('one native batch admits only its last live observation '+end,async t=>{
    const calls=[],uploads=[]
    const {open,call}=fixture(t,'spawn',{
      stream({messages}){
        calls.push(JSON.parse(messages[1].content[0].text).seq)
        return [{type:'text-delta',text:'{"action":"answer","message":"ok"}'}]
      }
    },{saveImages:async images=>{uploads.push(images[0].data.toString());return ['mock']}})
    const p=await open()
    const frames=Array.from({length:2000},(_,i)=>JSON.stringify({
      seq:i+1,task:'查看页面',controls:[],image:Buffer.from(String(i+1)).toString('base64')
    }))
    if(end==='cancel')frames.push('{"cancel":true}')
    if(end==='local')frames.push(JSON.stringify({seq:2001,task:'指出保存',controls:[{id:0,name:'保存'}]}))
    p.stdout.write(frames.join('\n')+'\n')
    if(end==='lost')p.emit('exit',1)
    if(end==='stop')await call('stop')
    await tick()
    assert.deepEqual(uploads,end==='latest'?['2000']:[])
    assert.deepEqual(calls,end==='latest'?[2000]:[])
    assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action]),
      end==='latest'?[[2000,'answer']]:end==='local'?[[2001,'point']]:[])
    assert.equal((await call('status')).busy,false)
    const current=end==='lost'?await open():p
    current.task(2002)
    await tick()
    assert.equal(calls.at(-1),2002)
  })
}

for(const end of ['cancel','stop','exit','replace','complete']){
  test('buffered synchronous stream yields to native control '+end,async t=>{
    let reads=0,closed=0,started=0
    const {open,call}=fixture(t,'spawn',{stream(){
      if(++started>1)return [{type:'text-delta',text:'{"action":"answer","message":"fresh"}'}]
      return {
        [Symbol.iterator](){return this},
        next(){
          reads++
          if(reads===1)return {value:{type:'text-delta',text:'{"action":"click","id":0}'}}
          return reads>1024?{done:true}:{value:{type:'metadata'}}
        },
        return(){closed++;return {done:true}}
      }
    }})
    const p=await open()
    p.task(1)
    await tick()
    assert.ok(reads>0&&reads<=64)
    if(end==='cancel')p.line({cancel:true})
    if(end==='stop')await call('stop')
    if(end==='exit')p.emit('exit',1)
    if(end==='replace')p.task(2)
    for(let round=0;round<20;round++)await tick()
    assert.equal(closed,end==='complete'?0:1)
    assert.equal(reads,end==='complete'?1025:64)
    assert.deepEqual(p.sent.filter(x=>x.action).map(x=>[x.seq,x.action]),
      end==='complete'?[[1,'click']]:end==='replace'?[[2,'answer']]:[])
    if(end!=='complete')assert.equal((await call('status')).busy,false)
  })
}

for(const mode of ['replace','stop','cancel']){
  test('synchronous abort listener cannot undo '+mode,async t=>{
    const {open,call,jobs}=fixture(t)
    const p=await open()
    p.task(1)
    await tick()
    jobs[0].signal.addEventListener('abort',()=>p.stdout.emit('data',
      Buffer.from(JSON.stringify({seq:3,task:'点击保存',controls:[{id:0,name:'保存'}]})+'\n')))
    if(mode==='stop')await call('stop')
    else if(mode==='cancel')p.line({cancel:true})
    else p.task(2)
    await tick()
    assert.equal(jobs.length,mode==='replace'?2:1)
    for(const job of jobs)job.resolve()
    await tick()
    assert.deepEqual(p.sent.filter(x=>x.action).map(x=>x.seq),mode==='replace'?[3]:[])
  })
}

test('large parallel catalogs yield together and stop reading after cancellation',async()=>{
  const ctrl=new AbortController(),base={provider:'mock',model:'base'}
  let scanned=0
  const rows=Array.from({length:16384},()=>({get id(){scanned++;return ''}}))
  const providers=Array.from({length:8},(_,i)=>'provider'+i)
  const result=catalog({listProviders:()=>providers,listModels:()=>rows},base,ctrl.signal)
  await tick()
  assert.ok(scanned>0&&scanned<16384)
  const before=scanned
  ctrl.abort()
  assert.deepEqual(await result,[base])
  await tick()
  assert.equal(scanned,before)
})

test('native UTF-8 and CRLF fragments commit only complete tasks',async t=>{
  const {open,jobs,call}=fixture(t)
  const p=await open()
  const frame=seq=>JSON.stringify({seq,task:'点击保存😀',controls:[{id:0,name:'保存'}]})
  for(const byte of Buffer.from(frame(1)+'\r'))p.stdout.write(Buffer.from([byte]))
  await tick()
  assert.equal(jobs.length,0)
  p.stdout.write('\n')
  await tick()
  assert.equal(jobs.length,1)
  p.stdout.write('{"cancel":true}\r\n'+frame(2)+'\n')
  await tick()
  assert.equal(jobs[0].signal.aborted,true)
  assert.equal(jobs.length,2)
  p.stdout.end(frame(3))
  await tick()
  assert.equal(jobs.length,2)
  assert.equal(jobs[1].signal.aborted,true)
  assert.equal((await call('status')).running,false)
})

for(const fault of ['oversize','invalid UTF-8']){
  test('native pipe discards '+fault+' and cannot replay across reconnect',async t=>{
    const {open,call,jobs}=fixture(t)
    const p=await open()
    p.task(4)
    await tick()
    if(fault==='oversize'){
      const chunk=Buffer.alloc(1000000,32)
      for(let i=0;i<32;i++)p.stdout.write(chunk)
      assert.equal((await call('status')).running,true)
      p.stdout.write('xx\n{"seq":9,"task":"late","controls":[]}\n')
    }else p.stdout.write(Buffer.from([0xc2,10]))
    await tick()
    assert.equal(jobs.length,1)
    assert.equal(jobs[0].signal.aborted,true)
    assert.equal((await call('status')).running,false)
    assert.equal(p.stdout.listenerCount('data'),0)
    const next=await open()
    next.task(4)
    await tick()
    assert.equal(jobs.length,2)
    assert.equal(jobs[1].signal.aborted,false)
  })
}

for(const mode of ['recover','cancel','stop','exit']){
  test('pipe pressure bounds writes and drops actions '+mode,async t=>{
    const {open,call,request,jobs}=fixture(t)
    const p=await open(),write=p.stdin.write.bind(p.stdin)
    p.line({visible:true,barProtocol:1,stopProtocol:1})
    let writes=0
    p.stdin.write=chunk=>{writes++;write(chunk);return false}
    await call('open')
    for(let i=1;i<=2000;i++)p.task(i)
    await tick()
    assert.equal(jobs.length,0)
    assert.equal((await call('status')).busy,true)
    assert.equal((await request('hide')).status,503)
    assert.equal((await request('open')).status,500)
    assert.equal(writes,1)
    if(mode==='stop'){
      const stop=request('stop')
      if(process.platform==='win32')p.line({stopped:1})
      assert.equal((await stop).status,200)
      assert.equal(writes,2)
      assert.equal(p.sent.at(-1).stop,true)
    }
    if(mode==='cancel')p.line({cancel:true})
    if(mode==='exit')p.emit('exit',1)
    const next=mode==='exit'?await open():p
    p.stdin.write=write
    p.stdin.emit('drain')
    await tick()
    assert.equal((await call('status')).busy,false)
    assert.equal(p.sent.filter(x=>x.action).length,mode==='recover'?1:0)
    if(mode==='recover'){
      assert.equal(p.sent.at(-1).seq,2000)
      assert.equal(p.sent.at(-1).action,'answer')
      assert.match(p.sent.at(-1).message,/积压/)
    }
    next.task(2001)
    await tick()
    assert.equal(jobs.length,1)
    jobs[0].resolve()
    await tick()
    assert.equal(next.sent.at(-1).seq,2001)
  })
}

test('real stream backpressure drops a completed click and drains only the stop',async t=>{
  const {open,call,request,jobs}=fixture(t,'spawn',undefined,undefined,{highWaterMark:1})
  const p=await open()
  p.line({visible:true,barProtocol:1,stopProtocol:1})
  p.task(90)
  await tick()
  assert.equal(jobs.length,1)
  p.stdin.pause()
  await call('open')
  assert.equal(p.stdin.writableNeedDrain,true)
  jobs[0].resolve()
  await tick()
  assert.equal((await call('status')).busy,true)
  const stop=request('stop')
  for(let i=0;i<100;i++)p.task(100+i)
  assert.ok(p.stdin.writableLength<100)
  p.stdin.resume()
  await tick()
  assert.equal(p.sent.filter(x=>x.stop).length,1)
  assert.equal(p.sent.some(x=>x.action),false)
  if(process.platform==='win32')p.line({stopped:1})
  assert.equal((await stop).status,200)
  assert.equal(jobs.length,1)
  assert.equal((await call('status')).busy,false)
})

test('catalog is bounded and delivered once after a blocked pipe drains',async t=>{
  const gate=Promise.withResolvers()
  const {open,call}=fixture(t,'spawn',{listProviders:()=>['p'],listModels:()=>gate.promise})
  const p=await open(),write=p.stdin.write.bind(p.stdin)
  p.stdin.write=chunk=>{write(chunk);return false}
  await call('open')
  gate.resolve([{id:'x'.repeat(1025)},{id:'bad\tname'},...Array.from({length:10000},(_,i)=>({id:'模型'.repeat(20)+i}))])
  await tick()
  assert.equal(p.sent.some(x=>x.models),false)
  p.stdin.write=write
  p.stdin.emit('drain');p.stdin.emit('drain')
  const lists=p.sent.filter(x=>x.models)
  assert.equal(lists.length,1)
  assert.ok(lists[0].models.length>1&&lists[0].models.length<4096)
  assert.ok(lists[0].models[1].startsWith('p/模型'))
  assert.ok(Buffer.byteLength(JSON.stringify(lists[0]))<257*1024)
})

test('catalog advances past a stalled group and stops scheduling after cancellation',async t=>{
  t.mock.timers.enable({apis:['setTimeout']})
  const gate=Promise.withResolvers(),seen=[],base={provider:'p',model:'default'}
  const listProviders=()=>Array.from({length:25},(_,i)=>'p'+i)
  const listModels=id=>{
    seen.push(id)
    return id==='p8'?[{id:'working'}]:gate.promise
  }
  const cancel=new AbortController()
  const result=catalog({listProviders,listModels},base,cancel.signal)
  await tick()
  assert.equal(seen.length,8)
  t.mock.timers.tick(750)
  await tick()
  assert.equal(seen.length,16)
  cancel.abort()
  const published=await result
  assert.deepEqual(published.map(x=>x.model),['default','working'])
  gate.resolve([{id:'late'}])
  t.mock.timers.tick(5000)
  await tick()
  assert.equal(seen.length,16)
  assert.equal(published.length,2)
})

for(const phase of ['providers','models']){
  test('repeated reconnects bound unresponsive '+phase+' lookups and recover',async t=>{
    const pending=[],healthy=[]
    function stall(){
      const gate=Promise.withResolvers()
      pending.push(gate)
      return gate.promise
    }
    const {open}=fixture(t,'spawn',{
      listProviders:()=>phase==='providers'?stall():['slow','working'],
      listModels:id=>id==='slow'?stall():(healthy.push(id),[{id:'available'}])
    })
    for(let i=0;i<12;i++){
      const p=await open()
      if(i>1&&phase==='models')assert.ok(p.sent.at(-1).models.includes('working/available'))
      p.kill()
    }
    assert.equal(pending.length,2)
    if(phase==='models')assert.equal(healthy.length,12)
    pending[0].resolve([])
    await tick()
    const p=await open()
    assert.equal(pending.length,3)
    pending[1].resolve([])
    pending[2].resolve([])
    await tick()
    assert.equal(p.sent.filter(x=>x.models).length,1)
  })
}

for(const state of ['show','hide']){
  test('numbered '+state+' ignores expired, duplicate and unrelated acknowledgements',async t=>{
    t.mock.timers.enable({apis:['setTimeout']})
    const {open,request,call}=fixture(t)
    const p=await open(),target=state==='show'
    p.line({visible:!target,barProtocol:1})
    const first=request(state),old=p.sent.at(-1).barRequest
    assert.ok(Number.isSafeInteger(old))
    t.mock.timers.tick(4000)
    assert.equal((await first).status,503)
    let settled=false
    const retry=request(state).then(r=>{settled=true;return r})
    const current=p.sent.at(-1).barRequest
    assert.notEqual(current,old)
    for(const frame of [
      {visible:target,barRequest:old},{visible:target,barRequest:String(current)},
      {visible:!target,barRequest:current},{visible:target}
    ])p.line(frame)
    await tick()
    assert.equal(settled,false)
    await call('stop')
    assert.equal(p.sent.at(-1).stop,true)
    p.line({visible:target,barRequest:current})
    assert.equal((await retry).status,200)
    p.line({visible:!target})
    p.line({visible:target,barRequest:current})
    assert.equal((await call('status')).visible,!target)
  })
}

test('protocol announcement cannot strand an in-flight legacy request',async t=>{
  const {open,request}=fixture(t)
  const p=await open()
  const first=request('show')
  assert.equal(p.sent.at(-1).barRequest,undefined)
  p.line({visible:false,barProtocol:1})
  p.line({visible:true})
  assert.equal((await first).status,200)
  const next=request('hide'),barRequest=p.sent.at(-1).barRequest
  assert.ok(Number.isSafeInteger(barRequest))
  p.line({visible:false,barRequest})
  assert.equal((await next).status,200)
})

for(const mode of ['ack','timeout','exit','write-error']){
  test('native stop receipt '+mode,{skip:process.platform!=='win32'},async t=>{
    t.mock.timers.enable({apis:['setTimeout']})
    const {open,call,request,jobs}=fixture(t)
    const p=await open()
    p.line({visible:true,barProtocol:1,stopProtocol:1})
    p.line({nativeBusy:true})
    assert.equal((await call('status')).busy,true)
    p.task(7)
    await tick()
    if(mode==='write-error')p.stdin.write=()=>{throw Error('pipe failed')}
    const stop=request('stop')
    assert.equal(jobs[0].signal.aborted,true)
    jobs[0].resolve()
    if(mode==='write-error'){
      assert.equal((await stop).status,503)
      return
    }
    const duplicate=request('stop')
    p.line({stopped:'1'})
    p.line({stopped:2})
    p.line({nativeBusy:false})
    p.task(8)
    await tick()
    assert.equal((await call('status')).busy,true)
    assert.deepEqual(p.sent.filter(x=>x.stop),[{stop:true,stopRequest:1}])
    assert.equal(p.sent.some(x=>x.seq===7),false)
    if(mode==='exit')p.emit('exit',1)
    if(mode==='timeout')t.mock.timers.tick(3000)
    if(mode==='ack')p.line({stopped:1})
    for(const result of [stop,duplicate])assert.equal((await result).status,mode==='ack'?200:503)
    if(mode==='timeout'){
      assert.equal((await call('status')).busy,true)
      p.task(9)
      p.line({stopped:1})
    }
    const current=mode==='exit'?await open():p
    assert.equal((await call('status')).busy,false)
    current.line({visible:true,barProtocol:1,stopProtocol:1})
    const next=request('stop')
    p.line({stopped:1})
    current.task(10)
    assert.equal((await call('status')).busy,true)
    current.line({stopped:2})
    assert.equal((await next).status,200)
    current.task(11)
    await tick()
    assert.equal(jobs.length,2)
  })
}

test('failed visibility acknowledgement releases queue for retry',async t=>{
  t.mock.timers.enable({apis:['setTimeout']})
  const {open,request}=fixture(t)
  const p=await open()
  const show=request('show'),hide=request('hide')
  t.mock.timers.tick(4000)
  assert.equal((await show).status,503)
  assert.equal((await hide).status,503)
  const retry=request('show')
  p.line({visible:true})
  assert.equal((await retry).status,200)
  assert.deepEqual(p.sent.filter(x=>x.barState).map(x=>x.barState),['show','show'])
})
