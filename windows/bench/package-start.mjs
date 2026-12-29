// Run only in the packager's private staging directory. No native launch,
// network requests, installed packages or user profiles are involved.
import assert from 'node:assert/strict'
import fs,{copyFileSync,linkSync,mkdirSync,readFileSync,renameSync,writeFileSync} from 'node:fs'
import {syncBuiltinESMExports} from 'node:module'
import {join,dirname,resolve} from 'node:path'
import {pathToFileURL} from 'node:url'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {setImmediate as tick} from 'node:timers/promises'

const staged=resolve(process.argv[2]), fixture=resolve(process.argv[3])
assert.equal(process.platform,'win32')
assert.equal(fixture,join(dirname(staged),'fixture'))
mkdirSync(fixture)
mkdirSync(join(fixture,'locale'))
const files=['voice-on-demand','Bar.xaml','client.js','cordis.patch.yml','Skydive.exe','icon.png','locale/en.json','locale/zh.json']
for(const name of ['package.json','index.js',...files])
  copyFileSync(join(staged,name),join(fixture,name))
const {connect}=await import(pathToFileURL(join(fixture,'index.js')))
let route,dispose,attempts=0,rejected=0
connect({effect:fn=>{dispose=fn()},webServer:{register:r=>{route=r;return ()=>{}}}}, {}, path=>{
  assert.equal(path,join(fixture,'Skydive.exe'))
  attempts++
  throw Error('mock-launch')
})
const call=(op,ticket='')=>route.resource(new Request('http://localhost'+route.path+'?op='+op+'&ticket='+ticket))
const ticket=(await (await call('status')).json()).ticket
async function check(reason){
  const before=attempts
  const response=await call('open',ticket)
  const message=await response.text()
  assert.equal(response.status,500)
  assert.equal(attempts-before,reason?0:1)
  if(reason){
    assert.ok(message.includes(reason)&&message.includes('重新安装')&&!message.includes(fixture),message)
    assert.equal((await call('stop',ticket)).status,200)
    assert.equal((await (await call('status')).json()).running,false)
    rejected++
  }else assert.equal(message,'mock-launch')
}
// Simulate a replacement during validation in this private process only.
// Keep the original alive so its file ID cannot be recycled. Even a copy
// with identical bytes requires a fresh cold-start check.
async function duringCheck(name){
  const file=join(fixture,name), legacy=name==='speech-root.txt'
  const original=fs.lstatSync
  let replaced=false
  try{
    fs.lstatSync=(path,...args)=>{
      if(!replaced&&path instanceof URL&&path.pathname.endsWith('/Skydive.exe')){
        replaced=true
        if(legacy)writeFileSync(file,'unused')
        else{
          renameSync(file,file+'.verified')
          copyFileSync(file+'.verified',file)
        }
      }
      return original(path,...args)
    }
    syncBuiltinESMExports()
    await check(name)
    assert.equal(replaced,true)
  }finally{
    fs.lstatSync=original
    syncBuiltinESMExports()
  }
  if(legacy)renameSync(file,file+'.late')
  await check()
}
try{
  await check()
  for(const name of ['package.json',...files]){
    const file=join(fixture,name)
    const original=readFileSync(file)
    renameSync(file,file+'.hold')
    await check(name)
    linkSync(file+'.hold',file)
    await check()
    renameSync(file,file+'.linked')
    writeFileSync(file,original.subarray(1))
    await check(name)
    const altered=Buffer.from(original)
    altered[altered.length-1]^=1
    writeFileSync(file,altered)
    await check(name)
    writeFileSync(file,original)
    await check()
  }
  const legacy=join(fixture,'speech-root.txt')
  writeFileSync(legacy,'unused')
  await check('speech-root.txt')
  renameSync(legacy,legacy+'.hold')
  await check()
  // A valid but stale manifest can have exactly the original byte count.
  const manifest=join(fixture,'package.json')
  const text=readFileSync(manifest,'utf8')
  const version=JSON.parse(text).version
  const stale=text.replace(version,'9'+version.slice(1))
  assert.notEqual(JSON.parse(stale).version,version)
  writeFileSync(manifest,stale)
  await check('package.json')
  const pkg=JSON.parse(text)
  const pretty=JSON.stringify(pkg,null,2)
  const limit=text+' '.repeat(65536-Buffer.byteLength(text))
  for(const formatted of [pretty,pretty.replaceAll('\n','\r\n'),JSON.stringify(pkg,null,'\t'),text+'\n',limit]){
    writeFileSync(manifest,formatted)
    await check()
  }
  for(const invalid of [
    limit+' ',pretty.replace('true','tr ue'),pretty.replace('Windows x64','Windows  x64'),
    pretty.replace('{','{"version":"0.8.34",'),pretty.replace('{','{"ver\\u0073ion":"0.8.34",'),
    pretty.replace('{','{"scripts":{},'),pretty.replace('{','{\u00a0')
  ]){
    assert.notEqual(invalid,pretty)
    writeFileSync(manifest,invalid)
    await check('package.json')
  }
  writeFileSync(manifest,text)
  for(const name of ['package.json','client.js','cordis.patch.yml','speech-root.txt'])await duringCheck(name)
  assert.equal(rejected,40)
  assert.equal(attempts,29)
  console.log('PASS Windows Plus cold start: 40 damaged or replaced layouts rejected, stop/status available, 29 valid mock launches including formatting changes and stable hard links, native launches=0')
}finally{dispose()}

