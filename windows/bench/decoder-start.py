"""Offline timing of a fresh Windows decoder. No microphone, playback or controller."""
import ctypes as ct
import json
import runpy
import sys
import time
from array import array
from pathlib import Path

# The same model digest check, isolated scratch root and below-normal
# priority as the grammar probes. Each invocation creates a fresh process.
env = runpy.run_path(str(Path(__file__).with_name("grammar-probe.py")))
folder, scratch = env["folder"], env["scratch"]
bind, ptr, string = env["bind"], env["ptr"], env["string"]
reader = bind("recognizer_new", ptr, ptr, ct.c_float)
partial = bind("recognizer_partial_result", string, ptr)
result = bind("recognizer_result", string, ptr)
mode = sys.argv[1] if len(sys.argv) in (2, 3) else ""
endpoints = sys.argv[2:] == ["--endpoints"]
if sys.argv[2:] and not endpoints:
    raise SystemExit("Expected --endpoints after mode")
variant, _, stimulus = mode.partition("-")
if variant in ("noise", "pulse", "silence") and not stimulus:
    variant, stimulus = "new", variant
stimulus, _, count = stimulus.partition("-")
frames = int(count or 60)
if not 1 <= frames <= 80:
    raise SystemExit("Expected 1..80 packets")
if not (mode == "base" or variant in ("new", "reuse", "reset") and
        stimulus in ("silence", "noise", "pulse", "phrase")):
    raise SystemExit("Expected base or new/reuse/reset followed by -silence/-noise/-pulse/-phrase")


class Memory(ct.Structure):
    _fields_ = [("size", ct.c_ulong), ("faults", ct.c_ulong),
                ("peak", ct.c_size_t), ("resident", ct.c_size_t),
                ("other", ct.c_size_t * 6), ("private", ct.c_size_t)]


read_memory = ct.WinDLL("psapi").GetProcessMemoryInfo
read_memory.argtypes = [ptr, ct.POINTER(Memory), ct.c_ulong]
process = env["kernel"].GetCurrentProcess()


def sample():
    info = Memory()
    info.size = ct.sizeof(info)
    if not read_memory(process, ct.byref(info), info.size):
        raise OSError("Cannot measure test process")
    return (time.perf_counter_ns() // 1000000, time.process_time_ns() // 1000000,
            info.faults, info.resident // 1024, info.private // 1024)


def elapsed(a, b):
    return tuple(y - x for x, y in zip(a, b))


def signal():
    if stimulus == "silence":
        return bytes(frames * 1600)
    if stimulus == "phrase":
        return (scratch / "voice-fix/1.pcm").read_bytes()
    state = 17
    samples = array("h")
    for i in range(16000 * 3):
        state = (state * 1664525 + 1013904223) & 0xffffffff
        noise = (state >> 20) - 2048
        if stimulus == "noise":
            samples.append(noise)
        else:
            # Deterministic bursts at different periods. No stored words.
            period = (122, 94, 80, 70)[i // 2000 % 4]
            samples.append(0 if i % 4000 < 800 else (8000 if i % period < 8 else -600) + (noise >> 3))
    return samples.tobytes()


def create():
    rec = reader(model, 16000)
    if not rec:
        raise RuntimeError("Cannot create recognizer")
    env["words"](rec, 1)
    return rec


def measure(rec, tag, clip, finish=False, endpoint=0):
    durations = []
    finals = []
    begin = sample()
    for i in range(0, len(clip), 1600):
        data = clip[i:i+1600]
        before = sample()
        state = env["accept"](rec, data, len(data))
        delta = elapsed(before, sample())
        if state < 0:
            raise RuntimeError("Vosk rejected a test packet")
        packet = i // 1600 + 1
        durations.append(delta[0])
        if delta[0] >= 90:
            print("slow", tag, packet, *delta, flush=True)
        if state:
            finals.append(json.loads(result(rec))["text"].replace(" ", ""))
        elif packet == endpoint:
            start_final = sample()
            finals.append(json.loads(env["final"](rec))["text"].replace(" ", ""))
            print("force", tag, packet, *elapsed(start_final, sample()), flush=True)
        else:
            partial(rec)
    if finish:
        if variant == "reset":
            bind("recognizer_reset", None, ptr)(rec)
        else:
            clean = json.loads(env["final"](rec))["text"]
            if stimulus == "silence" and (finals or clean):
                raise RuntimeError("Unexpected nonempty warm-up result")
    print("summary", tag, *elapsed(begin, sample()), "max", max(durations), "finals",
          finals if not finish else len(finals), flush=True)


print("mode", mode, "metrics wallMs cpuMs faults residentKiB privateKiB", flush=True)
start = sample()
model = env["new"](str(folder / "vosk-model-small-cn-0.22").encode("mbcs"))
if not model:
    raise SystemExit("Model failed to load")
rec = None
try:
    rec = create()
    print("load", *elapsed(start, sample()), flush=True)
    if mode != "base":
        measure(rec, "warm", signal(), True)
        if variant == "new":
            env["dispose"](rec)
            rec = None
            rec = create()
    pcm = (scratch / "rc-browser/0.pcm").read_bytes()
    if len(pcm) != 56584 or env["hashlib"].sha256(pcm).hexdigest() != "fd8ec5a8b58d2275e29482afa01af48024d3ea48c883126b5a52958a752ee63b":
        raise SystemExit("Browser fixture has changed")
    clip = bytes(24 * 1600) + pcm + bytes(40 * 1600 + (-len(pcm)) % 1600)
    if endpoints:
        for pos in ("first", "second", "third"):
            measure(rec, pos, clip, endpoint=76)  # about 830 ms after the fixture
    else:
        for iteration in ("first", "second"):
            measure(rec, iteration, clip)
finally:
    if rec:
        env["dispose"](rec)
    env["release"](model)
