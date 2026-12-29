"""Compare acoustic review vocabularies on synthetic PCM. No controller or audio device."""
import ctypes as ct
from array import array
import hashlib
import json
import os
from pathlib import Path
import re
import sys

root = Path(__file__).resolve().parents[2]
scratch = root / ".scratch"
folder, = (scratch / "voice-fix").glob("*/vosk-cn-022")
if folder.resolve() != folder:
    raise SystemExit("Unexpected model directory")
os.environ.update(TEMP=str(scratch), TMP=str(scratch), TMPDIR=str(scratch), OPENBLAS_NUM_THREADS="1")
kernel = ct.WinDLL("kernel32", use_last_error=True)
kernel.GetCurrentProcess.restype = ct.c_void_p
kernel.SetPriorityClass.argtypes = [ct.c_void_p, ct.c_uint]
if not kernel.SetPriorityClass(kernel.GetCurrentProcess(), 0x4000):
    raise ct.WinError(ct.get_last_error())
manifest = (root / "windows/VoiceDownload.cs").read_text(encoding="utf-8")
entries = re.findall(r'\{"([^"]+)",new VoiceFile\((\d+),"([0-9A-F]{64})"\)\}', manifest)
if len(entries) != 17:
    raise SystemExit("Recheck voice file manifest")
for relative, size, digest in entries:
    target = folder / relative
    if target.resolve() != target or target.stat().st_size != int(size):
        raise SystemExit(f"Unexpected path or size: {relative}")
    with target.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest().upper() != digest:
            raise SystemExit(f"Unexpected hash: {relative}")

library = ct.CDLL(str(folder / "libvosk.dll"))
ptr, integer, string = ct.c_void_p, ct.c_int, ct.c_char_p


def bind(name, result, *params):
    fn = getattr(library, "vosk_" + name)
    fn.argtypes = list(params)
    fn.restype = result
    return fn


bind("set_log_level", None, integer)(-1)
new = bind("model_new", ptr, string)
release = bind("model_free", None, ptr)
lookup = bind("model_find_word", integer, ptr, string)
grammar = bind("recognizer_new_grm", ptr, ptr, ct.c_float, string)
words = bind("recognizer_set_words", None, ptr, integer)
accept = bind("recognizer_accept_waveform", integer, ptr, string, integer)
final = bind("recognizer_final_result", string, ptr)
dispose = bind("recognizer_free", None, ptr)


def review(model, spec, clips, pad=True):
    reader = grammar(model, 16000, json.dumps(spec, ensure_ascii=False).encode())
    if not reader:
        raise ValueError("Missing recognizer")
    try:
        words(reader, 1)
        for pcm in clips:
            # One diagnostic final per 3 s clip, with a quiet tail.
            clip = (bytes(96000) + pcm + bytes(19200))[-96000:] if pad else pcm
            if accept(reader, clip, len(clip)) < 0:
                raise ValueError("Acoustic review failed")
            data = json.loads(final(reader))
            score = min((row["conf"] for row in data.get("result", [])), default=0)
            yield data["text"].replace(" ", "") + "/" + format(score, ".4f")
    finally:
        dispose(reader)


def draws(seed):
    # System.Random(int) from the Framework replay. Only for generating
    # deterministic PCM noise, one draw per sample even for a silent round.
    maximum = 2147483647
    table = [0] * 56
    last, current = 161803398 - seed, 1
    table[55] = last
    for i in range(1, 55):
        at = 21 * i % 55
        table[at] = current
        current, last = (last - current) % maximum, current
    for _ in range(4):
        for i in range(1, 56):
            table[i] = (table[i] - table[1 + (i + 30) % 55]) % maximum
    i, j = 0, 21
    while True:
        i = i % 55 + 1
        j = j % 55 + 1
        value = table[i] - table[j]
        if value < 0:
            value += maximum
        table[i] = value
        yield value


