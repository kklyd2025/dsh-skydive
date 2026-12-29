"""Compare prefix recognition using existing synthetic clips. No device or host."""
from array import array
from hashlib import sha256
import json
from pathlib import Path
import runpy
import sys
from time import perf_counter

api = runpy.run_path(str(Path(__file__).with_name("grammar-probe.py")))
root = api["scratch"]
lexicon = "输入 搜索 查找 填写 打开 选择 进入 设置 帮助 主页 首页 不要 别 取消 停止 暂停 不 对 改 成 说 错 了 我 要 书目 说过 否则 部队 然后 点击 [unk]".split()


def samples():
    rng = api["draws"](1729)
    names = ["silence", "knock", "voice-fix/0", "voice-fix/1", "voice-fix/2", "rc-browser/0",
             "rc-browser/4", "rc-web-search/0", "rc-web-search/4", "rc-revision/0", "rc-revision/4"]
    for name in names:
        n = (root / (name + ".pcm")).stat().st_size if "/" in name else 32000
        if name == names[-1]:
            break
        for _ in range(((n + 1599) // 1600 + 64) * 800):
            next(rng)
    for i in [4, 5, 6, 7, 8, 9, 10, 11, 0, 1, 2, 3, -1]:
        name = f"rc-revision/{i}" if i >= 0 else "voice-fix/0"
        raw = (root / (name + ".pcm")).read_bytes()
        clean = bytes(38400) + raw + bytes((-len(raw)) % 1600 + 64000)
        for amplitude in (0, 480):
            pcm = clean
            if amplitude:
                pcm = array("h", (max(-32768, min(32767, x + int(next(rng) / 2147483647 * 961) - 480))
                                  for x in array("h", clean))).tobytes()
            if i == 4 and amplitude:
                assert sha256(pcm).hexdigest().upper() == "4401BE07060E0EE4852150A5D86FD581A2126AEECF299B0FFC03CD204560DED8"
            floor, high = 90, 0
            for pos in range(0, len(pcm), 1600):
                rms = (sum(x*x for x in array("h", pcm[pos:pos+1600])) / 800)**.5
                if rms > max(340, 3.5*floor):
                    high += 1
                    if high == 2:
                        break
                else:
                    high = 0
                    floor = .95*floor + .05*rms
            yield name, amplitude, pos//32+50-1200, pcm[pos-8000:pos+40000], pcm[:19200]


def filters(clip, idle):
    import numpy as np
    yield "raw", clip
    for width in [256, 512]:
        hop = width//2
        win = np.sin((np.arange(width)+.5)*np.pi/width)
        def spectrum(data):
            return np.fft.rfft(np.lib.stride_tricks.sliding_window_view(data, width)[::hop]*win)
        floor = np.mean(abs(spectrum(np.frombuffer(idle, dtype="<i2"))) ** 2, axis=0)
        data = np.pad(np.frombuffer(clip, dtype="<i2"), width, mode="reflect")
        frames = spectrum(data)
        ratio = abs(frames)**2 / np.maximum(1, floor)
        for rule in ["wiener", "subtract", "smooth"]:
            if rule == "wiener":
                gain = ratio/(ratio+2)
            elif rule == "subtract":
                gain = np.maximum(.08, 1-1.5/np.maximum(ratio, .001))
            else:
                snr = np.maximum(.1, ratio-1)
                for k in range(1, len(snr)):
                    snr[k] = .8*snr[k-1]+.2*snr[k]
                gain = snr/(1+snr)
            out = np.zeros(len(data))
            for k, chunk in enumerate(np.fft.irfft(frames*gain)*win):
                out[k*hop:k*hop+width] += chunk
            yield rule+str(width), out[width:-width].clip(-32768,32767).astype("<i2").tobytes()


def decode(model, clip, vocabulary):
    if vocabulary:
        reader = api["grammar"](model, 16000, json.dumps(vocabulary, ensure_ascii=False).encode())
    else:
        reader = api["bind"]("recognizer_new", api["ptr"], api["ptr"], api["ct"].c_float)(model, 16000)
    if not reader:
        raise RuntimeError("Recognizer unavailable")
    try:
        api["words"](reader, 1)
        if api["accept"](reader, clip, len(clip)) < 0:
            raise RuntimeError("Decode failed")
        rows = json.loads(api["final"](reader)).get("result", [])
        return ",".join(f"{r['word']}/{r['conf']:.2f}" for r in rows)
    finally:
        api["dispose"](reader)


if __name__ == "__main__":
    model = api["new"](str(api["folder"] / "vosk-model-small-cn-0.22").encode("mbcs", errors="strict"))
    if not model:
        raise RuntimeError("Model unavailable")
    try:
        print("missing", [w for w in lexicon if api["lookup"](model, w.encode()) < 0])
        for name, amplitude, onset, clip, idle in samples():
            if sys.argv[1:] == ["--filters"]:
                if amplitude and name.split("/")[-1] in ["4","5","6","0"]:
                    for mode, audio in filters(clip, idle):
                        print(name, amplitude, mode, decode(model, audio, lexicon), flush=True)
                continue
            start = perf_counter()
            unrestricted = decode(model, clip, None)
            middle = perf_counter()
            constrained = decode(model, clip, lexicon)
            print(name, amplitude, onset, unrestricted, constrained,
                  round(1000*(middle-start)), round(1000*(perf_counter()-middle)), flush=True)
    finally:
        api["release"](model)
