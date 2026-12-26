"""Build a public summary only from an archived, verified DSH session."""
import hashlib, json, re, sys, zipfile
from datetime import datetime
from pathlib import Path
from playwright.sync_api import sync_playwright
pid=int(sys.argv[1])
project=Path(__file__).resolve().parents[2]
root=project/"archive"/"media"
file,=(project/"test-output"/"host").glob(f'host-*-{pid}.json')
run=json.loads(file.read_text())
data=file.with_suffix('.log').read_bytes()
assert hashlib.sha256(data).hexdigest()==run['logSha256']
assert run['passed'] and run['results']==dict(revision=True,interrupt=True,chain=True)
log=data.decode()
def extract(pattern):
    value,=re.findall(pattern,log)
    return value
def stamp(event):
    return datetime.strptime(extract(r'([\d:.]+) '+event),'%H:%M:%S.%f')
a=int(extract(r'capture pause ms=(\d+) decoder held'))
b=int(extract(r'concurrent pause=True ms=(\d+)'))
code=run['modelCode']
assert re.fullmatch(r'\d{6}',code)
delta=(stamp('chain final ')-stamp('chain action done 打开设置')).total_seconds()
assert delta>0 and 'voice stale ignored' in log and 'cancel dropped queued capture' in log
version=run['version']
assert re.fullmatch(r'0\.8\.\d+',version)
out=root/('share-'+file.stem)
out.mkdir(exist_ok=True)
cards=[
('识别卡住了，','喊停还有用吗？',f'{a}','毫秒','故意卡住第一轮识别，任务仍能暂停。',[(f'{b} 毫秒','上一句还在复核时，再说“停止”'),('没有误停','单个短促脉冲后，任务保持运行'),('没有补执行','取消后再放行识别，旧指令失效')],'从送入合成音频到检测到暂停。每种场景各测一次。'),
('话还没说完，','设置已经打开了。',f'{delta:.2f}','秒','打开设置比收到完整转写早了这么久。',[('第一步','切换到测试窗口“蓝色画板”'),('第二步','进入设置，页面随机生成编号'),('第三步',f'模型一次读对编号 {code}')],'同一次启动，跨两个测试窗口。用日志时间差计算。')]
with sync_playwright() as p:
    browser=p.chromium.launch(channel='msedge',headless=True,args=['--disable-background-networking','--disable-gpu'])
    page=browser.new_page(viewport={'width':1080,'height':1440},offline=True)
    for i,(one,two,num,unit,sub,rows,foot) in enumerate(cards,1):
        items=''.join(f'<div><strong>{label}</strong>{text}</div>' for label,text in rows)
        page.set_content(f"""<!doctype html><meta charset=utf-8><style>
        *{{box-sizing:border-box}}body{{margin:0;padding:72px;background:#12181f;color:#f8f7f1;font:32px 'Microsoft YaHei';}}
        header,strong,em{{color:#adf2cd}}header{{font:600 28px Arial;letter-spacing:2px}}
        h1{{margin:74px 0 50px;font-size:88px;line-height:1.24;letter-spacing:-3px}}
        section{{border-radius:42px;background:#adf2cd;color:#13251f;padding:38px 46px;margin:0 0 60px;font-weight:600}}
        b{{font:700 150px Arial;letter-spacing:-7px;margin-right:24px}}section span{{font-size:48px}}
        div{{border-top:1px solid #42535a;line-height:100px}}strong{{display:inline-block;width:248px}}
        footer{{position:absolute;bottom:62px;color:#b5c2ca;font-size:25px;line-height:1.8}}
        </style><header>DSH　/　SKYDIVE　　 WINDOWS　{version}　　　 0{i}　/　02</header>
        <h1>{one}<br>{two}</h1><section><b>{num}</b><span>{unit}</span><br>{sub}</section>
        {items}<footer>{foot}<br>独立开发 · 合成中文语音 · DSH 实测日志整理 · 未测真人麦克风</footer>""")
        assert page.evaluate("document.querySelector('div:last-of-type').getBoundingClientRect().bottom < document.querySelector('footer').getBoundingClientRect().top && [...document.body.children].every(x=>x.scrollWidth<=x.clientWidth)")
        page.screenshot(path=out/f'{i}.png')
    browser.close()
(out/'配文.txt').write_text(f"""识别卡住时，桌面助手还能听我喊停吗？

我给 DeepSeek Harness 做的 Skydive 风格助手，这次把收音和识别拆开了。电脑忙的时候，先暂停动作，再等识别结果。

重启 DSH 后，故意让识别线程等着，从送入“停止”的合成音频到检测到暂停，用了 {a} 毫秒。上一句还在复核时再喊停，测到 {b} 毫秒。各测一次，真人环境的延迟还要另测。

同一轮还试了边说边执行。它切到另一个测试窗口，打开设置，比整句转写完成早了 {delta:.2f} 秒。模型一次读对随机编号 {code}。

Windows {version} · 独立开发 · 图片由实测日志整理
#桌面自动化 #DeepSeek #独立开发""",encoding='utf-8-sig')
with zipfile.ZipFile(root/f'Skydive-XHS-{file.stem}.zip','w',zipfile.ZIP_DEFLATED) as z:
    for name in ['1.png','2.png','配文.txt']:z.write(out/name,name)
print(out)
