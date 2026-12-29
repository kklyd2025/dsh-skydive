import {connect} from '../../index.js'
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import assert from 'node:assert/strict'

let route,dispose,child,result='',task
const llm={async *stream(request){
  task=JSON.parse(request.messages[1].content[0].text).task
  yield {type:'text-delta',text:'{"action":"answer","message":"中文管道测试通过"}'}
}}
connect({llm,effect:f=>dispose=f(),webServer:{register:r=>{route=r;return ()=>{}}}}, {}, path=>{
  child=spawn(path,['--fixture'],{windowsHide:true})
  child.stderr.setEncoding('utf8').on('data',chunk=>result+=chunk)
  return child
})
const url='http://localhost/dsh-skydive.json'
const {ticket}=await (await route.resource(new Request(url+'?op=status'))).json()
const response=await route.resource(new Request(url+'?op=open&ticket='+ticket))
assert.equal(response.status,200)
const timer=setTimeout(()=>child.kill(),7000)
const [code]=await once(child,'close')
clearTimeout(timer)
dispose()
assert.equal(code,0,result)
assert.equal(task,'合成测试')
assert.equal(result.trim(),'中文管道测试通过')
console.log('Host ↔ WPF UTF-8 round trip OK')
