import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const agent={stage:'verify',turn:2,remaining:38,history:['switch:bound']}
const captured={agent,seq:1,task:'核对报表是否已经生成',controls:[],windows:[{id:0,title:'来源'},{id:1,title:'目标'}],
  observation:{canCheck:true,canWait:true,avoid:[]}}
async function decide(extra,replies,abortAt=0){
  const calls=[],controller=new AbortController()
  let uploads=0
  const service={async *stream({messages}){
    calls.push(messages)
    if(calls.length===abortAt)controller.abort()
    assert.ok(replies.length)
    yield {type:'text-delta',text:JSON.stringify(replies.shift())}
  }}
  const result=await plan(service,{vision:true},{...captured,...extra},controller.signal,
    {saveImages:async()=>{uploads++;return ['attachment-reference']}})
  return {calls,uploads,result}
}
const visual={visualReview:true,image:'AQ=='}
const proof={action:'answer',outcome:'done',message:'未核实结论',evidence:'报表已生成',evidenceBox:[100,200,800,300]}
const verifier={visible:true,quote:proof.evidence}
const ok=await decide(visual,[proof,verifier])
assert.equal(ok.result.visualProof,true)
assert.equal(ok.uploads,1)
assert.equal(ok.calls.length,2)
assert.doesNotMatch(JSON.stringify(ok.calls[1]),/报表已生成|未核实结论/)
assert.match(ok.result.message,/报表已生成/)
for(const second of [{visible:false},{visible:true,quote:'报表生成中'},{...verifier,action:'click'}]){
  const {result}=await decide(visual,[proof,second])
  assert.equal(result.action,'answer')
  assert.equal(result.visualProof,undefined)
  assert.doesNotMatch(result.message,/未核实结论/)
}
for(const change of [{evidenceBox:[2,0,1,0]},{evidenceId:7},{evidenceBox:[0,0,1001,999]}]){
  const {result,calls}=await decide(visual,[{...proof,...change}])
  assert.equal(calls.length,1)
  assert.equal(result.visualProof,undefined)
}
await assert.rejects(decide(visual,[proof,verifier],2),e=>e.name==='AbortError')
const fallback=await decide({...visual,visualReview:false},[proof,proof])
assert.equal(fallback.result.visualProof,undefined)
console.log('PASS two independent readings, single attachment, disagreement, invalid boxes, stop, no visual monitoring')
const route='01234567-aaaa-bbbb-cccc-012345678910'
const carry={canCarry:true,carryRoute:route,controls:[{id:7,kind:'Text',name:'总额 256'}]}
const sw={action:'switch',window:1,carryId:7}
const chosen=await decide(carry,[sw])
assert.equal(chosen.result.carryId,7)
assert.equal(chosen.result.carryRoute,route)
for(const [source,key,enabled,allowed] of [[0,route,true,true],[0,'other',true,false],[8,route,true,false],[0,route,false,false]]){
  const {calls}=await decide({...carry,canCarry:enabled,agent:{...agent,excerpt:{source,routeKey:key,value:'上一页内容'}}},[{action:'wait'}])
  assert.equal(JSON.stringify(calls).includes('上一页内容'),allowed)
  assert.ok(!JSON.stringify(calls).includes(route))
}
assert.equal((await decide({...carry,controls:[{id:7,kind:'Edit',name:'内容'}]},[sw])).result.action,'answer')
console.log('PASS explicit text excerpt, model isolation, revoked window, no edit values, route key kept local')

