import {fileURLToPath} from 'node:url'
process.chdir(fileURLToPath(new URL('../../archive/media/',import.meta.url)))
import {readFileSync,writeFileSync,mkdirSync} from 'node:fs'
const path='share-20261226'
mkdirSync(path,{recursive:true})
const logs=['084-277112','085-340288'].map(s=>readFileSync('../../test-output/host/host-'+s+'.log','utf8').trim())
const evidence=[
 ['concurrent pause=True ms=266','speech stop visible after tab','scroll early 打开设置/向下滚动','chain completed before final=切换到蓝色画板 / 打开设置','chain verified=True requests=1 row=当前页面编号 178266'],
 ['batch paused during write once next untouched','batch three windows two writes one tab verified','spoken last tab verified','spoken previous verified mouse unchanged','stale repeat blocked','drag stale blocked','drag released mouse unchanged=True samples=30','drag arrived mouse unchanged=True samples=53','layout restored mouse=True']
]
const notes=logs.map((log,i)=>{
 if(!log.endsWith(' END')||log.split(/case error |chain error /).length-1!==[2,6][i])throw Error('incomplete run')
 return '0.8.'+(4+i)+'  ·  '+[8,4][i]+'/10\n'+evidence[i].map(key=>{
 const row=log.split(/\r?\n/).find(x=>x.slice(13).startsWith(key))
 if(!row)throw Error(key)
 return row.slice(0,13)+key
 }).join('\n')
})
const pages=[
 ['01','语音分句','话还没说完，<br>它先打开了设置。','voice','切换到蓝色画板，然后打开设置，<br>告诉我当前页面的编号是多少？','0.8.4　·　DSH 真实模型','切换窗口和打开设置都发生在整句识别完成前。模型只调用一次，答对了窗口里的随机编号 <b>178266</b>。'],
 ['02','连续指代','“点最后一个。”<br>“再点上一个。”','working','说完第二句，它还记得<br>上一次选中了哪个标签。','0.8.5　·　连续指代通过','三个同名标签，先选最后一项，再回到前一项。标签重排或标记过期后，旧指令被拦截。'],
 ['03','独立拖动','它在拖蓝点，<br>我的鼠标没动。','paused','中途喊停能松开吗？<br>换掉控件还会继续拖吗？','0.8.5　·　独立画板通过','用停止按钮中断，画板收到松开事件。完整拖动时，<b>53 次采样</b>均未发现系统鼠标位移。控件被替换后，旧操作被拦截。'],
 ['04','跨窗口填写','写到一半暂停，<br>恢复会写两遍吗？','paused','第一处已经写入，<br>第二处还是原文。','0.8.5　·　三窗口联测通过','测试窗口收到写入后延迟响应。暂停时先回读，恢复后没有重复追加。另一次完整流程完成两处写入和一次标签切换。'],
 ['05','开发记录','能跑通，<br>还没跑稳。','speech-stop','0.8.4　　通过 8 / 10 项<br>0.8.5　　通过 4 / 10 项','两次重启　·　分开计分','新版通过连续指代、独立拖动、布局和跨窗填写。语音改口、中途停止、滚动、文件投放、记事本和模型串联仍需复测。']
]
pages[2][4]='点停止后能松开吗？<br>换掉控件还会继续拖吗？'
const html=pages.map(([num,tag,title,pic,quote,label,detail])=>`<article>
<header><strong>DSH　/　Skydive</strong><span>${tag}　 ${num} / 05</span></header>
<h1>${title}</h1><section><img src="data:image/png;base64,${readFileSync(pic+'.png').toString('base64')}"><small>插件界面示例</small></section>
<h2>${quote}</h2><b>${label}</b><p>${detail}</p>
<footer>Windows　·　独立开发插件　·　测试窗口 / 合成语音　　2026.12.26</footer></article>`).join('')
writeFileSync(path+'/report.html',`<!doctype html><meta charset=utf-8><title>DSH Skydive 实测手记</title><style>
*{box-sizing:border-box}body{margin:0;background:#131726;font-family:'Microsoft YaHei',sans-serif;color:#f5f6ff}article{width:1080px;height:1440px;padding:74px 80px;position:relative;background:radial-gradient(ellipse at top right,#243752,transparent 65%),#101626;page-break-after:always}
header,footer{font-size:29px;color:#adbed6}header{display:flex;justify-content:space-between;align-items:center}strong,b{color:#8de4d3}h1{font-size:85px;line-height:1.24;margin:65px 0 46px;letter-spacing:-2px}
section{height:324px;border-radius:36px;display:grid;place-items:center;background:linear-gradient(140deg,#485975,#273246);position:relative}img{width:810px;max-height:251px;object-fit:contain}small{position:absolute;bottom:15px;right:27px;color:#d4deec;font-size:20px}
h2{font-size:49px;line-height:1.48;font-weight:500;margin:50px 0 55px;border-left:6px solid #87e5d0;padding-left:30px}b{font-size:34px}p{font-size:34px;color:#dce3f0;line-height:1.65;margin-top:16px}footer{border-top:1px solid #45536b;padding-top:26px;position:absolute;bottom:58px;width:920px;font-size:25px}
</style>${html}`)
writeFileSync(path+'/测试摘录.txt','2026-12-26　Windows · DSH Skydive 独立插件\n合成中文音频，测试窗口。以下是两轮日志的选段，时间为本地时间。\n\n'+notes.join('\n\n'))
writeFileSync(path+'/配文.txt','给 DSH 做了个能边听边操作的浮窗\n\n最有意思的一次，我让它切到蓝色画板、打开设置，再读出页面上的随机编号。整句话还没识别完，前两步就已经做完了。最后模型只请求一次，答对了 178266。\n\n这次还测了独立拖动。它在测试画板上拖蓝点，系统鼠标的 53 个采样点都在原位。\n\n也有翻车。两轮 Windows 联测分别通过 8/10 和 4/10，新版独立拖动过了，语音打断和跨应用流程还不稳。语音用的是合成中文，图里是插件界面示例。独立开发，非官方，Mac 还没实机验证。\n\n#独立开发 #AI助手 #桌面自动化 #DeepSeek')
