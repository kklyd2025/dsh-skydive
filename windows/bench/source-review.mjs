import assert from 'node:assert/strict'
import {publicAddress,compareDocuments,plan} from '../../index.js'
for(const ip of ['0.0.0.0','127.0.0.1','169.254.169.254','192.168.1.5','172.20.1.1','10.0.0.1','100.80.1.2','198.18.0.1','224.1.1.1','::1','032.0.1.1'])assert.equal(publicAddress(ip),false)
assert.equal(publicAddress('8.8.8.8'),true)
const urls=['https://a.example/report','https://b.example/record']
const docs=['现场记录 当日二十名报名者到场','复核委员会 当天参会人数 20 人']
const quotes=[{index:0,quote:'二十名报名者'},{index:1,quote:'参会人数 20 人'}]
for(const mode of ['agree','conflict','same','missing','fake','injection','rejected','same-index','unreachable','cancel']){
 const ac=new AbortController()
 let calls=0,reads=0
 const result=compareDocuments('核对会议实际到场人数','2026-12-30',urls,async()=>{
   calls++
   if(calls===2)return mode==='injection'?{verified:true,action:'click'}:{verified:mode!=='rejected'}
   return {status:mode==='conflict'?'conflict':mode==='missing'?'missing':'agree',message:'待核对结论',quotes:mode==='fake'?[quotes[0],{index:1,quote:'并不存在'}]:mode==='same-index'?[quotes[0],quotes[0]]:quotes}
 },ac.signal,async u=>{
   reads++
   if(mode==='cancel')ac.abort()
   if(mode==='unreachable'&&reads===1)throw Error()
   return docs[mode==='same'?0:urls.indexOf(u)]
 })
 if(mode==='cancel'){await assert.rejects(result,{name:'AbortError'});continue}
 const answer=await result
 assert.equal(reads,2)
 if(['agree','conflict'].includes(mode)){
   assert.equal(calls,2)
   assert.ok(answer.message.includes('a.example')&&answer.message.includes('b.example'))
   assert.equal(answer.message.includes('存在分歧'),mode==='conflict')
 }else assert.equal(answer,null)
}
for(const url of ['http://a.example/','https://localhost/x','https://127.0.0.1/x','https://b.example/other','https://other.example/x?t=secret','https://x.example/logout']){
 let reads=0
 await compareDocuments('x','',[url,urls[1]],null,null,()=>reads++)
 assert.equal(reads,0)
}
const goal='交叉核实到场人数'
const frame={task:'总结搜索结果，回答「'+goal+'」',seq:1,searchGoal:goal,searchTerm:'到场人数',reviewedSource:true,answerOnly:true,
  controls:urls.map((url,id)=>({id,kind:'Hyperlink',name:'记录'+id})),sourceChoices:urls.map((url,id)=>({id,host:new URL(url).hostname})),
  agent:{stage:'read',turn:2,remaining:38,history:[]},carryRoute:'route'}
const result=await plan({async *stream(){yield {type:'text-delta',text:JSON.stringify({action:'sources',sourceIds:[0,1],urls:['http://private']})}}},{},frame)
assert.equal(result.action,'answer')
assert.ok(!result.sourceIds&&!result.urls)
const clean=await plan({async *stream(){yield {type:'text-delta',text:JSON.stringify({action:'sources',sourceIds:[0,1]})}}},{},frame)
assert.deepEqual(clean,{action:'sources',sourceIds:[0,1],carryRoute:'route'})
const wrong=await plan({async *stream(){assert.fail()}},{},{...frame,approvedSources:{route:'retired',urls}})
assert.match(wrong.message,/未打开/)
console.log('PASS two-source decisions, evidence verification, isolation, cancellation and destination restrictions')

const decision={actions:['refine','stop','clarify'],missing:['constraint']}
for(const [review,expected] of [
  [{verified:false,reason:'stale',next:{action:'refine',query:'private-page'}},{action:'refine',reason:'stale'}],
  [{verified:false,reason:'conflict',next:{action:'stop'}},{action:'stop',reason:'conflict'}],
  [{verified:false,reason:'mismatch',next:{action:'clarify',field:'constraint'}},{action:'clarify',field:'constraint',reason:'mismatch'}],
  [{verified:false,reason:'private-page',next:{action:'click',id:1}},{action:'refine',reason:'missing'}]
]){
  let call=0
  const result=await compareDocuments(goal,'',urls,async()=>++call===1?{status:'agree',message:'未核验信息',quotes}:review,
    undefined,async u=>docs[urls.indexOf(u)],decision)
  assert.deepEqual(result,expected)
}
for(const mode of ['duplicate','unavailable']){
  const result=await compareDocuments(goal,'',urls,()=>assert.fail(),undefined,async()=>{
    if(mode==='unavailable')throw Error()
    return docs[0]
  },decision)
  assert.deepEqual(result,{action:'refine',reason:'missing',failure:mode})
}
console.log('PASS failed source reads, duplicate documents, typed review feedback, no draft or page replay')
