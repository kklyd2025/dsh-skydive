// Load only the pinned candidate JS in a private copy. No server, model or OS process.
import assert from 'node:assert/strict'
import {readFileSync,realpathSync} from 'node:fs'
import {createHash} from 'node:crypto'
import {join,resolve,relative} from 'node:path'
import {pathToFileURL} from 'node:url'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {setImmediate as tick} from 'node:timers/promises'

const dir=realpathSync(process.argv[2])
assert.match(relative(realpathSync(resolve('.scratch')),dir).replaceAll('\\','/'),/^cycle-[0-9a-f]{32}\/plugin$/)
const file=join(dir,'index.js')
assert.equal(createHash('sha256').update(readFileSync(file)).digest('hex'),'d188423f4d8d7773f8b569b18e87df370754cc83f0f1ea5cbd745941d868bc10')
const {connect}=await import(pathToFileURL(file))
let route,dispose,peer,prior,ticket,launches=0,bar=0,stop=0
const call=op=>route.resource(new Request('http://localhost'+route.path+'?op='+op+'&ticket='+ticket))
const status=async()=> (await call('status')).json()
function launch(path){
  assert.equal(path,join(dir,'Skydive.exe'))
  launches++
  const p=Object.assign(new EventEmitter(),{
    stdin:new PassThrough(),stdout:new PassThrough(),sent:[],
    line(v){this.stdout.write(JSON.stringify(v)+'\n')},
    kill(){this.emit('exit',1)}
  })
  p.stdin.on('data',data=>p.sent.push(JSON.parse(data)))
  peer=p
  return p
}
connect({effect:fn=>{dispose=fn()},webServer:{register:r=>{route=r;return ()=>{}}}}, {},launch)
try{
  ticket=(await status()).ticket
  for(let n=0;n<64;n++){
    let shown=false,stopped=false
    const show=call('show').then(r=>{shown=true;return r.status})
    const duplicate=call('show')
    const hide=call('hide')
    const p=peer
    assert.notEqual(p,prior)
    const ready=()=>p.line({visible:false,barProtocol:1,stopProtocol:1})
    if(n%2)ready();else p.emit('spawn')
    const first=call('stop').then(r=>{stopped=true;return r.status})
    const second=call('stop')
    assert.deepEqual(p.sent,[{stop:true,stopRequest:++stop}])
    if(prior){
      prior.line({stopped:stop})
      prior.line({visible:true,barProtocol:1,stopProtocol:1})
      prior.emit('close')
    }
    p.line({stopped:stop-1})
    await tick()
    assert.equal(stopped,false)
    assert.equal((await status()).running,false)
    assert.equal((await status()).busy,true)
    if(n%2)p.emit('spawn');else ready()
    await tick()
    const frames=()=>p.sent.filter(v=>v.barRequest)
    assert.deepEqual(frames(),[{barState:'show',barRequest:++bar}])
    prior?.line({visible:true,barRequest:bar})
    p.line({visible:true,barRequest:bar-1})
    p.line({visible:false,barRequest:bar})
    await tick()
    assert.equal(shown,false)
    assert.equal((await status()).visible,false)
    if(n%4===0){
      p.kill()
      assert.deepEqual(await Promise.all([show,first,duplicate.then(r=>r.status),second.then(r=>r.status),hide.then(r=>r.status)]),[503,503,503,503,503])
    }else{
      p.line({stopped:stop})
      assert.equal(await first,200)
      assert.equal((await second).status,200)
      p.line({visible:true,barRequest:bar})
      assert.equal(await show,200)
      assert.equal((await duplicate).status,200)
      await tick()
      assert.equal(frames().length,2)
      assert.deepEqual(frames()[1],{barState:'hide',barRequest:++bar})
      p.line({visible:false,barRequest:bar})
      assert.equal((await hide).status,200)
      assert.equal((await status()).busy,false)
      p.kill()
    }
    const state=await status()
    assert.deepEqual([state.running,state.visible,state.busy],[false,false,false])
    prior?.stdin.end();prior?.stdout.end()
    prior=p
  }
  assert.equal(launches,64)
  // Exercise the actual sidebar and route together. Hooks store state only.
  const {runInNewContext}=await import('node:vm')
  const client=readFileSync(join(dir,'client.js'))
  assert.equal(createHash('sha256').update(client).digest('hex'),'77203bbfe64bc594e12df3a7eebe570ffe20fa57f6c6bdad2a769782481883f3')
  let info,render,poll,release,delay=false,cursor=0,alerts=0
  const refs=[],effects=[],ops=[]
  const react={
    useRef:value=>refs[cursor++]??={current:value},
    useState:()=>[info,next=>{info=next}],
    useEffect:fn=>effects.push(fn),
    createElement:(tag,props)=>props
  }
  runInNewContext(client.toString(),{
    window:{alert:()=>alerts++,__ModuleLoader__:{load(mod){
      mod.factory(()=>react).apply({slots:{inject:(_,f)=>f(),register:(_,fn)=>{render=fn}}})
    }}},
    setInterval:fn=>{poll=fn;return 1},clearInterval:()=>{},
    fetch:async(url,init)=>{
      const req=new Request('http://localhost'+url,init)
      const op=new URL(req.url).searchParams.get('op')
      if(op!=='status')ops.push(op)
      const pending=route.resource(req)
      if(delay&&op==='status'){
        delay=false
        await new Promise(resolve=>release=resolve)
      }
      return pending
    }
  })
  const button=()=>{cursor=0;return render()}
  button()
  const unmount=effects.at(-1)()
  await tick()
  assert.equal(button().title,'打开 Skydive')
  const first=button()
  const click=first.onClick()
  await first.onClick()
  await tick()
  assert.equal(launches,65)
  peer.emit('spawn')
  peer.line({visible:false,barProtocol:1,stopProtocol:1})
  await tick()
  assert.deepEqual(peer.sent.filter(v=>v.barRequest),[{barState:'show',barRequest:++bar}])
  peer.line({visible:true,barRequest:bar})
  await click
  assert.equal(button().title,'隐藏 Skydive')
  delay=true
  const stale=poll()
  peer.line({nativeBusy:true})
  await button().onClick()
  assert.equal(button().title,'停止 Skydive')
  assert.deepEqual(ops,['show'])
  release()
  await stale
  assert.equal(button().title,'停止 Skydive')
  const stopping=button().onClick()
  await tick()
  assert.deepEqual(peer.sent.at(-1),{stop:true,stopRequest:++stop})
  peer.line({stopped:stop})
  await stopping
  assert.equal(button().title,'隐藏 Skydive')
  const hiding=button().onClick()
  await tick()
  assert.deepEqual(peer.sent.at(-1),{barState:'hide',barRequest:++bar})
  peer.line({visible:false,barRequest:bar})
  await hiding
  assert.equal(button().title,'打开 Skydive · 已就绪')
  assert.deepEqual(ops,['show','stop','hide'])
  // Use the shipped deadlines. No timer replacement or real IPC.
  peer.line({nativeBusy:true})
  const lostStop=call('stop')
  assert.deepEqual(peer.sent.at(-1),{stop:true,stopRequest:++stop})
  const lostShow=call('show')
  await tick()
  assert.deepEqual(peer.sent.at(-1),{barState:'show',barRequest:++bar})
  assert.equal((await lostStop).status,503)
  assert.equal((await status()).busy,true)
  const sent=peer.sent.length
  peer.line({seq:55,task:'test',controls:[]})
  peer.line({stopped:stop-1})
  await tick()
  assert.equal((await call('stop')).status,503)
  assert.equal(peer.sent.length,sent)
  assert.equal((await status()).busy,true)
  assert.equal((await lostShow).status,503)
  assert.equal((await status()).visible,false)
  const again=call('show')
  await tick()
  assert.deepEqual(peer.sent.at(-1),{barState:'show',barRequest:++bar})
  peer.line({visible:true,barRequest:bar-1})
  await tick()
  assert.equal((await status()).visible,false)
  peer.line({stopped:stop})
  assert.equal((await status()).busy,false)
  peer.line({visible:true,barRequest:bar})
  assert.equal((await again).status,200)
  const next=call('stop')
  assert.deepEqual(peer.sent.at(-1),{stop:true,stopRequest:++stop})
  peer.line({stopped:stop-1})
  await tick()
  assert.equal((await status()).busy,true)
  peer.line({stopped:stop})
  assert.equal((await next).status,200)
  assert.equal(peer.sent.some(frame=>frame.seq===55),false)
  console.log('PASS actual stop and show deadlines, unconfirmed stop blocks tasks, stale receipts ignored, fresh stop and show recover')
  peer.kill()
  await poll()
  assert.equal(button().title,'打开 Skydive')
  assert.equal(alerts,0)
  unmount()
  prior.stdin.end();prior.stdout.end()
  console.log('PASS packaged sidebar and plugin route, duplicate click, late poll, busy veto, stop, hide and exit, no browser or network')
}finally{
  dispose()
  peer?.stdin.end();peer?.stdout.end()
}
assert.equal((await call('show')).status,403)
assert.equal(launches,65)
console.log('PASS 64 mock helper lifecycles, 16 mid-request exits, 48 ordered toggles, stale receipts rejected, duplicate stops coalesced, native launches=0')
