import {plan} from '../../index.js'
import assert from 'node:assert/strict'
const agent={stage:'read',turn:1,remaining:39,history:[]}
for(const [goal,field,quote] of [['附近展览','location','西区美术馆周末有版画展'],['去图书馆怎么走','origin','南馆在松林路'],['下一场讲座','date','周五上午有公开课'],['适合我的课程','constraint','入门课免费']]){
  const frame={agent,task:goal,searchGoal:goal,lookupBinding:'objective',searchTerm:goal,
    controls:[{id:4,kind:'Text',name:quote},{id:6,kind:'Hyperlink',name:'不可信链接'}],
    evidenceField:field,answerOnly:true,allowRecall:true,reviewedSource:true,canRefine:true}
  const message=quote+'。是否符合你的要求尚未确定。'
  const part={action:'partial',field,message}
  const judged={verdict:'supported',resolution:'partial',id:4,quote}
  async function run(data,...script){
    const calls=[]
    const result=await plan({async *stream({messages}){
      const raw=messages[1].content[0].text
      const body=raw===goal?{}:JSON.parse(raw)
      calls.push(body)
      if(calls.length===1)assert.equal(body.decision.actions.includes('partial'),!!data.evidenceField)
      if(body.candidate)assert.deepEqual(body.rows,[[4,quote]])
      assert.ok(script.length)
      yield {type:'text-delta',text:JSON.stringify(script.shift())}
    }},{},data)
    assert.equal(script.length,0)
    assert.ok(!result.copyable&&!result.verifiedSnapshot&&!result.lookupQuery)
    return result
  }
  const unsolicited=await run({...frame,evidenceField:null},part,{gap:'conflict',required:'矛盾未核实'},{route:'stop'})
  assert.ok(!unsolicited.verifiedPartial&&!unsolicited.missingField&&!unsolicited.message.includes(quote))
  for(const reply of [await run(frame,part,judged),
    await run(frame,{action:'clarify',field},{partialAnswer:message},judged)]){
    assert.deepEqual(reply,{action:'answer',message,verifiedPartial:true,missingField:field})
  }
  for(const bad of [{...judged,quote:'查不到'},{...judged,id:6,quote:'不可信链接'},{...judged,action:'click'},{...judged,resolution:'resolved'},{}]){
    const reply=await run(frame,part,bad)
    assert.ok(!reply.verifiedPartial&&!reply.missingField&&!reply.message.includes(quote))
  }
  for(const bad of [{...part,field:'application'},{...part,id:4},{...part,lookupQuery:'其他'}])
    assert.ok(!(await run(frame,bad)).verifiedPartial)
}
console.log('PASS verified partial results, optional followups, isolated text evidence, invalid proofs and no transitions to actions')
