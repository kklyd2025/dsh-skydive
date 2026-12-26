from pathlib import Path
import os,zipfile,base64,struct
from playwright.sync_api import sync_playwright
root=Path(__file__).resolve().parents[1]
out=root/'test-output'/'Skydive-Plus-XHS'
out.mkdir(exist_ok=True)
for name in ['TEMP','TMP','TMPDIR']:os.environ[name]=str(root/'.scratch'/'report')
def shot(n):
    data=(root/'test-output'/'Skydive-Plus-0832'/f'step-{n}.png').read_bytes()
    return '<img src="data:image/png;base64,'+base64.b64encode(data).decode()+'">'
def page(n,body,foot):
    return f'<article><header><b>DSH 的 Skydive</b>　/　Windows x64 <i>0{n}　/　04</i></header>{body}<footer>{foot}</footer></article>'
html="""<!DOCTYPE html><meta charset="utf-8"><style>
*{box-sizing:border-box}body{margin:0;font-family:"Microsoft YaHei",sans-serif;background:#e8e8f1;color:#192445}
article{width:810px;height:1080px;position:relative;padding:54px 58px;background:linear-gradient(155deg,#fffdfb,#f3f2fc 70%,#ffdaca);overflow:hidden}
article:nth-child(odd){color:#fff;background:radial-gradient(ellipse at 85% 120%,#fbb699,transparent 53%),linear-gradient(160deg,#0d1633 10%,#424d83 72%,#8571a4)}
header,footer{font-size:20px;line-height:1.55;letter-spacing:1px}header i{float:right;font-style:normal}footer{position:absolute;bottom:40px;left:58px;right:58px;opacity:.88;border-top:1px solid #9294ac80;padding-top:15px}
h1{font-size:58px;line-height:1.3;letter-spacing:-1px;margin:46px 0 20px}em{color:#ffcfb7;font-style:normal}p{font-size:27px;line-height:1.65;margin:12px 0 24px}img{width:530px;display:block;margin:27px auto 0;filter:drop-shadow(0 16px 24px #09153542)}
article:first-of-type h1{margin:34px 0 12px}article:first-of-type img{width:630px;margin-top:21px}
section{background:#ffffffb8;border-radius:26px;padding:26px 32px;margin:25px 0}section b{font-size:21px;color:#536588}section p{margin:8px 0 0;font-size:28px}
div{display:flex;gap:24px;padding:23px 0;border-bottom:1px solid #aab0c767;font-size:26px;line-height:1.55}div b{flex:0 0 139px}div span{flex:1}
code{font:600 40px Consolas,monospace;display:block;background:#202a4c;color:white;border-radius:20px;padding:30px;text-align:center;margin:26px 0}
small{font-size:21px;line-height:1.65;display:block;margin-top:24px}h2{font-size:76px;line-height:1.1;color:#28386c;margin:22px 0}
article:last-of-type div{padding:18px 0;font-size:24px}article:last-of-type small{margin-top:16px}article:last-of-type code{padding:24px;margin:18px 0}</style>"""
def rows(items):
    return ''.join(f'<div><b>{a}</b><span>{b}</span></div>' for a,b in items)
html+=page(1,'<h1>DSH 的 <em>Skydive</em></h1><p>说到一半换主意，电脑能跟上吗？</p>'+shot(1),'独立插件　·　0.8.32 首次使用引导　·　末页附安装方法')
html+=page(2,'<h1>先别让它点，<br>看看它能不能找对。</h1><section><b>01　先定位</b><p>“帮我标出设置按钮。”</p></section><section><b>02　再用指代</b><p>“点它。”</p></section><section><b>03　试试中途改口</b><p>“打开设置，不对，改成打开帮助。”</p></section><small>先在没有敏感信息的测试窗口里试。自动导航开启时，<br>部分操作可能提前执行，改口不会撤销已完成的动作。</small>','示例指令　·　控件能否识别取决于目标应用')
html+=page(3,'<h1>说完之前，<br><em>设置页已经打开了。</em></h1><p>“切换到蓝色画板，然后打开设置，然后告诉我当前页面的编号是多少。”</p>'+rows([('18:55:48.792','切到测试画板，没有预先选择窗口。'),('18:55:50.878','打开设置，只进入一次。'),('18:55:54.274','收到完整转写，比打开设置晚了 3.40 秒。'),('18:55:59.757','模型一次答对随机编号 410047。')])+'<small>这是 0.8.31 开发版的一次合成语音测试。<br>公开版的语音识别方案不同，实际表现会有差异。</small>','DSH 桌面实测　·　测试窗口　·　未使用真人麦克风')
html+=page(4,'<h1>在 DSH 里怎么装？</h1><p>复制下面这行，保留版本号。</p><code>dsh-skydive-plus@0.8.32</code>'+rows([('01　添加','打开 DSH 桌面版 → 插件 → 添加插件，粘贴上面的完整包名。'),('02　启用','可选 npm 官方源或中国大陆镜像源。核对来源，安装后点「立即启用」。'),('03　打开','点侧边栏的 Skydive 图标，或按 Ctrl + Alt + Space。右键浮条可选模型。'),('04　语音','文字可直接用。中文语音另下载约 55 MB，再次确认才会开麦。')])+'<small>需要可用的 DSH 模型服务。按客户端提示重启。<br>任务和控件名称可能发送给模型，请先核对共享范围。</small>','Windows 10 / 11 x64　·　第三方插件　·　npm 包约 237 KB')
with sync_playwright() as pw:
    browser=pw.chromium.launch(channel='msedge',headless=True,args=['--disable-background-networking','--disable-gpu'])
    tab=browser.new_page(viewport={'width':810,'height':1080},device_scale_factor=4/3,offline=True)
    tab.set_content(html)
    for i,card in enumerate(tab.locator('article').all(),1):
        gap=card.evaluate("e=>e.lastElementChild.getBoundingClientRect().top-e.lastElementChild.previousElementSibling.getBoundingClientRect().bottom")
        print(i,gap)
        assert gap>=8 and card.evaluate('e=>e.scrollWidth<=e.clientWidth')
        path=out/f'0{i}.png'
        card.screenshot(path=path)
        assert struct.unpack('>II',path.read_bytes()[16:24])==(1080,1440)
    browser.close()


