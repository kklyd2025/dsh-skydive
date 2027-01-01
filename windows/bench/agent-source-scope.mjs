import {readFileSync} from 'node:fs'
import assert from 'node:assert/strict'
// Exercise the real agent transition, substituting only the HTTPS transport.
const url=new URL('../../index.js',import.meta.url)
const src=readFileSync(url,'utf8').replaceAll('import.meta.url',JSON.stringify(url.href))
  .replace('async function publicDocument(raw,signal){','async function publicDocument(raw,signal){if(raw.includes("missing.example"))throw Error("unavailable");return "独立来源资料"+raw;')
assert.ok(src.includes('return "独立来源资料"'))
const {plan}=await import('data:text/javascript;base64,'+Buffer.from(src).toString('base64'))
const task='查看周边展览'
const batch={publicLookup:true,route:'same',urls:['https://alpha.example/a','https://beta.example/b']}
const base={task,searchGoal:task,searchTerm:'展览',reviewedSource:true,lookupBinding:'objective',canRefine:true,
 answerOnly:true,allowRecall:true,environmentSource:'denied',evidenceField:'location',carryRoute:'same',approvedSources:batch,
 controls:[{id:8,kind:'Text',name:'适用范围 北区'},{id:9,kind:'Text',name:'山水展 开放至18点'}],
 agent:{stage:'read',turn:2,remaining:38,history:[]}}
const missing={status:'missing',reason:'missing',next:{action:'clarify',field:'location'}}
const checked={resolution:'resolved',verdict:'supported',id:9,quote:'山水展 开放至18点',fieldId:8,value:'北区'}
async function run(frame,script){
 const events=[]
 const result=await plan({reviewEvent:s=>events.push(s),async *stream({messages}){
  const raw=messages[1].content[0].text
  if(events.includes('source-draft')&&!events.includes('source-scope-review')){
    const body=JSON.parse(raw)
    if(frame.approvedSources.publicLookup)assert.deepEqual(body.decision.pageContext.rows,[[8,'适用范围 北区'],[9,'山水展 开放至18点']])
    else assert.equal(body.decision.pageContext,undefined)
  }
  if(events.includes('source-scope-review'))assert.doesNotMatch(raw,/独立来源资料|alpha\.example/)
  if(events.includes('scope-discovery'))assert.doesNotMatch(raw,/北区|周边展览|山水展/)
  assert.ok(script.length)
  yield {type:'text-delta',text:JSON.stringify(script.shift())}
 }},{},frame)
 assert.equal(script.length,0)
 return result
}
const candidate={message:'根据页面，北区山水展开放至18点'}
assert.deepEqual(await run({...base,approvedSources:{...batch,hasAlternatives:true},canRecoverSource:true},[missing]),{action:'sourcesUnavailable'})
const answer=await run(base,[missing,candidate,checked])
assert.ok(answer.verifiedSnapshot&&answer.message.includes('北区'))
assert.ok(!answer.sourceOrdinal&&!answer.missingField)
const fake=await run(base,[missing,candidate,{...checked,fieldId:99}])
assert.ok(!fake.copyable&&!fake.verifiedSnapshot)
const partial=await run(base,[missing,{partialAnswer:'山水展开放至18点，范围未确定。'},
 {resolution:'partial',verdict:'supported',id:9,quote:'山水展 开放至18点'}])
assert.ok(partial.verifiedPartial&&!partial.copyable)
const gap={gap:'missing',required:'适用区域'}
const alternative=await run(base,[missing,gap,{query:'exhibitions'},{public:true,equivalent:true}])
assert.ok(alternative.equivalentTopic&&alternative.isolatedRewrite)
assert.equal((await run({...base,attemptedMethods:['alternative']},[missing,gap])).missingField,undefined)
assert.equal((await run({...base,approvedSources:{...batch,publicLookup:false}},[missing])).missingField,undefined)
assert.ok(!(await run({...base,approvedSources:{...batch,route:'changed'}},[])).verifiedSnapshot)
console.log('PASS public batch to verified page scope, bad binding, partial, isolated retry, exhaustion, private batch and retired route')
for(const bad of [{},{gap:'missing',required:'仅为猜测',userOnly:true,extra:1},{gap:'conflict',userOnly:true,required:'冲突'}]){
 const answer=await run(base,[missing,bad])
 assert.ok(!answer.missingField&&!answer.copyable&&!answer.lookupQuery)
}
const personal=await run(base,[missing,{gap:'missing',required:'用户指定区域',userOnly:true}])
assert.equal(personal.missingField,'location')
console.log('PASS private prerequisite requires independent attestation, no clarification on invalid audit')

