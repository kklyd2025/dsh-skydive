import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {setTimeout as delay} from 'node:timers/promises'
import {pathToFileURL,fileURLToPath} from 'node:url'
import {resolve} from 'node:path'
import {mkdirSync} from 'node:fs'
const manual=process.argv.includes('--manual-dock')
const override=process.argv.slice(2).find(a=>a!=='--manual-dock')
const entry=override?pathToFileURL(resolve(override)):new URL('../../index.js',import.meta.url)
const {connect}=await import(entry)
let route,dispose,proc
connect({effect:fn=>dispose=fn(),webServer:{register:r=>{route=r;return ()=>{}}},llm:{}},
 {tray:true},(path,args,options)=>{
  console.log('testing',path)
  const env={...process.env,...options?.env}
  if(manual){
    env.LOCALAPPDATA=fileURLToPath(new URL('../../.scratch/manual-dock',import.meta.url))
    mkdirSync(env.LOCALAPPDATA,{recursive:true})
  }
  proc=spawn(path,args,{...options,env,stdio:['pipe','pipe','inherit']})
  return proc
 })
async function call(op,ticket=''){
 const url='http://localhost'+route.path+'?op='+op+'&ticket='+ticket
 const response=await route.resource(new Request(url))
 assert.equal(response.status,200)
 return response.json()
}
try{
 const {ticket}=await call('status')
 if(!manual){
   for(const op of ['show','show','hide','hide']){
     const state=await call(op,ticket)
     assert.equal(state.visible,op==='show')
     console.log('ack',op,state.visible)
   }
   const states=await Promise.all(['show','hide'].map(op=>call(op,ticket)))
   assert.deepEqual(states.map(s=>s.visible),[true,false])
 }
 for(const visible of [true,false,true,false]){
   await call('open',ticket)
   for(let i=0;i<300;i++){
     await delay(80)
     const state=await call('status')
     assert.ok(state.running,'window process exited')
     if(state.visible===visible)break
   }
   const state=await call('status')
   assert.equal(state.visible,visible)
   assert.ok(state.running)
   console.log('pid',proc.pid,'visible',state.visible,'busy',state.busy)
   if(manual&&visible){
     for(let i=0;i<240;i++){
       await delay(500)
       const live=await call('status')
       if(!live.running||!live.visible)break
     }
     break
   }
   await delay(350)
 }
}finally{dispose()}
