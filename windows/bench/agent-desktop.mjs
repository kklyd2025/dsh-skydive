import {createHash} from 'node:crypto'
import {readFileSync,existsSync} from 'node:fs'
import {resolve} from 'node:path'
import {pathToFileURL} from 'node:url'
import {PassThrough} from 'node:stream'
import {EventEmitter} from 'node:events'
import assert from 'node:assert/strict'
import {setTimeout as wait} from 'node:timers/promises'
const [file,sha,tag]=process.argv.slice(2)
assert.match(tag,/^[a-z0-9-]{1,28}$/)
assert.equal(createHash('sha256').update(readFileSync(file)).digest('hex'),sha.toLowerCase())
const {connect}=await import(pathToFileURL(file))
const spans=['北京的天气','明天上海到杭州的高铁','故宫','今天的英超比分','广州现在下雨吗','天气']
const report=id=>resolve('test-output','agent-desktop-'+tag+'-'+id+'.log')
for(const mode of ['normal','ok','existing','auth','switch','cancel','wrong','malformed']){
  let planned=0,calls=0,dispose,selected='original',launched=0,release
  const path=report(mode==='existing'?'ok':mode)
  if(mode!=='existing')assert.ok(!existsSync(path))
  if(mode!=='normal')process.env.DSH_SKYDIVE_CHECK_ON_START='agent'
  process.env.DSH_SKYDIVE_AGENT_REPORT=mode==='malformed'?path+'.tmp':path
  const p=Object.assign(new EventEmitter(),{stdout:new PassThrough(),stdin:new PassThrough(),kill(){this.emit('exit',0)}})
  const line=v=>p.stdout.write(JSON.stringify(v)+'\n')
  const frames=[]
  p.stdin.on('data',chunk=>frames.push(JSON.parse(chunk)))
  const ctx={effect:cb=>dispose=cb(),get:key=>key==='agentDefaultModel'?{currentSelection:()=>({provider:'simulated',model:selected})}:undefined,
    webServer:{register:()=>()=>{}},llm:{listProviders:async()=>[],async *stream(r){
      calls++
      assert.equal(r.model,'original')
      assert.equal(r.messages.length,2)
      const text=r.messages[1].content[0].text
      if(planned===6&&mode!=='wrong'&&!text.startsWith('{')){
        assert.equal(text,'今天什么天气')
        assert.doesNotMatch(JSON.stringify(r.messages),/开发会话/)
        yield {type:'text-delta',text:JSON.stringify({terms:['天气']})}
        return
      }
      if(planned===9){
        const {rows,candidate}=JSON.parse(text)
        assert.equal(candidate,'23°C')
        assert.equal(rows.length,1)
        assert.ok(rows[0][2].includes(candidate))
        yield {type:'text-delta',text:JSON.stringify({resolution:'resolved',verdict:'supported',id:rows[0][0],quote:rows[0][2]})}
        return
      }
      const n=planned++
      if(n<6){
        assert.equal(r.messages[1].content.length,1)
        assert.ok(!text.startsWith('{')&&!text.includes('开发会话'))
      }else{
        const msg=JSON.parse(text)
        assert.equal(msg.last,'')
        assert.equal(msg.controls.length,1)
      }
      if(mode==='auth'){yield {type:'finish',reason:{kind:'error',failure:{code:'MISSING_CREDENTIAL',message:'must not log'}}};return}
      if(mode==='switch')selected='changed'
      if(mode==='cancel')await new Promise(done=>release=done)
      const reply={action:'answer',message:n===8?'23°C':'开发会话'}
      if(n<6){
        reply.query=mode==='wrong'?null:n===4?'广州 降雨':spans[n]
        reply.location=['北京','上海',null,null,'广州',null][n]
        if(n===5&&mode!=='wrong'){delete reply.query;reply.route='clarifyLocation'}
      }
      yield {type:'text-delta',text:JSON.stringify(reply)}
    }}}
  connect(ctx,{tray:true},(_,args)=>{launched++;assert.deepEqual(args,['--tray']);return p})
  try{
    p.emit('spawn');line({visible:false,barProtocol:1,stopProtocol:1})
    const quiet=['normal','existing','malformed'].includes(mode)
    for(let i=0;i<150;i++){
      await wait(10)
      if(quiet&&frames.some(x=>x.models))break
      if(mode==='cancel'&&release){line({nativeBusy:true});await wait(10);release();release=null}
      if(existsSync(path)&&readFileSync(path,'utf8').includes('DONE'))break
    }
    assert.equal(launched,1)
    assert.equal(calls,quiet?0:['auth','switch','cancel'].includes(mode)?1:mode==='wrong'?10:11)
    if(mode==='ok'||mode==='wrong')assert.equal(planned,9)
    assert.ok(frames.length&&frames.every(x=>x.models))
    if(quiet){if(mode!=='existing')assert.ok(!existsSync(path)&&!existsSync(path+'.tmp'))}
    else{
      const log=readFileSync(path,'utf8')
      assert.match(log,/DONE/)
      assert.doesNotMatch(log,/开发|北京|must not log|故宫|23°C/)
      assert.match(log,{ok:/RESULT 9\/9/,wrong:/RESULT 3\/9/,auth:/MISSING_CREDENTIAL/,cancel:/cancelled/,switch:/default changed/}[mode])
    }
    console.log('PASS simulated desktop '+mode+' calls='+calls+' actions=0')
  }finally{dispose();delete process.env.DSH_SKYDIVE_CHECK_ON_START;delete process.env.DSH_SKYDIVE_AGENT_REPORT}
}
