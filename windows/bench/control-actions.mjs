// No desktop or model. Compare the JS protocol to the managed memory transport.
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {validate,plan} from '../../index.js'

const data={controlActions:1,task:'调整当前应用',steps:[],controls:
  ['Edit','CheckBox','TreeItem','RadioButton','Slider','Pane','OCR'].map((kind,id)=>({kind,id,name:kind}))}
const keys=readFileSync(process.argv[2],'utf8').split(/\r?\n/).filter(x=>x.startsWith('keyPlan=')).map(x=>x.slice(8))
assert.equal(new Set(keys).size,36)
const proposals=[
  ['focus',0],['expand',2],['collapse',2],['check',1],['uncheck',1],['select',3],
  ['append',0,' \n原样'],['prepend',0,'前置 '],['range',4,'29%'],
  ...['top','bottom','left','right'].map(dir=>['scroll',5,dir]),
  ...keys.map(key=>['key',0,key])
]
const legacy='enter tab escape left right up down backspace'.split(' ')
let calls=0
for(const [action,id,text] of proposals){
  const proposal={action,id,text}
  const provider={async *stream(request){
    calls++
    const policy=request.messages[0].content[0].text
    assert.ok(policy.includes('append')&&policy.includes('collapse'))
    if(action==='key')assert.ok(policy.includes(text))
    yield {type:'text-delta',text:JSON.stringify(proposal)}
  }}
  const approved=await plan(provider,{provider:'test',model:'mock'},data)
  assert.equal(approved.action,action)
  assert.equal(approved.id,id)
  if(text)assert.equal(approved.text,text)
  if(action==='key'&&legacy.includes(text))continue
  for(const condition of [{controlActions:0},{answerOnly:true},{draftOnly:true}])
    assert.throws(()=>validate(proposal,{...data,...condition}))
  for(const extra of [{id:6},{id:82},{box:[0,0,20,30]},{end:[5,10]},{window:0}])
    assert.throws(()=>validate({...proposal,...extra},data))
}
for(const [action,id,text] of [
  ['range',4,'101%'],['range',4,'0.5%'],['range',0,'70%'],['append',1,'写入'],['prepend',0,''],
  ['append',0,'\u202e注入'],['check',0],['select',1],['focus',0,'payload'],['key',0,'win+r'],
  ['key',0,'ctrl+v'],['scroll',5,'diagonal'],['shell',0,'cmd'],['key',0,'ctrl+f\nenter']
])assert.throws(()=>validate({action,id,text},data))
const mock={async *stream(){yield {type:'text-delta',text:'{"action":"check","id":1}'}}}
assert.equal((await plan(mock,{}, {...data,answerOnly:true})).action,'answer')
assert.equal((await plan(mock,{}, {...data,task:'指出未命名的位置'})).action,'point')
console.log('PASS mocked plans='+calls+' keys='+keys.length+' restricted targets, legacy clients, read-only and mark-only safeguards')
