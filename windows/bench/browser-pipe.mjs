import assert from 'node:assert/strict'
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {readFileSync} from 'node:fs'
import {resolve} from 'node:path'
import {connect} from '../../index.js'
for(const mode of ['baseline','legacy','isolated']){
  process.env.DSH_SKYDIVE_HANDOFF_REPORT=resolve('test-output','skydive-handoff-probe-'+mode+'-'+process.pid+'.log')
  let proc,dispose,killRequested=false,received=false,invalid=false
  const ctx={effect:fn=>dispose=fn(),webServer:{register:()=>()=>{}},
    agentDefaultModel:{currentSelection:()=>({provider:'mock',model:'fixture'})},
    llm:{listProviders:async()=>[],listModels:async()=>[]}}
  connect(ctx,{tray:true},()=>{
    proc=spawn(resolve('.scratch/browser-pipe-probe.exe'),[mode],{windowsHide:true,stdio:['pipe','pipe','ignore']})
    const kill=proc.kill.bind(proc)
    proc.kill=(...args)=>{if(!received)killRequested=true;return kill(...args)}
    proc.stdout.on('data',chunk=>{invalid||=chunk.includes(255);received||=chunk.toString().includes('"visible":true')})
    return proc
  })
  const timer=setTimeout(()=>proc.kill(),5000)
  try{
    const [code,signal]=await once(proc,'exit')
    console.log({mode,code,signal,killRequested,invalid,received})
    const report=readFileSync(process.env.DSH_SKYDIVE_HANDOFF_REPORT+'.host.log','utf8')
    if(mode==='legacy'){assert.match(report,/terminate-invalid-utf8/);assert.equal(invalid,true);assert.equal(killRequested,true)}
    if(mode==='isolated'){
      assert.equal(killRequested,false)
      assert.equal(invalid,false)
      assert.doesNotMatch(report,/terminate-invalid-utf8/)
      assert.equal(received,true)
      assert.equal(code,0)
    }
  }finally{clearTimeout(timer);dispose()}
}