const openFrame={...base,approvedSources:{...batch,openOnly:true,urls:batch.urls.slice(1)}}
assert.deepEqual(await run(openFrame,[]),{action:'presentLink',publicText:'独立来源资料'+batch.urls[1]})
for(const change of [{publicLookup:false},{route:'expired'},{urls:batch.urls},{urls:['https://127.0.0.1/']}])
 assert.equal((await run({...base,approvedSources:{...openFrame.approvedSources,...change}},[])).action,'answer')
console.log('PASS explicit display preflight, no completion inference, route and public URL limits')

const unavailable={...batch,urls:['https://missing.example/path']}
assert.deepEqual(await run({...base,approvedSources:{...unavailable,openOnly:true}},[]),{action:'linkUnavailable'})
assert.deepEqual(await run({...base,approvedSources:unavailable,canRecoverSource:true},[]),{action:'sourcesUnavailable'})
for(const previous of ['openLink:bound','sources:unconfirmed','openLink:unconfirmed']){
 const frame={...base,approvedSources:undefined,publicLookup:true,canOpenLink:true,
   controls:[{id:12,kind:'Hyperlink',name:'另一份原始记录'}],sourceChoices:[{id:12,host:'site-0'}],
   agent:{stage:'read',turn:3,remaining:37,history:[previous]}}
 const out=await plan({async *stream({messages}){
   const input=JSON.parse(messages[1].content[0].text)
   assert.equal(input.execution.previous,previous)
   assert.equal(input.execution.goal,task)
   assert.ok(!JSON.stringify(input).includes('missing.example'))
   yield {type:'text-delta',text:JSON.stringify({action:'sources',sourceIds:[12]})}
 }},{},frame)
 assert.deepEqual(out,{action:'sources',sourceIds:[12],carryRoute:'same'})
}
console.log('PASS feedback to next tool choice with original goal, no stale page or URL')
const frozenFrame={...base,controls:[],agent:{...base.agent,history:['openLink:dispatched','openLink:unconfirmed']},
 approvedSources:{...batch,urls:batch.urls.slice(0,1),publicExcerpt:'公开通知：当日正常开放至18时。'}}
let calls=0
const frozenResult=await plan({async *stream({messages}){
 assert.ok(!JSON.stringify(messages).includes('独立来源资料'))
 assert.ok(JSON.stringify(messages).includes('当日正常开放至18时'))
 yield {type:'text-delta',text:JSON.stringify(++calls===1?{message:'当日开放至18时',quote:'当日正常开放至18时'}:{verified:true})}
}},{},frozenFrame)
assert.equal(calls,2)
assert.ok(frozenResult.verifiedSnapshot&&!frozenResult.copyable)
assert.equal((await run({...frozenFrame,controls:base.controls},[])).verifiedSnapshot,undefined)
assert.equal((await run({...frozenFrame,agent:base.agent},[])).verifiedSnapshot,undefined)
console.log('PASS unconfirmed action fallback uses only saved public text and cannot authorize another action')
const bound={...frozenFrame,approvedSources:{...frozenFrame.approvedSources,boundOriginal:true},
 agent:{...base.agent,history:['openLink:dispatched','openLink:bound']}}
for(const [frame,ok] of [[bound,true],[{...bound,agent:frozenFrame.agent},false],[{...bound,approvedSources:frozenFrame.approvedSources},false],
 [{...bound,controls:base.controls},false],[{...bound,carryRoute:'different'},false]]){
 let n=0
 const reply=await plan({async *stream({messages}){
  assert.ok(ok)
  assert.ok(JSON.stringify(messages).includes('当日正常开放至18时'))
  assert.doesNotMatch(JSON.stringify(messages),/独立来源资料|山水展/)
  yield {type:'text-delta',text:JSON.stringify(++n===1?{message:'18时闭馆',quote:'当日正常开放至18时'}:{verified:true})}
 }},{},frame)
 assert.equal(n,ok?2:0)
 assert.equal(!!reply.verifiedSnapshot,ok)
 assert.ok(!reply.copyable)
}
console.log('PASS bound document uses preflight excerpt only, rejects stale route, mixed rows and conflicting receipt')
