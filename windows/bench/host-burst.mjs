// One in-memory helper. No filesystem data, service, model or desktop.
import assert from 'node:assert/strict'
import {EventEmitter,getEventListeners} from 'node:events'
import {PassThrough} from 'node:stream'
import {setImmediate as tick} from 'node:timers/promises'
import {connect} from '../../index.js'

let close,route,started=0,finished=0,aborted=0,answers=0,expected,latest
const peer=Object.assign(new EventEmitter(),{
  stdin:new PassThrough(),stdout:new PassThrough(),
  kill(){this.stdin.end();this.stdout.end();this.emit('exit',0)}
})
peer.stdin.on('data',line=>{
  const reply=JSON.parse(line)
  if(reply.models)return
  assert.equal(reply.seq,expected)
  assert.equal(reply.action,'answer')
  assert.equal(reply.message,'ok')
  answers++
})
const llm={
  async *stream({messages,signal}){
    latest=signal
    started++
    const {seq}=JSON.parse(messages[1].content[0].text)
    assert.equal(seq,expected)
    try{
      if(seq%3===0){
        for(let i=0;i<128;i++)yield {type:'metadata'}
      }
      yield {type:'text-delta',text:'{"action":"answer","message":"ok"}'}
    }finally{
      if(signal.aborted)aborted++
      finished++
    }
  }
}
connect({llm,effect:fn=>close=fn(),webServer:{register:r=>{route=r;return ()=>{}}}}, {},()=>{
  queueMicrotask(()=>peer.emit('spawn'))
  return peer
})
const url='http://localhost'+route.path+'?op='
const request=op=>route.resource(new Request(url+op))
const {ticket}=await (await request('status')).json()
try{
  assert.equal((await request('open&ticket='+ticket)).status,200)
  await tick()
  const listeners=()=>[peer.stdin.listenerCount('drain'),peer.stdout.listenerCount('data'),peer.listenerCount('exit')]
  const original=listeners()
  for(let round=1;round<=6000;round++){
    expected=round*32
    const cancel=round%3===1
    let batch=''
    for(let i=expected-31;i<=expected;i++)batch+=JSON.stringify({seq:i,task:'核对当前页面',controls:[]})+'\n'
    peer.stdout.write(batch+(cancel?'{"cancel":true}\n':''))
    await tick()
    if(round%3===0){
      peer.stdout.write('{"cancel":true}\n')
      await tick()
    }
    if(latest)assert.equal(getEventListeners(latest,'abort').length,0)
    if(round%1200===0){
      assert.deepEqual(listeners(),original)
      assert.equal(started,round*2/3)
      assert.equal(finished,started)
      assert.equal(aborted,round/3)
      assert.equal(answers,round/3)
      assert.equal((await (await request('status')).json()).busy,false)
      assert.equal(peer.stdin.writableLength+peer.stdout.readableLength,0)
      global.gc?.()
      const {heapUsed,external,rss}=process.memoryUsage()
      console.log(JSON.stringify({round,frames:expected,started,finished,aborted,answers,heapUsed,external,rss,gc:!!global.gc}))
    }
  }
}finally{close()}
assert.equal(peer.stdout.listenerCount('data'),0)
console.log('PASS host burst, no stale replies or outstanding simulated calls')
