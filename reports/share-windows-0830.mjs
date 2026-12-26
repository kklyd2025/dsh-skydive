import {readFileSync,writeFileSync} from 'node:fs'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'
const read=file=>readFileSync(new URL('../'+(file.startsWith('host-')?'test-output/host/':'')+file,import.meta.url),'utf8')
const desktop=process.argv[2]==='0831'
const base=desktop?'host-0831-201532':'host-0830-115700'
const host=JSON.parse(read(base+'.json'))
const log=read(base+'.log')
assert.equal(createHash('sha256').update(log).digest('hex'),host.logSha256)
assert.ok(host.passed&&host.results.chain&&host.foreground)
if(desktop){
  const [dsh,plugin]=JSON.parse(read('test-output/desktop-0831-201532.json'))
  assert.equal(dsh.Name,'DeepSeek Harness.exe')
  assert.equal(dsh.ProcessId,plugin.ParentProcessId)
  assert.equal(plugin.ProcessId,host.pid)
  assert.equal(host.version,'0.8.31')
  assert.equal(host.suite,'release')
  assert.ok(log.startsWith('18:52:44.836 BEGIN '+host.pid)&&log.trim().endsWith(' END'))
  for(const key of ['slow','midstop','scroll','interrupt','marks','drag','layout','selection','drop','chain'])
    assert.equal(host.results[key],true)
  for(const marker of ['spoken stop cleared switch no write mouse unchanged','batch three windows two writes one tab verified','drag arrived mouse unchanged=True','revision tab once=True original zero=True focus unchanged=True','concurrent pause=True ms='+host.pauseMs])assert.ok(log.includes(marker))
}else{
const parent=JSON.parse(read('test-output/web-0830-115700-parent.json'))
assert.equal(host.version,'0.8.30')
assert.equal(parent.ProcessId,host.pid)
assert.equal(parent.ParentProcessId,205684)
}
assert.match(log,/chain started pinned=False shared=0/)
assert.equal(log.match(/chain model request/g)?.length,1)
assert.equal(host.modelCode,log.match(/row=当前页面编号 (\d{6}) +进入次数 1/)[1])
const at=part=>log.split('\n').find(s=>s.includes(part)).slice(0,12)
const delta=(a,b)=>((Date.parse('2026-12-26T'+at(a)+'Z')-Date.parse('2026-12-26T'+at(b)+'Z'))/1000).toFixed(2)
const early=delta('chain final ','chain action done')
assert.ok(early>0)
function test(name,id,markers){
  if(desktop)return log
  const s=read('test-output/'+name+'-'+id+'.log')
  assert.ok(s.startsWith(name+' ')&&s.trim().endsWith(' END')&&!s.includes(' error '))
  for(const m of markers)assert.ok(s.includes(m))
  return s
}
test('selection','1798279823124',['batch focus handoff no write','batch paused during write once next untouched','batch three windows two writes one tab verified'])
test('marks','1798280094706',['spoken switch waiting for approval','spoken correction kept switch without write','spoken stop cleared switch no write mouse unchanged'])
const pause=test('interrupt','1798279866462',['revision tab once=True original zero=True focus unchanged=True','voice stale ignored']).match(/concurrent pause=True ms=(\d+)/)[1]
const rows=items=>items.map(([key,value])=>`<div><b>${key}</b><span>${value}</span></div>`).join('')
const html=`<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>Windows ${host.version} · 实测记录</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#253446;color:#112936;font-family:"Microsoft YaHei",sans-serif}
article{width:min(100%,810px);margin:0 auto 20px;background:#f5f3ed;padding:min(6vw,49px);aspect-ratio:3/4;display:flex;flex-direction:column;break-after:page}
header,footer{font-size:min(2.36vw,19px);line-height:1.65;color:#405563}header{letter-spacing:.04em}i{float:right;font-style:normal;color:#116451}
h1{font-size:min(6.45vw,52px);line-height:1.28;margin:7% 0 2%}p{font-size:min(3.36vw,27px);line-height:1.6;margin:0 0 5%}
section{background:#123b39;color:white;border-radius:22px;padding:5%;margin-bottom:3%;font-size:min(2.95vw,24px);line-height:1.6}
strong{display:block;font:600 min(9.5vw,77px)/1.25 "Microsoft YaHei",sans-serif;color:#bcf5d6;font-variant-numeric:tabular-nums}
div{display:grid;grid-template-columns:30% 1fr;gap:1%;border-bottom:1px solid #bdc8c7;padding:3% 0;font-size:min(3.1vw,25px);line-height:1.5}
b{color:#006752;font-variant-numeric:tabular-nums}footer{margin-top:auto;padding-top:4%}
div{padding:2% 0}h1{font-size:min(5.9vw,48px);margin-top:5%}section{padding:4%}
</style>
<article><header>SKYDIVE　/　WINDOWS　${host.version} <i>01　${desktop?'DSH 桌面插件实测':'DSH Web 宿主实测'}</i></header>
<h1>话还没说完，设置已打开</h1>
<p>“切换到蓝色画板，然后打开设置，然后告诉我当前页面的编号是多少。”</p>
<section>比最终转写提前<strong>${early} 秒</strong>无需预选窗口。设置页只进入一次。</section>
${rows([[at('chain switch done'),'按名称找到测试画板，切到前台。'],[at('chain action done'),'打开设置，页面生成随机编号。'],[at('chain final '),'收到完整转写，只把剩下的读数问题交给模型。'],[at('chain verified=True'),'模型答对 '+host.modelCode+'，共请求一次。']])}
<footer>2026.12.26　·　独立插件　·　两进程测试窗口　·　中文合成语音<br>单轮实测，时间差按程序日志计算。未使用真人麦克风。</footer></article>
<article><header>SKYDIVE　/　WINDOWS　${host.version} <i>02　${desktop?'DSH 桌面重启后':'独立程序分项实测'}</i></header>
${desktop?`<h1>说到一半改口，它跟得上吗？</h1>
<p>“请打开设置，不对，改成打开帮助。”<br>帮助打开 1 次，设置 0 次。</p>
<section>DSH 桌面插件本轮通过<strong>10 / 10 组</strong>并发语音测试中，程序在 ${pause} 毫秒后暂停。</section>
${rows([['中途叫停','停在设置页，没有滚动或打开帮助。'],['开关确认','说“帮我打开它”后等待确认。改口和叫停都没改变开关。'],['跨窗口填写','三个窗口，两次填写，一次切换标签。'],['独立拖动','插件光标到达目标，系统鼠标起止位置相同。']])}
<footer>2026.12.26　·　独立插件　·　受控测试窗口　·　中文合成语音<br>单轮桌面验收，耗时为单次观测值。未使用真人麦克风。</footer></article>`:`
<h1>中途改口，原操作还会做吗？</h1>
<p>“请打开设置，不对，改成打开帮助。”</p>
<section>改口后的页面进入次数<strong>帮助 1 次</strong>设置 0 次，前台焦点保持不变。</section>
${rows([['语音打断','一次并发识别测试中，程序在 '+pause+' 毫秒后暂停。旧识别结果未执行。'],['开关确认','说“帮我打开它”后等待确认。改口或叫停都没有写入。'],['跨窗口填写','切换焦点时未写入。写入中暂停，第一处只写一次，第二处保持原样。'],['三窗口联动','最终完成两处填写和一次标签切换。']])}
<footer>2026.12.26　·　独立插件　·　受控测试窗口　·　中文合成语音<br>本页汇总三次分项测试，耗时为单次观测值。</footer></article>`}`
writeFileSync(new URL('../test-output/Windows-'+host.version.replaceAll('.','')+'.html',import.meta.url),html)
