import {fileURLToPath} from 'node:url'
process.chdir(fileURLToPath(new URL('../../archive/media/',import.meta.url)))
import {readFileSync,writeFileSync,mkdirSync} from 'node:fs'
import assert from 'node:assert/strict'
const log=readFileSync('../../test-output/host/host-089-131604.log','utf8').trim().split(/\r?\n/)
assert.ok(log[0].endsWith(' BEGIN 131604')&&log.at(-1).endsWith(' END')&&!log.some(l=>l.includes(' error ')))
let pos=0
const timeline=[
 ['case start handoff','启动记事本专项'],
 ['note changed selection blocked','选区变化，拦截写入'],
 ['note cancel verified','取消追加，原文保留'],
 ['note handoff paused after one write','追加一次后，等待切窗'],
 ['note handoff observed real foreground','手动切回，插件识别到目标'],
 ['note external mouseSame=True clipboardSame=True diskSame=True','鼠标、剪贴板、磁盘核对通过'],
 ['note undo restored','撤销一次，恢复原文'],
 ['case finished handoff','测试通过']
].map(([event,caption])=>{
 pos=log.findIndex((l,i)=>i>pos&&l.slice(13)===event)
 assert.ok(pos>=0,event)
 return [log[pos].slice(0,12),caption]
})
const dir='share-20261226'
mkdirSync(dir,{recursive:true})
const body=timeline.slice(1,-1).map(([t,c])=>`<div><time>${t.slice(0,8)}</time>${c}</div>`).join('')
writeFileSync(dir+'/06.html',`<!doctype html><meta charset=utf-8><title>切回记事本实测</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#101626;color:#f5f6ff;font:34px 'Microsoft YaHei',sans-serif}
article{width:1080px;height:1440px;padding:74px 80px;background:radial-gradient(ellipse at top right,#243752,transparent 65%),#101626}
header,footer{font-size:29px;color:#adbed6}header{display:flex;justify-content:space-between}
strong,time{color:#8de4d3}h1{margin:65px 0 35px;font-size:80px;line-height:1.28}p{color:#cedaea;line-height:1.55}
section{padding:20px 42px;background:#223047;border-radius:34px;margin:42px 0}
div{height:85px;display:flex;align-items:center;border-bottom:1px solid #45536b}div:last-child{border:0}
time{width:229px;font:34px Consolas,monospace}footer{font-size:25px;padding-top:24px;border-top:1px solid #45536b}
</style><article><header><strong>DSH　/　Skydive</strong>0.8.9　·　Windows 实测</header>
<h1>写完没切回去，<br>会再写一遍吗？</h1>
<p>我让插件往记事本里追加一行，再切回手稿。<br>这次专门测试最后一步需要手动切回的情况。</p>
<section>${body}</section>
<p><strong>只追加了一次。</strong> 切回原窗口后，插件自动结束任务。<br>手动切窗由电脑操作工具完成，未测试自动切换。</p>
<footer>2026.12.26　·　独立插件　·　真实 DSH 测试日志摘录　·　非录屏</footer></article>`)
writeFileSync(dir+'/切窗实测.txt','DSH Skydive 0.8.9　Windows 记事本专项\n'+timeline.map(l=>l.join('　')).join('\n')+'\n\n测试主动进入等待切回状态。电脑操作工具将临时手稿置于前台。鼠标起止位置、剪贴板序号、磁盘正文不变。未验证自动激活成功率。')