// Exercise the packaged host, not the development host's legacy startup.
for(const order of ['spawn-first','ready-first','exit','timeout']){
  let peer,posted=false
  const timers=new Map(),timeout=globalThis.setTimeout,clear=globalThis.clearTimeout
  try{
    connect({effect:fn=>{dispose=fn()},webServer:{register:r=>{route=r;return ()=>{}}}}, {}, ()=>{
      peer=Object.assign(new EventEmitter(),{
        stdin:new PassThrough(),stdout:new PassThrough(),sent:[],
        line(data){this.stdout.write(JSON.stringify(data)+'\n')},
        kill(){this.stdin.end();this.stdout.end();this.emit('exit',1)}
      })
      peer.stdin.on('data',v=>peer.sent.push(JSON.parse(v)))
      return peer
    })
    const auth=(await (await call('status')).json()).ticket
    // Only intercept the helper watchdog during the synchronous launch.
    globalThis.setTimeout=(fn,ms,...args)=>{
      if(ms!==10000)return timeout(fn,ms,...args)
      const key={};timers.set(key,fn);return key
    }
    globalThis.clearTimeout=id=>{if(!timers.delete(id))clear(id)}
    const pending=call('show',auth).then(r=>{posted=true;return r})
    globalThis.setTimeout=timeout
    const ready=()=>peer.line({visible:false,barProtocol:1,stopProtocol:1})
    if(order==='ready-first')ready();else peer.emit('spawn')
    peer.line({visible:false})
    await tick()
    assert.equal((await (await call('status')).json()).running,false)
    assert.equal(posted,false)
    assert.equal(peer.sent.length,0)
    const stop=call('stop',auth)
    assert.deepEqual(peer.sent,[{stop:true,stopRequest:1}])
    peer.line({stopped:1})
    assert.equal((await stop).status,200)
    if(order==='exit'||order==='timeout'){
      if(order==='exit')peer.kill()
      else [...timers.values()][0]()
      assert.equal((await pending).status,503)
      assert.equal((await (await call('status')).json()).running,false)
    }else{
      if(order==='ready-first')peer.emit('spawn');else ready()
      await tick()
      const frame=peer.sent.find(v=>v.barState==='show')
      assert.ok(Number.isSafeInteger(frame?.barRequest))
      peer.line({visible:true})
      await tick()
      assert.equal(posted,false)
      peer.line({visible:true,barRequest:frame.barRequest})
      assert.equal((await pending).status,200)
    }
    assert.equal(timers.size,0)
    console.log('PASS packaged readiness '+order+' with stop before handshake')
  }finally{
    globalThis.setTimeout=timeout;globalThis.clearTimeout=clear
    dispose()
  }
}
