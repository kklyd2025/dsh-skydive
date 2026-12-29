"""Create project-local speech controls. No audio device is used."""
import base64
import hashlib
import io
import os
from pathlib import Path
import subprocess
import sys
import wave

root = Path(__file__).resolve().parents[2]
scratch = root / ".scratch"
if scratch.resolve() != scratch:
    raise SystemExit("Expected project scratch directory")
dest = scratch / "rc-mic"
labels = [
    "我的麦克风", "我麦克风", "玩具麦克风", "无线麦克风", "麦克风",
    "不要关闭麦克风", "请别关闭麦克风", "不要给我关闭麦克风", "打开麦克风",
    "检查麦克风", "输入关闭麦克风", "点击关闭麦克风", "搜索关闭麦克风",
    "关闭麦克风设置", "我想用麦克风", "输入我的麦克风",
]

if sys.argv[1:] == ["--corrections"]:
    dest = scratch / "rc-revision"
    labels = [
        "打开帮助不对改成打开设置", "打开设置不对改成打开首页",
        "打开首页不对改成打开帮助", "打开主页不对改成打开设置",
        "输入打开设置不对改成打开帮助", "搜索打开设置不对改成打开帮助",
        "不要打开设置不对改成打开帮助", "打开设置不要改成打开帮助",
        "打开设置不对不要打开帮助", "打开设置不对改成打开帮助然后停止",
        "打开设置不对改成打开帮助按钮", "打开设置然后打开帮助",
    ]
elif sys.argv[1:] == ["--short-mute"]:
    dest = scratch / "rc-short-mute"
    labels = [
        "关麦", "请关麦", "请你关麦", "请您关麦",
        "别关麦", "不要关麦", "输入关麦", "点击关麦",
        "搜索关麦", "关麦按钮", "关麦设置", "打开关麦设置",
    ]
elif sys.argv[1:] == ["--near-mute"]:
    dest = scratch / "rc-near-mute"
    labels = [
        "静音", "关闭麦克风", "禁烟", "戒烟", "践约", "简约", "建议", "经营",
        "冠脉", "关外", "别静音", "不要静音", "输入静音", "点击静音", "搜索静音", "静音设置",
    ]
elif sys.argv[1:] == ["--browser"]:
    dest = scratch / "rc-browser"
    labels = [
        "打开浏览器", "请帮我打开浏览器", "打开默认浏览器", "启动浏览器",
        "打开浏览器然后指出地址栏", "打开浏览器然后向下滚动", "别打开浏览器", "不要打开浏览器",
        "输入打开浏览器", "点击打开浏览器", "搜索打开浏览器", "关闭浏览器",
        "打开浏览器设置", "打开浏览器然后停止", "打开浏览器然后付款", "打开浏览器吗",
    ]
elif sys.argv[1:] == ["--web-search"]:
    dest = scratch / "rc-web-search"
    labels = [
        "用百度搜索上海天气", "用必应搜索青岛地铁", "打开浏览器搜索上海天气", "帮我上网搜一下青岛地铁",
        "用百度搜索杭州天气不对改成上海天气", "用浏览器搜索青岛地铁然后总结前三条",
        "不要用百度搜索上海天气", "输入用百度搜索上海天气", "搜索用必应搜索青岛地铁", "用百度搜索上海天气然后停止",
        "用百度搜索上海天气然后付款", "别用浏览器搜索青岛地铁",
    ]
elif sys.argv[1:]:
    raise SystemExit("Expected no arguments, --corrections, --short-mute, --near-mute, --browser or --web-search")

if not dest.exists():
    env = dict(os.environ, TEMP=str(scratch), TMP=str(scratch), TMPDIR=str(scratch), OPENBLAS_NUM_THREADS="1")
    request = b"".join(base64.b64encode(s.encode()) + b"\n" for s in labels)
    audio = subprocess.run(
        [sys.executable, "-I", "-B", "speak.py"], cwd=root, env=env, input=request,
        stdout=subprocess.PIPE, check=True,
        creationflags=subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS, timeout=90,
    ).stdout.splitlines()
    clips = []
    for phrase, line in zip(labels, audio, strict=True):
        with wave.open(io.BytesIO(base64.b64decode(line, validate=True))) as wav:
            if wav.getnchannels() != 1 or wav.getsampwidth() != 2:
                raise ValueError(phrase)
            rate, count = wav.getframerate(), wav.getnframes()
            pcm = memoryview(wav.readframes(count)).cast("h")
            import array
            clip = array.array("h", (pcm[i*rate//16000] for i in range(count*16000//rate)))
            if not clip or max(clip) < 1000:
                raise ValueError(phrase)
            clips.append(clip.tobytes())
    dest.mkdir()
    for i, clip in enumerate(clips):
        (dest / f"{i}.pcm").write_bytes(clip)
    (dest / "labels.txt").write_text("\n".join(labels) + "\n", encoding="utf-8")

if dest.resolve() != dest or (dest / "labels.txt").read_text(encoding="utf-8").splitlines() != labels:
    raise SystemExit("Unexpected fixture directory")
for i, phrase in enumerate(labels):
    clip = (dest / f"{i}.pcm").read_bytes()
    print(i, phrase, len(clip), hashlib.sha256(clip).hexdigest())
