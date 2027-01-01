import assert from 'node:assert/strict'
import {catalog,selectModel,plan} from '../../index.js'
const provider='mock'
let current={provider,model:'text'}
const ctx={agentDefaultModel:{currentSelection:()=>current}}
const rows=await catalog({listProviders:async()=>[provider],listModels:async()=>[
  {id:'text',inputModalities:['text']},{id:'pixel',inputModalities:['text','image']},
  {id:'unknown'},{id:'bad',inputModalities:'image'}
]},current)
const controls=Array.from({length:180},(_,id)=>({id,kind:id%2?'Text':'Button',name:'条目'+id,box:[1,2,30,40]}))
const data={seq:2,task:'检查当前进度',controls,steps:[],answerOnly:true,image:'AQID',
  agent:{id:'local',stage:'read',turn:2,remaining:38,history:[],appeared:[1,5,999],removed:2}}
let saves=0,requests=0,answer={action:'answer',message:'可见条目'}
const attachments={async saveImages(){saves++;return ['ref']}}
const service={async *stream({messages}){
  requests++
  const parts=messages[1].content
  const body=JSON.parse(parts[0].text)
  assert.equal(parts.length,current.model==='pixel'&&data.image?2:1)
  assert.deepEqual(body.controls[5],[5,'Text','条目5',[1,2,30,40]])
  assert.deepEqual(body.agent.appeared,[1,5])
  assert.equal(body.agent.removed,2)
  assert.ok(!parts[0].text.includes('AQID'))
  assert.ok(JSON.stringify(body.controls).length<JSON.stringify(controls).length)
  yield {type:'text-delta',text:JSON.stringify(answer)}
}}
const invoke=(overrides={})=>plan(service,selectModel(ctx,null,rows),{...data,...overrides},undefined,attachments)
for(const model of ['text','unknown','bad','pixel','text']){
  current={provider,model}
  const result=await invoke()
  assert.equal(result.message.includes('未发送截图'),model!=='pixel')
}
assert.equal(saves,1)
assert.match((await invoke({controls:[]})).message,/本机 OCR/)
assert.equal(requests,5)
answer={action:'click',box:[0,0,50,50]}
await assert.rejects(invoke({answerOnly:false}),/无效操作目标/)
answer={action:'drag',id:4,end:[10,20]}
await assert.rejects(invoke({answerOnly:false}),/无效操作目标/)
answer={action:'click',id:4}
assert.equal((await invoke({answerOnly:false})).id,4)
current={provider,model:'pixel'}
data.image=null
await invoke({answerOnly:false})
assert.equal(saves,1)
const bytes=x=>Buffer.byteLength(JSON.stringify(x))
console.log('PASS mock text, unknown, malformed, image, changed default, controls only, no blind coordinates or drag')
console.log('synthetic 180 controls only: bytes before='+bytes(controls)+' after='+bytes(controls.map(c=>[c.id,c.kind,c.name,c.box])))