def noisy_clips(rounds, name="windows-rc"):
    directory = scratch / name
    # VoiceReplay uses a fixed three-item vocabulary for the basic set.
    count_labels = 3 if name == "voice-fix" else len((directory / "labels.txt").read_text(encoding="utf-8").splitlines())
    sizes = [((directory / f"{i}.pcm").stat().st_size + 1599) // 1600 for i in range(count_labels)]
    rng = draws(1729)
    for n in range(max(rounds)):
        index = n % count_labels
        count = (sizes[index] + 64) * 800
        if n + 1 not in rounds:
            for _ in range(count):
                next(rng)
            continue
        amplitude = [0, 140, 300, 480][n // count_labels % 4]
        audio = array("h", (directory / f"{index}.pcm").read_bytes())
        gap = rounds[n + 1]
        extra = draws(1729 + n)
        result = array("h")
        for i in range(count):
            sample = i - 24 * 800
            if gap and sample == 1300 * 16:
                result.extend(int(next(extra) / 2147483647 * (2 * amplitude + 1)) - amplitude
                              for _ in range(gap * 16))
            value = audio[sample] if 0 <= sample < len(audio) else 0
            value += int(next(rng) / 2147483647 * (2 * amplitude + 1)) - amplitude
            result.append(max(-32768, min(32767, value)))
        yield n + 1, result.tobytes()


def tails(model):
    source = (root / "windows/CorrectionReview.cs").read_text(encoding="utf-8")
    spec = json.loads(json.loads(re.search(r'const string correctionWords=(.*?);', source)[1]))
    # Natural endpoint times observed in the fast replay. Give a fresh
    # recognizer each 3 s window without ever changing a destination.
    ends = {93: 4600, 141: 4750, 189: 4900}
    for number, pcm in noisy_clips({93: 200, 141: 450, 189: 650}):
        end = ends[number]
        for ms in range(end, end - 401, -50):
            clip = pcm[(1200+ms-3000)*32:(1200+ms)*32]
            if len(clip) != 96000:
                raise ValueError("Truncated review")
            answer = next(review(model, spec, [clip], pad=False))
            print(f"round={number} shiftMs={end-ms} result={answer}", flush=True)
            if ms == end:
                competing = next(review(model, spec + ["补电"], [clip], pad=False))
                print(f"round={number} competing={competing}", flush=True)


def quiet(model):
    spec = ["静音", "禁烟", "戒烟", "建议", "经营", "简约", "践约", "别 静音",
            "不要 静音", "输入 静音", "点击 静音", "搜索 静音", "静音 设置", "[unk]"]
    source = (root / "windows/Offline.cs").read_text(encoding="utf-8")
    controls = json.loads(json.loads(re.search(r'const string controlWords=(.*?);', source)[1]))
    variants = [spec, controls + spec[1:-1], controls + ["禁烟", "戒烟"]]
    for number, pcm in noisy_clips({3: 0, 15: 0, 27: 0, 39: 0}):
        for end in (1800, 1950, 2050, 2150):
            # The paced C# run owns the actual endpoint.
            clip = pcm[(1200+end-3000)*32:(1200+end)*32]
            print(f"round={number} end={end}", *(next(review(model, v, [clip], pad=False)) for v in variants))
    labels = (scratch / "rc-near-mute/labels.txt").read_text(encoding="utf-8").splitlines()
    selection = {n: 0 for n in [1, 3, 4, 5, 6, 7, 8, 49, 51, 52, 53, 54, 55, 56]}
    for number, pcm in noisy_clips(selection, "rc-near-mute"):
        clip = pcm[350*32:3350*32]
        print(f"round={number} input={labels[(number-1)%16]}",
              *(next(review(model, v, [clip], pad=False)) for v in [controls, spec]))


def run(model):
    source = (root / "windows/Offline.cs").read_text(encoding="utf-8")
    controls = json.loads(json.loads(re.search(r'const string controlWords=(.*?);', source)[1]))
    near = "禁烟 戒烟 践约 简约 建议 经营 冠脉 关外".split()
    extra = ["别 静音", "不要 静音", "输入 静音", "点击 静音", "搜索 静音", "静音 设置"]
    short = ["关 麦", "请 关 麦", "请 你 关 麦", "请 您 关 麦", "不要 关 麦",
             "别 关 麦", "输入 关 麦", "点击 关 麦", "搜索 关 麦", "关 麦 按钮", "关 麦 设置"]
    candidates = ["关麦", "静音", "关闭", "麦克风", "关", "麦", "补电", "不对"] + near
    print("wordIds", " ".join(f"{term}={lookup(model, term.encode())}" for term in candidates), flush=True)
    labels, clips = [], []
    for name in ("rc-near-mute", "rc-short-mute"):
        directory = scratch / name
        for i, label in enumerate((directory / "labels.txt").read_text(encoding="utf-8").splitlines()):
            labels.append(label)
            clips.append((directory / f"{i}.pcm").read_bytes())
    variants = {"current": controls, "competing": controls + near + extra, "split": controls + near + extra + short}
    for key, spec in variants.items():
        missing = sorted({term for phrase in spec for term in phrase.split() if lookup(model, term.encode()) < 0})
        print(key, "missing=" + ",".join(missing), flush=True)
    results = {key: list(review(model, spec, clips)) for key, spec in variants.items()}
    for i, label in enumerate(labels):
        print(f"input={label}", " ".join(f"{key}={values[i]}" for key, values in results.items()))
    print(f"clips={len(clips)} grammars={len(variants)}")


if __name__ == "__main__":
    model = new(str(folder / "vosk-model-small-cn-0.22").encode("mbcs", errors="strict"))
    if not model:
        raise SystemExit("Missing acoustic model")
    try:
        if sys.argv[1:] == ["--tails"]:
            tails(model)
        elif sys.argv[1:] == ["--quiet"]:
            quiet(model)
        elif sys.argv[1:]:
            raise SystemExit("Expected no arguments, --quiet or --tails")
        else:
            run(model)
    finally:
        release(model)
