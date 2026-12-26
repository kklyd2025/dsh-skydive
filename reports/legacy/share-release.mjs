import {fileURLToPath} from 'node:url'
process.chdir(fileURLToPath(new URL('../../archive/media/',import.meta.url)))
import {readFileSync,writeFileSync,mkdirSync,copyFileSync} from 'node:fs'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'
const base='../../test-output/host/host-0810-101644'
const run=JSON.parse(readFileSync(base+'.json','utf8'))
const log=readFileSync(base+'.log','utf8')
assert.equal(createHash('sha256').update(log).digest('hex'),run.logSha256)
assert.ok(run.passed&&run.foreground&&run.suite==='release-note'&&run.version==='0.8.10')
const tests={interrupt:'语音改口',midstop:'中途停止',scroll:'提前滚动',slow:'慢响应保护',selection:'三窗口填写',marks:'连续指代',drag:'独立拖动',layout:'窗口布局',drop:'文件投放',notefocus:'记事本自动切回',chain:'跨应用模型调用'}
assert.ok(Object.keys(tests).every(k=>run.results[k]===true))
const path='share-0810'
mkdirSync(path,{recursive:true})
const events=[
 ['concurrent pause=True ms=269','合成语音触发暂停，耗时 269 ms'],
 ['speech stop one tab zero scroll zero help mouse unchanged','中途停止，打开设置一次，未滚动、未进入帮助'],
 ['scroll verified 向下滚动','核对提前滚动成功'],
 ['scroll final 打开设置然后向下滚动然后打开帮助','收到完整转写'],
 ['late result ignored one tab zero scroll zero help','应用延迟回执未触发后续步骤'],
 ['batch three windows two writes one tab verified','三个测试窗口完成两处写入和一次标签切换'],
 ['spoken previous verified mouse unchanged','识别“点上一个”，回读确认成功'],
 ['drag released mouse unchanged=True samples=28','拖动中止并松开，28 次采样未发现鼠标位移'],
 ['drag arrived mouse unchanged=True samples=61','完整拖动到达终点，61 次采样未发现鼠标位移'],
 ['layout restored mouse=True','分屏后恢复原布局'],
 ['child batch content verified mouse unchanged=True','核对批量投放文件的内容'],
 ['switch accepted=True active=True','自动切回已追加文字的记事本'],
 ['note undo restored','一次撤销恢复原文'],
 ['chain switch done 切换到蓝色画板 foreground=True','切换到蓝色画板'],
 ['chain action done 打开设置','完成打开设置'],
 ['chain final 切换到蓝色画板','收到完整转写'],
 ['chain verified=True requests=1 row=当前页面编号 635841','模型一次调用回答 635841，目标页只进入一次']
]
let i=0
const rows=log.split('\n')
const summary=events.map(([key,caption])=>{
  i=rows.findIndex((r,n)=>n>i&&r.slice(13).startsWith(key))
  assert.ok(i>0,key)
  return rows[i].slice(0,12)+'　'+caption
})
const note='Windows 版 DSH Skydive 0.8.10｜2026.12.26｜一次重启，11 项联测通过'
writeFileSync(path+'/测试时间线.txt',[note,'独立开发插件，使用合成中文音频、受控测试窗口、经典记事本与 DSH 模型。','',...summary].join('\n'))
writeFileSync(path+'/配文.txt',`话还没说完，它已经打开设置了

我给 DeepSeek Harness 做了个 Skydive 风格的浮窗。这次用合成中文音频，让它切到蓝色画板、打开设置，再读出页面上的随机编号。

14:13:43 切窗
14:13:46 打开设置
14:13:49 收到完整转写
14:13:52 模型答对 635841

我更关心它能不能停下来。说到一半按停止，设置只打开了一次，后面的滚动和帮助都没执行。

这轮 Windows 联测 11/11 通过。用的是受控测试窗口和真实记事本，真人麦克风和 Mac 还没验证。视频单独演示浮窗动画，用的是固定文字。独立开发，非官方。

#独立开发 #DeepSeek #桌面自动化 #AI助手`)
copyFileSync('Skydive-UI-0.8.10.mp4',path+'/浮窗演示.mp4')
writeFileSync(path+'/report.html',`<!doctype html><meta charset=utf-8><title>DSH 联测记录</title>
<style>
*{box-sizing:border-box}body{margin:0;color:#f5f6ff;font:34px 'Microsoft YaHei',sans-serif}
article{width:1080px;height:1440px;padding:74px;background:radial-gradient(ellipse at top right,#243752,transparent 65%),#101626}
header{display:flex;justify-content:space-between;font-size:31px}strong,time{color:#8de4d3}h1{margin:62px 0 35px;font-size:83px;line-height:1.28}
section{background:#223047;border-radius:32px;padding:30px 44px;font-size:39px;line-height:1.95}
time{display:inline-block;width:242px;font:41px Consolas,monospace}
h2{font-size:44px;margin:50px 0 22px}aside{display:grid;grid-template-columns:repeat(3,1fr);gap:18px;font-size:32px}
aside div:before{content:'✓ ';color:#8de4d3}
footer{margin-top:57px;padding-top:27px;border-top:1px solid #45536b;color:#adbed6;font-size:27px;line-height:1.7}
</style>
<article><header><strong>DSH　/　Skydive</strong>Windows　·　0.8.10</header>
<h1>话还没说完，<br>设置已经打开了。</h1>
<section>${summary.slice(-4).map((s,i)=>'<div><time>'+s.slice(0,8)+'</time>'+['切到蓝色画板','打开设置','收到完整转写','模型答对随机编号 635841'][i]+'</div>').join('')}</section>
<h2>同一次启动　<strong>11 / 11 通过</strong></h2>
<aside>${Object.values(tests).map(t=>'<div>'+t+'</div>').join('')}</aside>
<footer>2026.12.26　·　独立插件　·　合成中文音频　·　受控测试窗口与记事本<br>单轮 Windows 联测结果，未验证真人麦克风或 Mac。</footer></article>`)
