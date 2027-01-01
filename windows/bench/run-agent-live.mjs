import {createRequire} from 'node:module'
import fs from 'node:fs'
import {resolve} from 'node:path'
import {spawn} from 'node:child_process'
import {setTimeout as wait} from 'node:timers/promises'
const id=process.argv[2]
if(!/^agent-[a-z0-9-]+$/.test(id))throw Error('run name')
const d=process.env.USERPROFILE+'/.dsh/profiles/desktop/'
const yaml=createRequire(d+'package.json')('js-yaml')
const c=yaml.load(fs.readFileSync(d+'cordis.patch.yml','utf8'))
const {provider,model}=c.find(x=>x.id==='agent-default-model').config
const p=c.find(x=>x.id==='llm-pi-ai').config.providers[provider]
if(!/^[A-Z_0-9]+$/.test(p.apiKeyEnv))throw Error('expected credential reference')
const providerConfig={apiKeyEnv:p.apiKeyEnv}
if(p.baseURL){
 const url=new URL(p.baseURL)
 if(url.protocol!=='https:'||url.username||url.password||url.search||url.hash)throw Error('invalid endpoint')
 const selected=p.models?.find(x=>x.id===model)
 if(!selected)throw Error('desktop selection unavailable')
 const {name,contextWindow,maxTokens,input}=selected
 Object.assign(providerConfig,{api:p.api,baseURL:p.baseURL,models:[{id:model,name,contextWindow,maxTokens,input}]})
 if(p.headers?.['x-opencode-session'])providerConfig.headers={'x-opencode-session':'skydive-isolated-test'}
}else if(Object.keys(p).some(k=>k!=='apiKeyEnv'))throw Error('unsupported desktop overrides')
const patch=resolve('.scratch',id+'.yml'),report=resolve('test-output',id+'.log')
fs.writeFileSync(report,'',{flag:'wx'})
fs.writeFileSync(patch,yaml.dump([
 {id:'agent-default-model',config:{provider,model}},
 {id:'llm-pi-ai',config:{providers:{[provider]:providerConfig}}},
 {insert:[{id:'skydive-agent-test',name:resolve('windows/bench/agent-live.mjs').replaceAll('\\','/')}]}
]),{flag:'wx'})
const app=process.env.LOCALAPPDATA+'/Programs/DeepSeek Harness'
const child=spawn(app+'/DeepSeek Harness.exe',['--expose-internals',app+'/resources/app.asar/dsh/node_modules/@deepseek-ai/dsh-desktop-host/lib/cli.js','web','--patch',patch,'--no-open','--host','127.0.0.1','--port','0'],{windowsHide:true,stdio:'ignore',env:{...process.env,ELECTRON_RUN_AS_NODE:'1',SKYDIVE_ENTRY:resolve('index.js'),SKYDIVE_REPORT:report}})
try{
 for(let i=0;i<360&&child.exitCode===null;i++){
   await wait(1000)
   if(fs.readFileSync(report,'utf8').includes('DONE'))break
   if(i===25&&!fs.statSync(report).size)break
 }
 const result=fs.readFileSync(report,'utf8')
 console.log(result||'boot failed '+child.exitCode)
 if(!result.includes('RESULT 9/9')||!result.includes('DONE')||/FAIL|ERROR/.test(result))process.exitCode=1
}finally{if(child.exitCode===null)child.kill();fs.unlinkSync(patch)}
