"""Render a public, allowlisted summary of one archived DSH host run."""
from pathlib import Path
import hashlib, json, os, re, sys, zipfile
from playwright.sync_api import sync_playwright

project=Path(__file__).resolve().parents[2]
host=project/'test-output'/'host'
os.chdir(project/'archive'/'media')
pid = int(sys.argv[1])
base, = [p.with_suffix('') for p in host.glob(f'host-*-{pid}.json')]
run = json.loads(base.with_suffix('.json').read_text('utf-8'))
data = base.with_suffix('.log').read_bytes()
assert hashlib.sha256(data).hexdigest() == run['logSha256']
version = run['version']
assert run['pid'] == pid and version in ('0.8.12','0.8.13','0.8.14','0.8.15','0.8.16') and run['suite']=='release-note'
tag = version.replace('.','')
assert base.name == f'host-{tag}-{pid}'
assert len(run['results']) == 11 and run['results']['marks'] and run['results']['chain']
failed = [k for k,v in run['results'].items() if not v]
assert failed in ([],['selection']) and run['passed'] == (not failed)
outcome = '本轮 11/11 通过。此前三轮在三窗口填写时暂停，原因仍在排查。' if not failed else '本轮 10/11 通过。三窗口填写在核对第一处后暂停，没有继续写入第二处。'
if failed:
    assert 'case error selection missing batch preview 1 已暂停 · 已核对 1 处' in data.decode()
code = run['modelCode']
assert re.fullmatch(r'[0-9]{6}',code)
lines = iter(data.decode().splitlines())
def at(key):
    for line in lines:
        if line[13:].startswith(key):
            assert re.fullmatch(r'\d\d:\d\d:\d\d\.\d{3}',line[:12])
            return line[:12]
    raise ValueError(key)

focus=[]
if version in ('0.8.13','0.8.14','0.8.15','0.8.16') and not failed:
    at('case start selection')
    focus=[
        (at('batch focus handoff no write'),'切到另一窗口，未写入'),
        (at('batch paused during write once next untouched'),'暂停时没有动下一处'),
        (at('batch resume and cancel verified'),'恢复再取消，未重复追加'),
        (at('batch original foreground verified'),'核对原窗口仍在前台'),
        (at('batch later mutation blocked'),'保留手动修改的内容'),
        (at('batch three windows two writes one tab verified'),'两处填写，设置页进入一次')]
    at('case finished selection')
    outcome='本轮 11/11 通过。首次联测 9/11，调整了焦点切换和验证方式后重新跑了整套。'
if version in ('0.8.14','0.8.15','0.8.16') and not failed:
    outcome='本轮 Windows 联测 11 项通过，包括语音打断、独立拖动和记事本切换。'
count=3 if focus else 2
at('case start marks')
if version in ('0.8.15','0.8.16'):
    at('dock edges expansion reopen avoidance mouse unchanged')
at('switch off verified four changes mouse unchanged')
voice = [
    (at('switch recognized 帮我打开它'),'“帮我打开它”'),
    (at('spoken switch waiting for approval'),'等待确认，开关仍然关闭'),
    (at('switch recognized 不对改成关掉它'),'“不对，改成关掉它”'),
    (at('spoken correction kept switch without write'),'核对原开关，无需操作'),
    (at('switch recognized 帮我打开它'),'再次要求打开'),
    (at('switch recognized 停止'),'“停止”'),
    (at('spoken stop cleared switch no write mouse unchanged'),'旧确认失效，开关保持关闭')]
timings=[]
if version in ('0.8.14','0.8.15','0.8.16') and focus:
    at('deliberate flight interrupted no write')
    raw,=re.findall(r'switch confirmation through readback ms=(\d+/\d+/\d+)',data.decode())
    at('switch confirmation through readback ms='+raw)
    at('three speeds verified mouse unchanged')
    timings=list(map(int,raw.split('/')))
    assert min(timings)>0 and timings[0]>=timings[2]+200
    count+=1
at('case finished marks')
chain = [
    (at('chain switch done 切换到蓝色画板 foreground=True'),'切换到蓝色画板'),
    (at('chain action done 打开设置'),'打开设置'),
    (at('chain final '),'收到完整转写'),
    (at('chain verified=True requests=1 row=当前页面编号 '+code),'模型答对编号 '+code)]
out=Path('share-'+tag)/str(pid)
out.mkdir(exist_ok=True,parents=True)
scratch=project/'.scratch'/'report'
scratch.mkdir(exist_ok=True,parents=True)
for name in ('TEMP','TMP','TMPDIR'):
    os.environ[name]=str(scratch)

sidebar=[]
if len(sys.argv)>2:
    assert version=='0.8.16' and count==4 and not failed
    sidebar_pid=int(sys.argv[2])
    assert sidebar_pid!=pid
    trace=(host/f'host-{tag}-sidebar-{sidebar_pid}.log').read_text('utf-8-sig').splitlines()
    patterns=[
        (f'BEGIN {sidebar_pid}','DSH 加载插件'),
        ('REQUEST show','侧栏请求显示'),
        (r'visible=True native=True size=[1-9]\d*x[1-9]\d*','系统确认浮窗可见'),
        ('REQUEST hide','侧栏请求隐藏'),
        (r'visible=False native=False size=\d+x\d+','系统确认浮窗已隐藏')]
    assert len(trace)==len(patterns)
    for line,(pattern,label) in zip(trace,patterns):
        match=re.fullmatch(r'(\d\d:\d\d:\d\d\.\d{3}) SIDEBAR '+pattern,line)
        assert match and (not sidebar or sidebar[-1][0]<=match[1])
        sidebar.append((match[1],label))
    count+=1

