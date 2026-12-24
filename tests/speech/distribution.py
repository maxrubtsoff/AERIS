"""Check the published worker and laptop's existing models. No devices or network."""
import json
import os
import subprocess
from pathlib import Path
import sys
import time

sys.stdout.reconfigure(encoding="utf-8")
for key in list(os.environ):
    if key.startswith(("AERIS_", "DOTNET_")):
        del os.environ[key]
windows = Path(os.environ["SystemRoot"])
os.environ["PATH"] = os.pathsep.join(map(str, (windows / "System32", windows)))
os.environ["HF_HUB_OFFLINE"] = "1"
folder = (Path(sys.argv[1]) / "Speech").resolve(strict=True)
sys.path.insert(0, str(folder))
import worker
import duplex
import engines
import numpy as np

assert all(Path(module.__file__).resolve().parent == folder for module in (worker, duplex, engines))
if (Path(os.environ["LOCALAPPDATA"]) / "AERIS/tools/paraphrase-minilm").is_dir():
    script = folder.parent / "Context/encode.py"
    request = json.dumps("Где забыли записку?") + "\n"
    result = subprocess.run([sys.executable, "-I", "-B", "-u", str(script)],
                            input=request.encode("ascii"), stdout=subprocess.PIPE,
                            timeout=20, cwd=script.parent, check=True)
    hello, data = result.stdout.split(b"\n", 1)
    vector = np.frombuffer(data, dtype="<f4")
    assert hello == b"ready" and vector.shape == (384,) and abs(np.linalg.norm(vector) - 1) < .001
    print("Packaged sentence encoder PASS")

# -I removes the test directory. Keep the published worker first on sys.path.
sys.path.append(str(Path(__file__).resolve().parent))
from stimulus import Synth
assert not hasattr(engines, "Synth") and not hasattr(duplex.Sound, "play")
synth = Synth()
encoder = engines.Encoder()
start = time.perf_counter()
gate = duplex.Segmenter(lambda event, **values: None, lambda *args: None)
assert synth.say("Я готов к работе.").size > 10000
examples = []
for command in ("Аэрис, не отправляй файл.", "Стоп.", "Отбой."):
    audio = duplex.waveform(synth.say(command, "aidar"), 24000)
    padded = np.pad(audio, (16 * duplex.CHUNK, 40 * duplex.CHUNK))
    turns = []
    gate.submit = lambda raw, stamp, final, overlap: turns.append((raw, stamp)) if final else None
    for i in range(0, len(padded) - duplex.CHUNK + 1, duplex.CHUNK):
        gate.feed(duplex.mono(padded[i:i + duplex.CHUNK]), i // 48)
    assert len(turns) == 1
    raw, stamp = turns[0]
    assert len(encoder.vector(raw)) == 256
    examples.append((command, raw, stamp))

emergency = engines.CommandRecognizer()
assert worker.normalize(emergency.decode(examples[1][1])) == "стоп"
print("Packaged CPU emergency recognition PASS")

for mode in ("auto", "cpu"):
    asr = engines.Recognizer(mode)
    for command, raw, stamp in examples:
        then = time.perf_counter()
        reply, _ = asr.decode(raw, stamp)
        print(f"Packaged {asr.device}: {reply} · {round((time.perf_counter() - then) * 1000)} ms")
        assert worker.normalize(command) == worker.normalize(reply), command
    del asr
print(f"Speech package PASS: synthetic VAD, voice, input-only worker, automatic and CPU recognition in {time.perf_counter()-start:.1f} s")
