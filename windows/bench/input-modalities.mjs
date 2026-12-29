// No host, device, credentials, network, image or audio files.
import assert from 'node:assert/strict'
import {catalog,plan} from '../../index.js'

const base={provider:'mock',model:'mock-with-audio'}
const requests=[]
const llm={
  listProviders:async()=>[base.provider],
  listModels:async()=>[{id:base.model,inputModalities:['text','image','audio']}],
  async *stream(request){
    requests.push(request)
    yield {type:'text-delta',text:'{"action":"answer",'}
    yield {type:'text-delta',text:'"message":"收到"}'}
  }
}
const [selected]=await catalog(llm,base)
assert.equal(selected.vision,true)
const attachments={async saveImages([img]){
  assert.equal(img.mediaType,'image/png')
  assert.equal(img.data.toString(),'fixture')
  return [{attachmentId:'fixture'}]
}}
const fixture={seq:4,task:'概括页面内容',last:'',steps:[],answerOnly:true,allowRecall:true,
  instructions:'简短',model:'mock/mock-with-audio',observation:{canWait:true},
  windows:[{id:0,title:'测试',active:true}],controls:[{id:0,kind:'Text',name:'示例',box:[0,0,10,10]}]}
let leaks=0
for(const mode of ['text','image','draft','unexpected-fields','unexpected-fields-image']){
  const image=mode.endsWith('image')
  const draft=mode==='draft'
  const data={...fixture}
  if(image)data.image=Buffer.from('fixture').toString('base64')
  if(draft)data.draftOnly=true
  // Test top-level native metadata can never be serialized as prompt text by accident.
  if(mode.startsWith('unexpected-'))Object.assign(data,{audio:'sentinel',pcm:[42],input_audio:{},captureId:'local-only'})
  const result=await plan(llm,selected,data,undefined,attachments)
  assert.equal(result.message,'收到')
  const request=requests.at(-1)
  const [system,user]=request.messages
  assert.deepEqual(system.content.map(p=>p.type),['text'])
  const parts=user.content.map(p=>p.type)
  assert.deepEqual(parts,image?['text','image']:['text'])
  const body=JSON.parse(user.content[0].text)
  const expected=draft?{task:fixture.task,controls:fixture.controls}:fixture
  const extra=Object.keys(body).filter(key=>!Object.hasOwn(expected,key))
  console.log('mode='+mode+' parts='+parts.join('+')+' unexpectedPromptFields='+extra.length)
  if(extra.length)leaks++
  else assert.deepEqual(body,expected)
}
assert.equal(requests.length,5)
assert.equal(leaks,0,'unexpected native input fields forwarded as text')
console.log('PASS 5 simulated model requests, 0 audio chunks, 0 unknown top-level fields, 0 network calls')
