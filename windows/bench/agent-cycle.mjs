import {checkDesktopCycle,plan} from '../../index.js'
import assert from 'node:assert/strict'
const task='取一个项目'
const base={seq:7,task,controls:[],windows:[],observation:{canWait:true},agent:{stage:'observe',turn:1,remaining:39,history:[],canClarify:true}}
const mock=answer=>({async *stream(){yield {type:'text-delta',text:JSON.stringify(answer)}}})
const ask={action:'clarify',field:'target'}
assert.deepEqual(await plan(mock(ask),{},base),{action:'clarify',missingField:'target'})
for(const answer of [{...ask,id:0},{...ask,field:'secret'},{...ask,message:'不应出现'}])
  await assert.rejects(plan(mock(answer),{},base))
for(const mode of ['ok','auth','switch','stop','timeout','broken']){
  let n=0,selected='a',uploads=0
  const abort=new AbortController(),lines=[]
  let broken=0
  const replies=[{route:'clarify',field:'location'},{terms:['今天天气']},{query:'附近 展览',evidenceField:'location'},{route:'desktop'},{action:'switch',window:1},{action:'click',id:2},{action:'click',id:2},{action:'wait'},
    {action:'answer',message:'第一项是白桦',outcome:'done',evidenceId:0,evidence:'第一项 白桦'},
    {action:'answer',message:'文件已保存'},ask,{action:'switch',window:1,carryId:0},
    {action:'answer',message:'相差3项',outcome:'done',evidenceId:0,evidence:'清单总数 32'},
    {action:'wait'},{action:'click',id:2},ask,{action:'answer',message:'杭州多云，气温17度'},{resolution:'resolved',verdict:'supported',id:0,quote:'多云，当前气温 17°C'},{consistent:true,applicable:true,sufficient:true,id:0},{action:'requestApplication',label:'绘图工作台'},
    {action:'refine',reason:'stale'},{gap:'stale',required:'当天公告'},{query:'知行展馆 今日 营业时间',location:null},
    {action:'answer',message:'红队夺冠'},{verdict:'conflict',next:{action:'wait'}},{gap:'conflict'},
    {action:'answer',message:'红队夺冠'},{verdict:'conflict'},{gap:'conflict'},{query:'星海赛事 决赛 官方结果',location:null},
    {action:'answer',message:'18时闭馆'},{resolution:'resolved',verdict:'supported',id:0,quote:'闭馆时间为18时'},{consistent:true,applicable:true,sufficient:true,id:0},
    {action:'answer',message:'13时停航'},{verdict:'conflict',next:{action:'refine'}},{gap:'conflict'},{query:'青岚轮渡 停航 公告',method:'primary',location:null},
    {action:'answer',message:'2小时'},{resolution:'resolved',verdict:'supported',id:0,quote:'航程为120分钟'},{consistent:true,applicable:true,sufficient:true,id:0},
    {action:'answer',message:'紫藤线'},{resolution:'resolved',verdict:'supported',id:1,quote:'紫藤线合格率 97%',extra:[{id:0,quote:'白鹭线合格率 91%'}]},{aggregate:true},
    {action:'answer',message:'银级'},{resolution:'resolved',verdict:'supported',id:1,quote:'甲组最终成绩 85 分',extra:[{id:0,quote:'满80分为银级'}]},{aggregate:true},
    {action:'extract',items:[[0,'绘图课'],[1,null],[2,'雕刻课']]},{items:[[2,'雕刻课'],[1,null],[0,'绘图课']]},
    {action:'partial',field:'location',message:'南馆周六有天文讲座。离你的距离尚不确定。'},
    {verdict:'supported',resolution:'partial',id:0,quote:'南馆周六举办天文讲座'},
    {action:'sources',sourceIds:[0,1]},
    {status:'agree',message:'318人',quotes:[{index:0,quote:'最终完赛人数为318人'},{index:1,quote:'共318人通过终点'}]},
    {verified:true},{action:'openLink',id:9},{action:'answer',message:'18点闭馆'},
    {verdict:'supported',resolution:'resolved',id:14,quote:'闭馆时间为18点'},{consistent:true,applicable:true,sufficient:true},
    {action:'openLink',id:22},
    {action:'partial',field:'location',message:'仅有旧记录。'},{action:'sources',sourceIds:[6,9]},
    {action:'clarify',field:'date'},{action:'openLink',id:9},{query:'昨天 天气',location:null,evidenceField:'location',relativeDate:{phrase:'昨天',offset:-1}},{message:'南岭市 17℃ 晴'},{verdict:'supported',resolution:'resolved',fieldId:0,value:'南岭市',supportIds:[2]},
    {message:'南岭市 32 优'},{verdict:'supported',resolution:'resolved',fieldId:0,value:'南岭市',id:3,quote:'指数 32 优'},
    {message:'海棠区 18:30'},{verdict:'supported',resolution:'resolved',fieldId:0,value:'海棠区',id:2,quote:'闭馆 18:30'},
    {action:'answer',message:'左边是红色正方形，右边是蓝色圆形'}]
  const ctx={agentDefaultModel:{currentSelection:()=>({provider:'x',model:selected})},
    attachments:{async saveImages(items){uploads++;assert.equal(items[0].data.readUInt32BE(16),256);return ['fake']}},
    llm:{listProviders:async()=>['x'],listModels:async()=>[{id:'a',inputModalities:['text','image']}],
      async *stream(request){
        if(mode==='auth'){yield {type:'finish',reason:{kind:'error',failure:{code:'AUTH'}}};return}
        if(mode==='stop')abort.abort()
        if(mode==='switch')selected='b'
        if(mode==='timeout'&&(n===1||n===5)){n++;throw new DOMException('private','TimeoutError')}
        if(mode==='broken'&&n===5){
          if(++broken===2)n++
          yield {type:'text-delta',text:'private-rejected'}
          return
        }
        if(n===replies.length-1)assert.equal(request.messages[1].content[1].type,'image')
        yield {type:'text-delta',text:JSON.stringify(replies[n++])}
      }}}
  await checkDesktopCycle(ctx,abort.signal,line=>lines.push(line))
  if(mode==='ok'){
    const timings=lines.filter(x=>x.startsWith('TIMING ')).map(x=>x.split(' '))
    assert.equal(new Set(timings.map(x=>x[1])).size,24)
    assert.deepEqual(timings.filter(x=>x[1]==='18').map(x=>x[3]),['initial','verify','blind-audit','rewrite'])
    for(const [,,call,phase,first,text,total] of timings){
      assert.ok(+call>=1&&+first>=0&&+first<=+text&&+text<=+total)
      assert.match(phase,/^[a-z-]{1,40}$/)
    }
  }
  const log=lines.join('\n')
  assert.match(log,{ok:/RESULT 24\/24[\s\S]*IMAGE PASS/,timeout:/TOPIC 0 FAIL \d+ timeout[\s\S]*FAIL 2 timeout calls=1[\s\S]*RESULT 23\/24[\s\S]*IMAGE PASS/,broken:/FAIL 2 invalid-json calls=2[\s\S]*RESULT 23\/24[\s\S]*IMAGE PASS/,switch:/ERROR selection/,stop:/ERROR cancelled/,auth:/ERROR AUTH/}[mode])
  if(mode==='ok'||mode==='broken')assert.match(log,/TOPIC 0 PASS .*topic-bound[\s\S]*TOPIC 1 PASS/)
  if(mode==='ok'||mode==='broken')assert.match(log,/OBSERVE 16 1 reviewQuery/)
  if(mode==='ok'||mode==='broken')assert.match(log,/LINKS PASS[\s\S]*DOCUMENTS PASS/)
  if(mode==='ok')assert.match(log,/EFFECT select PASS openLink[\s\S]*EFFECT observe PASS answer[\s\S]*EFFECT recover PASS openLink/)
  if(mode==='ok')assert.match(log,/GAP local PASS sources[\s\S]*GAP schedule PASS openLink[\s\S]*CALENDAR PASS[\s\S]*SCOPE local PASS \d+ calls=2[\s\S]*SCOPE region PASS[\s\S]*SCOPE schedule PASS/)
  assert.equal(uploads,mode==='ok'||mode==='broken'||mode==='timeout'?1:0)
  assert.doesNotMatch(log,/白桦|蓝色|金额|private-rejected/)
  console.log('PASS simulated cycle '+mode+' uploads='+uploads)
}
