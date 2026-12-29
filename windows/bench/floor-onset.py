"""Offline screening only. Use the isolated DLL and synthetic OnsetReplay fixtures."""
import hashlib
import json
from pathlib import Path
import runpy
import sys

trial = runpy.run_path(str(Path(__file__).with_name("noise-floor.py")))
env, np = trial["env"], trial["np"]


def clips():
    rng = env["draws"](1729)
    order = ["silence", "knock", "voice-fix/0", "voice-fix/1", "voice-fix/2",
             "rc-browser/0", "rc-browser/4", "rc-web-search/0", "rc-web-search/4",
             "rc-revision/0", "rc-revision/4", "rc-revision/5", "rc-revision/6",
             "rc-revision/8", "rc-revision/9", "rc-revision/11"]
    for name in order:
        raw = (env["scratch"] / (name + ".pcm")).read_bytes() if "/" in name else bytes(32000)
        data = np.frombuffer(raw, "<i2")
        padded = np.pad(data, (19200, 32000 + (-len(data)) % 800)).astype(np.int32)
        noise = np.fromiter((next(rng) * 961 // 2147483647 - 480 for _ in padded), dtype=np.int32)
        yield name, data, (padded + noise).clip(-32768, 32767).astype("<i2").tobytes()


def recognize(model, pcm, mode):
    reader = trial["create"](model, 16000)
    if not reader:
        raise RuntimeError("No isolated recognizer")
    try:
        env["words"](reader, 1)
        finals = []
        if mode.startswith("lead"):
            light, strong = [next(trial["packets"]([(0, pcm)], name))[1]
                             for name in ("light", "spectrum")]
            start = next((i for i, (_, _, peak) in enumerate(light) if peak >= 700), len(light))
            skip, count = divmod(int(mode[4:]), 100)
            start += skip
            frames = [strong[i] if start <= i < start + count else f for i, f in enumerate(light)]
        else:
            frames = next(trial["packets"]([(0, pcm)], mode))[1]
        for data, _, _ in frames:
            state = env["accept"](reader, data, len(data))
            if state < 0:
                raise RuntimeError("Decoder failed")
            if state:
                finals.append(json.loads(trial["result"](reader))["text"].replace(" ", ""))
            else:
                trial["partial"](reader)
        return "|".join(filter(None, finals))
    finally:
        env["dispose"](reader)


if __name__ == "__main__":
    model = env["new"](str(env["folder"] / "vosk-model-small-cn-0.22").encode("mbcs"))
    if not model:
        raise RuntimeError("Missing isolated decoder")
    try:
        for name, raw, pcm in clips():
            if name not in sys.argv[1:]:
                continue
            digest = hashlib.sha256(pcm).hexdigest()
            if name == "rc-revision/4" and digest != "4401be07060e0ee4852150a5d86fd581a2126aeecf299b0ffc03cd204560ded8":
                raise ValueError("Different noise or fixture")
            print(name, digest, flush=True)
            modes = ("lead112", "lead212") if "--delay" in sys.argv else ("lead4", "lead12", "lead20") if "--lead" in sys.argv else (
                "light", "background", "adaptive", "mild", "spectrum")
            for mode in modes:
                print(mode, recognize(model, pcm, mode), flush=True)
    finally:
        env["release"](model)