def card(n,title,rows,subtitle):
    events=''.join(f'<div><time>{stamp}</time>{event}</div>' for stamp,event in rows)
    return f"""<!doctype html><meta charset="utf-8"><style>
    *{{box-sizing:border-box}}body{{margin:0;background:#101829;color:#f4f6ff;font:35px 'Microsoft YaHei',sans-serif}}
    article{{width:1080px;height:1440px;padding:80px;background:radial-gradient(ellipse at top right,#254164,transparent 64%)}}
    header,div{{display:flex;align-items:center}}header{{justify-content:space-between;color:#94e6d7;font-size:30px}}
    h1{{font-size:83px;line-height:1.3;margin:65px 0 48px;letter-spacing:1px}}
    section{{background:#20304a;border-radius:34px;padding:25px 40px}}
    div{{height:83px;border-bottom:1px solid #ffffff20;font-size:36px;white-space:nowrap}}
    div:last-child{{border:0}}time{{color:#99efda;width:305px;font:35px Consolas,monospace}}
    p{{font-size:34px;color:#bcd1ee;line-height:1.6;margin:39px 0}}
    footer{{position:absolute;bottom:70px;width:920px;padding-top:27px;border-top:1px solid #ffffff35;font-size:27px;color:#b0bed2;line-height:1.65}}
    </style><article><header>DSH　/　Skydive　{version}<span>Windows　·　0{n} / 0{count}</span></header>
    <h1>{title}</h1><section>{events}</section><p>{subtitle}</p>
    <footer>独立开发插件　·　合成中文音频　·　受控测试窗口　·　单轮日志摘录<br>时间为本机事件记录时间。真人麦克风及 Mac 尚未实测。</footer></article>"""

cards=[
    card(1,'刚让它打开开关，<br>我又改口了。',voice,'两次请求都停在确认前。测试最后又尝试了一次旧确认，开关的变更次数没有增加。'),
    card(2,'整句还没转写完，<br>设置已经打开了。',chain,'这次没有预选窗口。助手切到测试画板，进入设置页一次，只调用了一次 DSH 模型。<br><br>'+outcome)]
if focus:
    cards.append(card(3,'确认后突然切窗，<br>它还会往里填吗？',focus,
        '测试程序在写入前切走窗口，这一笔没有写入。另一次测试中，输入框可能短暂抢走焦点，核对时已回到原窗口。'))
if timings:
    chart=[]
    for label,ms in zip(['谨慎','均衡','快速'],timings):
        width=round(ms/max(timings)*500)
        chart.append(f'<div style="height:155px"><span style="width:130px">{label}</span>'
            f'<span style="width:500px"><i style="display:block;background:#99efda;border-radius:13px;width:{width}px;height:26px"></i></span>'
            f'<span style="margin-left:auto;font:36px Consolas,monospace">{ms} ms</span></div>')
    page4=card(4,'同一个开关，<br>三档速度差多少？',[],
        '从确认执行到读回开关状态，每档测一次，包含光标移动和应用响应。<br><br>另一次测试在谨慎档移动途中按下停止，开关保持原状。')
    cards.append(page4.replace('<section></section>','<section>'+''.join(chart)+'</section>'))
if sidebar:
    cards.append(card(5,'点第二下，<br>浮窗收起来了吗？',sidebar,
        '测试自动点击了两次 DSH 侧栏按钮。<br>第二次点击后，应用和 Windows 都确认浮窗已隐藏。')
        .replace('合成中文音频　·　受控测试窗口　·　单轮日志摘录','单独重启测试　·　按钮事件测试　·　未用物理鼠标'))
with sync_playwright() as pw:
    browser=pw.chromium.launch(channel='msedge',headless=True,args=['--disable-background-networking','--disable-gpu'])
    page=browser.new_page(viewport={'width':1080,'height':1440},offline=True)
    for i,html in enumerate(cards,1):
        page.set_content(html)
        page.evaluate('document.fonts.ready')
        assert page.evaluate('''() => document.querySelector("p").getBoundingClientRect().bottom <
            document.querySelector("footer").getBoundingClientRect().top &&
            [...document.querySelectorAll("div")].every(d=>d.scrollWidth<=d.clientWidth)''')
        page.screenshot(path=out/f'0{i}.png')
    browser.close()
note=out/'配文.txt'
extra='图三是三个测试窗口之间的填写实测。确认后切窗会暂停，第二处内容被改动后也不会直接覆盖。\n\n' if focus else ''
if timings:
    extra+=f'图四记录同一开关从确认到核对结果的时间。谨慎、均衡、快速分别为 {timings[0]}、{timings[1]}、{timings[2]} 毫秒，各测一次。\n\n'
if sidebar:
    extra+='图五来自另一次重启。DSH 侧栏按钮自动触发开关，Windows 确认浮窗先显示、再隐藏。没有使用物理鼠标。\n\n'
note.write_text(f"""说完“帮我打开它”，我又改口了

我给 DeepSeek Harness 做了个 Skydive 风格的桌面助手。图一里开关原本就是关的。听到改口后，它重新读了一次状态，没有把开关点反。第二次喊停后，之前的确认也失效了。

图二是同一次启动里的另一段测试。它先切到蓝色画板并打开设置，完整转写随后才到。DSH 模型一次答对随机编号 {code}。

{extra}Windows {version} {outcome}

图片根据复测日志整理，使用合成中文音频、测试窗口、经典记事本和真实模型。真人麦克风和 Mac 体验待验证。独立开发，非官方。

#独立开发 #DeepSeek #桌面自动化 #AI助手""",encoding='utf-8-sig')
with zipfile.ZipFile(f'Skydive-XHS-{tag}-{pid}.zip','w',zipfile.ZIP_DEFLATED) as z:
    for file in [*(out/f'0{i}.png' for i in range(1,count+1)),note]:
        z.write(file,file.name)
