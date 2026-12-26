from playwright.sync_api import sync_playwright
from pathlib import Path
import os
root=Path(__file__).resolve().parents[2]
scratch=root/'.scratch'/'report'
scratch.mkdir(parents=True,exist_ok=True)
for key in ('TEMP','TMP','TMPDIR'):
    os.environ[key]=str(scratch)
d=root/'archive'/'media'/'share-20261226'
with sync_playwright() as pw:
    b=pw.chromium.launch(channel='msedge',headless=True,timeout=120000,args=['--disable-background-networking','--disable-gpu'])
    p=b.new_page(viewport={'width':1080,'height':1440},offline=True)
    p.set_default_timeout(120000)
    p.goto((d/'report.html').as_uri())
    import base64
    session=p.context.new_cdp_session(p)
    assert p.locator('article').count()==5
    for i,card in enumerate(p.locator('article').all()):
        assert card.evaluate('(a)=>a.querySelector("footer").offsetTop > a.querySelector("p").offsetTop+a.querySelector("p").offsetHeight && a.querySelector("img").naturalWidth>0')
        clip=dict(x=0,y=i*1440,width=1080,height=1440,scale=1)
        data=session.send('Page.captureScreenshot',dict(clip=clip,captureBeyondViewport=True))
        (d/f'{i+1:02}.png').write_bytes(base64.b64decode(data['data']))
        print(i+1,flush=True)
    if (d/'06.html').exists():
        p.goto((d/'06.html').as_uri())
        assert p.locator('footer').bounding_box()['y']+p.locator('footer').bounding_box()['height']<1430
        p.screenshot(path=d/'06.png')
    release=d.parent/'share-0810'
    if (release/'report.html').exists():
        p.goto((release/'report.html').as_uri())
        footer=p.locator('footer').bounding_box()
        assert footer['y']+footer['height']<1420
        p.screenshot(path=release/'联测结果.png')
    b.close()
