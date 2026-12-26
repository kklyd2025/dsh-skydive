// Keep host observations and offline checks separate. Embed only test UI and
// selected measurements, never process paths, window inventories or model data.
import {readFileSync,writeFileSync} from 'node:fs'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'
const read=file=>readFileSync(new URL('../'+(file.startsWith('host-')?'test-output/host/':'')+file,import.meta.url),'utf8')
const host=JSON.parse(read('host-0827-146592.json'))
const log=read('host-0827-146592.log')
assert.equal(createHash('sha256').update(log).digest('hex'),host.logSha256)
assert.equal(host.version,'0.8.27')
assert.equal(host.passed,false)
assert.equal(host.results.chain,false)
assert.deepEqual(Object.keys(host.results).filter(k=>host.results[k]).sort(),['drag','drop','layout','scroll','slow'])
const drag=log.match(/drag arrived mouse unchanged=True samples=(\d+)/)[1]
const selected=log.match(/scroll readback 设置 (\d+) 滚动 (\d+) 帮助 (\d+) 偏移/).slice(1)
assert.deepEqual(selected,['1','1','1'])
const pair=read('test-output/pair-1798278933391-25312.log')
assert.match(pair,/^installed native-b/)
assert.match(pair,/exit=0 signal=null/)
assert.match(pair,/sha256=997cc8744d04ed7787549f0345b904abc23f5556dd64e2f108f17e6ece930eca/)
assert.match(pair,/PASS recorded partials blocked simulated stale final/)
assert.match(pair,/combined route 切换到编辑器然后打开设置/)
assert.match(pair,/PASS hidden pair, source unchanged, cancel held, target once/)
const code=pair.match(/first 1 当前页面编号 (\d{6}) +进入次数 1/)[1]
assert.ok(pair.includes('destination 1 当前页面编号 '+code+'   进入次数 1'))
assert.match(pair,/next 2 帮助次数 1 设置次数 1/)
const layout=read('test-output/layout-997CC8744D.log')
assert.match(layout,/PASS dispatcher rescoring, unsafe tail, delayed final and urgent stop/)
assert.match(layout,/PASS hidden layout/)
const shot=state=>readFileSync(new URL('../test-output/layout-997CC8744D/layout-'+state+'.png',import.meta.url)).toString('base64')
const card=(tag,title,subtitle,state,rows,limits)=>`<article>
<header>SKYDIVE　 /　 WINDOWS <span>${tag}</span></header>
<h1>${title}</h1><p>${subtitle}</p>
<figure><img alt="浮窗渲染样本" src="data:image/png;base64,${shot(state)}"></figure>
${rows.map(([a,b])=>`<section><strong>${a}</strong><div>${b}</div></section>`).join('')}
<footer>${limits}<br>2026.12.26　·　独立插件　·　浮窗示意图取自 0.8.28 离屏渲染</footer></article>`
const html=`<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Skydive · Windows 实测记录</title><style>
*{box-sizing:border-box}body{background:#212e39;margin:0;color:#132832;font-family:"Microsoft YaHei",sans-serif}
article{width:min(100%,810px);margin:0 auto 20px;background:#f4f2ee;padding:6%;padding:min(6vw,49px);aspect-ratio:3/4;display:flex;flex-direction:column;break-after:page}
header,footer{font-size:min(2.52vw,20px);line-height:1.7;color:#41525c}span{float:right;color:#006854;font-weight:bold}
h1{font-size:min(6.4vw,52px);margin:6% 0 1%;line-height:1.25}p{font-size:min(3.3vw,27px);margin:1% 0 5%;line-height:1.55}
figure{margin:0 0 2%;background:#c2dad2;border-radius:18px;padding:4% 0;display:grid;place-items:center}img{width:90%}
section{padding:2.6% 0;display:grid;grid-template-columns:27% 1fr;border-bottom:1px solid #bbc5c6;font-size:min(3vw,24px);line-height:1.55}
strong{color:#006854}footer{padding-top:5%;margin-top:auto}@media print{body{background:white}article{margin:0;print-color-adjust:exact}}
</style>`+
card('01　真实宿主 / 0.8.27','说完之前，已经开始滚动','“打开设置，然后向下滚动，然后打开帮助。”','working',[
['语音分句','最终转写前已打开设置并滚动。三步各执行一次。'],
['独立拖动',`拖动到达目标，记录 ${drag} 个采样点。系统鼠标起止位置相同。`],
['窗口与文件','两个窗口分屏后恢复原位。批量投放的文件内容核对通过。']
],'本轮 10 组通过 5 组。焦点变化、分句误听和语音积压影响其余测试，未发出模型请求。使用合成语音和测试窗口。')+
card('02　离线回归 / 0.8.28','“第一个，不对，第二个”','中间识别把“不对”听成了“部队”。','paused',[
['改口保护','回放中间识别结果，模拟最终结果退回第一个窗口。程序拦截了旧编号。'],
['连续操作',`打开第二个窗口的设置页 ${code}。说“再点它”后，进入次数仍为 1。`],
['相邻标签','说“下一个”后进入帮助一次，原窗口留在首页。']
],'双进程隐藏窗口和合成语音。未覆盖真人麦克风、前台切换或新版宿主模型调用。')
writeFileSync(new URL('../test-output/Windows-0828.html',import.meta.url),html)