const first={agent:{...agent,managed:true,history:[],stage:'observe'}}
const unsupported={action:'answer',message:'完成了'}
assert.match((await decide(first,[unsupported,unsupported])).result.message,/证据/)
const status={...unsupported,outcome:'done',evidence:'已归档',evidenceId:3}
for(const kind of ['Button','Hyperlink','MenuItem','Text']){
  const {result}=await decide({...first,controls:[{id:3,name:'已归档',kind}]},[status,status])
  assert.match(result.message,kind==='Text'?/当前可见「已归档」/:/证据/)
}
assert.match((await decide(first,[{...unsupported,outcome:'blocked',message:'找不到文件'}])).result.message,/未完成/)
console.log('PASS managed first observation, explicit blocked state and visible evidence')
const original={...captured,...first,controls:[{id:3,name:'下一页',kind:'Button'}]}
for(const invalid of ['private-rejected','',JSON.stringify({action:'click',id:3,expect:'下一页'}),JSON.stringify({action:'click',id:9})]){
  const requests=[]
  const service={async *stream(request){
    requests.push(request)
    yield {type:'text-delta',text:requests.length===1?invalid:'{"action":"click","id":3}'}
  }}
  const r=await plan(service,{},original)
  assert.equal(r.id,3)
  assert.equal(requests.length,2)
  assert.doesNotMatch(JSON.stringify(requests[1]),/private-rejected/)
  assert.deepEqual(requests[1].messages[1],requests[0].messages[1])
}
let tries=0
await assert.rejects(plan({async *stream(){tries++;yield {type:'text-delta',text:'bad'}}},{},original),e=>e.plannerFormat==='invalid-json')
assert.equal(tries,2)
tries=0
await assert.rejects(plan({async *stream(){tries++;yield {type:'finish',reason:{kind:'error',failure:{code:'AUTH'}}}}},{},original),/AUTH/)
assert.equal(tries,1)
console.log('PASS no-dispatch correction limited to one, no rejected text or auth retry')
const compare={...carry,agent:{...agent,managed:true,excerpt:{source:0,routeKey:route,value:'之前 50'}},task:'两个数相差多少'}
const verified={action:'answer',message:'相差206',outcome:'done',evidenceId:7,evidence:'总额 256'}
const wrong={...verified,evidence:'之前 50 总额 256'}
const comparison=await decide(compare,[wrong,verified])
assert.equal(comparison.calls.length,2)
assert.equal(comparison.result.message,'此前确认「之前 50」\n当前可见「总额 256」\n相差206')
assert.doesNotMatch((await decide({...compare,carryRoute:'new'},[verified])).result.message,/之前 50/)
console.log('PASS independent historical and current citations with invalid combined evidence rejected')
const mapped={...original,windows:[{id:1,active:true}],agent:{...first.agent,history:['focus:verified'],sources:[1],references:[3],canReobserve:true}}
for(const [source,ref,want] of [[1,3,3],[1,55,-1],[0,3,-1]]){
  const {calls}=await decide({...mapped,windows:[{id:0,active:false},...mapped.windows],agent:{...mapped.agent,sources:[source],references:[ref]}},[{action:'wait'}])
  assert.deepEqual(JSON.parse(calls[0][1].content[0].text).agent.references,[want])
}
const invalidTarget={action:'click',id:51}
const stale=await decide(mapped,[invalidTarget])
assert.equal(stale.calls.length,1)
assert.deepEqual(stale.result,{action:'reobserve'})
const afterRefresh=await decide({...mapped,agent:{...mapped.agent,canReobserve:false}},[invalidTarget,{action:'wait'}])
assert.equal(afterRefresh.result.action,'wait')
console.log('PASS current frame reference mapping, stale id re-observation and exhaustion')
const memoryFrame={...carry,agent:{...agent,managed:true}}
const missingCarry=await decide(memoryFrame,[{action:'switch',window:1},{carryId:7}])
assert.equal(missingCarry.result.carryId,7)
const notes=[{source:0,value:'报价 20',routeKey:route},{source:1,value:'报价 40',routeKey:route},{source:1,value:'秘密',routeKey:'old'}]
const notesCheck=await decide({...carry,agent:{...memoryFrame.agent,excerpts:notes}},[{action:'wait'}])
const message=notesCheck.calls[0][1].content[0].text
assert.equal(JSON.parse(message).agent.excerpts.length,2)
assert.ok(!message.includes('秘密')&&!message.includes(route))
console.log('PASS omitted carry recovery and multiple independently bound excerpts')
