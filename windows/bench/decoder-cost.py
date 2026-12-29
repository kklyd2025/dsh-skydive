"""Time isolated native calls on synthetic frames. Never open an audio device."""
import hashlib
import json
from pathlib import Path
import runpy
import shutil
import tempfile
import time

source = runpy.run_path(str(Path(__file__).with_name("floor-onset.py")))
trial, env = source["trial"], source["env"]
timer = time.perf_counter_ns
prefix = "vosk-model-small-cn-0.22/"


def measure(model, name, frames):
    reader = trial["create"](model, 16000)
    if not reader:
        raise RuntimeError("Cannot start isolated recognizer")
    try:
        env["words"](reader, 1)
        costs, outputs, partials = [], [], []
        for i, (pcm, _, _) in enumerate(frames, 1):
            start = timer()
            state = env["accept"](reader, pcm, len(pcm))
            accepted = timer()
            if state not in (0, 1):
                raise RuntimeError("Native decoder error")
            raw = (trial["result"] if state else trial["partial"])(reader)
            fetched = timer()
            data = json.loads(raw)
            word = data["text" if state else "partial"].replace(" ", "")
            parsed = timer()
            costs.append(((accepted-start)/1e6, (fetched-accepted)/1e6, (parsed-fetched)/1e6))
            if word and state:
                outputs.append((i, word, min((v["conf"] for v in data.get("result", [])), default=0)))
            elif word and (not partials or partials[-1][1] != word):
                partials.append((i, word))
        peak = max(range(len(costs)), key=lambda i: sum(costs[i]))
        print(json.dumps(dict(sample=name, packets=len(costs), peak=peak+1,
            peakMs=[round(x, 3) for x in costs[peak]],
            totalMs=[round(sum(x), 3) for x in zip(*costs)],
            first=partials[:1], finals=outputs), ensure_ascii=False), flush=True)
    finally:
        env["dispose"](reader)


def main():
    samples = {}
    for name, _, noisy in source["clips"]():
        if name in ("rc-web-search/0", "voice-fix/0", "rc-browser/0", "rc-revision/6", "rc-revision/11"):
            print(name, hashlib.sha256(noisy).hexdigest())
            samples[name] = next(trial["packets"]([(0, noisy)], "light"))[1]
    # Copy only the manifest-verified model data, once for all profiles.
    # Generate a separate configuration inside the disposable directory.
    with tempfile.TemporaryDirectory(dir=env["scratch"], prefix="decoder-cost-") as root:
        for relative, _, digest in env["entries"]:
            if not relative.startswith(prefix):
                continue
            target = Path(root) / relative[len(prefix):]
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(env["folder"] / relative, target)
            with target.open("rb") as f:
                if hashlib.file_digest(f, "sha256").hexdigest().upper() != digest:
                    raise RuntimeError("Copy mismatch")
        config = Path(root) / "conf/model.conf"
        default = config.read_bytes()
        if default.count(b"--max-active=5000") != 1:
            raise RuntimeError("Unexpected default")
        for limit in (5000, 1800, 900, 5000):
            config.write_bytes(default.replace(b"--max-active=5000", f"--max-active={limit}".encode()))
            started = timer()
            model = env["new"](root.encode("mbcs"))
            if not model:
                raise RuntimeError("Model failed")
            try:
                print("maxActive", limit, "loadMs", round((timer()-started)/1e6), flush=True)
                for name in ("rc-web-search/0", "voice-fix/0", "rc-browser/0", "rc-revision/6", "rc-revision/11"):
                    measure(model, name, samples[name])
            finally:
                env["release"](model)


if __name__ == "__main__":
    main()
