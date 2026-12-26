from pathlib import Path
import os
import sys
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[1]
scratch = root / ".scratch" / "report"
scratch.mkdir(parents=True, exist_ok=True)
for key in ("TEMP", "TMP", "TMPDIR"):
    os.environ[key] = str(scratch)
out = root / "test-output"
edition = sys.argv[1] if len(sys.argv)>1 else "0828"
assert edition in ("0828","0830","0831")
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel="msedge", headless=True,
        args=["--disable-background-networking", "--disable-gpu"])
    page = browser.new_page(viewport={"width":810, "height":1080}, device_scale_factor=4/3, offline=True)
    page.goto((out / f"Windows-{edition}.html").as_uri())
    assert page.locator("article").count() == 2
    for index, card in enumerate(page.locator("article").all(), 1):
        assert card.evaluate("el=>el.scrollWidth<=el.clientWidth && el.scrollHeight<=el.clientHeight")
        if edition == "0828":
            assert card.evaluate("el=>el.querySelector('img').naturalWidth>0")
        else:
            assert card.locator("div").count()==4 and card.locator("section strong").is_visible()
        print(index, card.bounding_box())
        assert card.bounding_box()["height"] == 1080
        card.screenshot(path=out / f"Windows-{edition}-{index}.png")
    browser.close()
