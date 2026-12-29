"""Screen noise suppression on synthetic Windows speech. No controller or audio device."""
import ctypes as ct
import json
from pathlib import Path
import runpy
import sys
import time

env = runpy.run_path(str(Path(__file__).with_name("grammar-probe.py")))
import numpy as np

bind, ptr, string = env["bind"], env["ptr"], env["string"]
create = bind("recognizer_new", ptr, ptr, ct.c_float)
partial = bind("recognizer_partial_result", string, ptr)
result = bind("recognizer_result", string, ptr)
window = np.sin((np.arange(256) + .5) * np.pi / 256)
positions = np.arange(-128, 800, 128)[:, None] + np.arange(256)
inside = (positions >= 0) & (positions < 800)
mirror = np.minimum(positions % 1600, 1599 - positions % 1600)


def packets(clips, mode):
    # Match the 50 ms packet path in SpeechFloorFilter, using NumPy FFT
    # only to screen experiments. Recheck decisions in the C# worker.
    learned = remaining = floor = noise = 0
    for label, audio in clips:
        frames = []
        for packet in np.frombuffer(audio, dtype="<i2").reshape(-1, 800).astype(float):
            rms = np.sqrt(np.mean(packet ** 2))
            peak = np.abs(packet).max()
            if remaining:
                remaining -= 800
                if not remaining:
                    learned = floor = noise = 0
            stable = 205 <= rms < 320 and peak < 600
            if stable:
                if abs(rms - floor) > .12 * floor:
                    learned = remaining = noise = 0
                learned = min(16000, learned + 800)
                floor += (rms - floor) * 800 / learned
                if learned >= 6400:
                    remaining, noise = 48000, floor ** 2
            else:
                learned = 0
                if rms < 150 and peak < 450:
                    remaining = floor = noise = 0
            if remaining:
                spectrum = np.fft.rfft(packet[mirror] * window)
                p = np.abs(spectrum) ** 2
                padded = np.pad(p, ((0, 0), (1, 1)), mode="edge")
                band = padded[:, :-2] + p + padded[:, 2:]
                gain = np.maximum(.2, 1 - 384 * noise / np.maximum(1, band))
                mix = {"light": .25, "mild": .5, "spectrum": 1.,
                       "background": .75 if stable else .25, "speech": .25 if stable else .75,
                       "adaptive": min(.75, .25 + .5 * noise / max(1, rms ** 2))}[mode]
                wave = np.fft.irfft(spectrum * ((1 - mix) + mix * gain)) * window
                packet = np.bincount(positions[inside], wave[inside], minlength=800)
            frames.append((packet.clip(-32768, 32767).astype("<i2").tobytes(), rms, peak))
        yield label, frames


def inspect(model, clips, mode):
    reader = create(model, 16000)
    if not reader:
        raise RuntimeError("No recognizer")
    env["words"](reader, 1)
    try:
        stationary = mode in ("restart", "boundary", "stable", "soft", "zero", "spaced", "half")
        alternate = stationary or mode in ("finish", "idle", "hush", "short", "long", "steady", "early")
        idle = None
        floor = 0
        quiet, last = 0, ""
        for label, frames in packets(clips, "light" if alternate else mode):
            history, finals = [], []
            skipped = 0
            started = time.perf_counter()
            for i, (data, rms, peak) in enumerate(frames):
                quiet = quiet + 50 if rms < 110 and peak < 650 else 0
                # Diagnostic only. Never skip input in the live recognizer.
                if idle is not None and stationary:
                    if 205 <= rms < 320 and peak < 600 and (not idle or abs(rms - floor) <= floor * .12):
                        idle += 50
                        floor += (rms - floor) * 50 / min(1000, idle)
                        if mode in ("boundary", "restart") and idle == 1500:
                            if mode == "restart":
                                bind("recognizer_reset", None, ptr)(reader)
                            elif json.loads(env["final"](reader))["text"].strip():
                                raise RuntimeError("Nonempty boundary")
                        if mode in ("soft", "zero") and idle > 600:
                            data = (np.frombuffer(data, dtype="<i2") * (.03 if mode == "soft" else 0)).astype("<i2").tobytes()
                        if ((mode == "stable" and idle > 1800) or
                                (mode == "spaced" and idle > 600 and idle % 150 != 0) or
                                (mode == "half" and idle > 600 and idle % 100 != 0)):
                            skipped += 50
                            continue
                    else:
                        idle = None
                elif idle is not None and mode == "steady":
                    if 205 <= rms < 320 and peak < 600 and (not idle or abs(rms - floor) <= floor * .12):
                        idle += 50
                        floor += (rms - floor) * 50 / min(1000, idle)
                        if idle > 450:
                            skipped += 50
                            continue
                    else:
                        idle = None
                elif idle is not None:
                    level = np.frombuffer(data, dtype="<i2").astype(float)
                    if np.abs(level).max() < 600 and np.mean(level ** 2) < 320 ** 2:
                        idle += 50
                        if mode in ("short", "long") and idle > (450 if mode == "short" else 1200):
                            continue
                        if mode in ("idle", "hush"):
                            data = (level * (.1 if mode == "idle" else .5)).astype("<i2").tobytes()
                    else:
                        idle = None
                state = env["accept"](reader, data, len(data))
                if state < 0:
                    raise RuntimeError("PCM rejected")
                text = "" if state else json.loads(partial(reader))["partial"].replace(" ", "")
                force = mode == "early" and quiet >= 600 and text == last and text in ("打开设置", "打开帮助")
                if state or force:
                    quiet, last = 0, ""
                    data = json.loads(env["final"](reader) if mode == "finish" or force else result(reader))
                    if data["text"]:
                        if alternate:
                            idle = 0
                        score = min(w["conf"] for w in data["result"])
                        finals.append("%s%s/%.4f@%d" % ("forced:" if force else "",
                                      data["text"].replace(" ", ""), score, (i + 1) * 50 - 1200))
                else:
                    if text:
                        last = text
                    if text:
                        idle = None
                    if text and (not history or history[-1] != text):
                        history.append(text)
            print("mode=%s case=%s partials=%s final=%s skippedMs=%d elapsedMs=%d" %
                  (mode, label, "|".join(history), "|".join(finals), skipped, 1000 * (time.perf_counter() - started)), flush=True)
    finally:
        env["dispose"](reader)


if __name__ == "__main__":
    if len(sys.argv) < 3 or sys.argv[1] not in ("controls", "mentions", "mixed", "gaps"):
        raise SystemExit("Expected controls, mentions, mixed or gaps followed by filter modes")
    clips = []
    if sys.argv[1] == "gaps":
        clips = list(env["noisy_clips"]({9: 0, 57: 200, 105: 450, 153: 650, 201: 750}))
    if sys.argv[1] in ("mixed", "controls"):
        ids = [1056, 1092, 1260, 1428]
        if sys.argv[1] == "mixed":
            ids.extend([1762, 1834, 1870, 1872])
        clips = list(env["noisy_clips"]({i: 0 for i in ids}, "voice-fix"))
    if sys.argv[1] in ("mixed", "mentions"):
        clips.extend(env["noisy_clips"]({i: 0 for i in range(49, 65)}, "rc-mic"))
    model = env["new"](str(env["folder"] / "vosk-model-small-cn-0.22").encode("mbcs", errors="strict"))
    if not model:
        raise RuntimeError("Missing acoustic model")
    try:
        for mode in sys.argv[2:]:
            inspect(model, clips, mode)
    finally:
        env["release"](model)
