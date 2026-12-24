"""Known synthetic source for the physical end-to-end test. No capture."""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from duplex import waveform
from stimulus import Synth
import sounddevice as sd

model = Synth()
if sys.argv[1:] == ["--eugene-profile"]:
    # Build the reference directly from Silero. No audio device is opened.
    import json
    from scipy.signal import resample_poly
    from engines import Encoder
    encoder = Encoder()
    phrases = ("Аэрис, покажи мне окно.", "Покажи вторую строку таблицы.", "Открой список документов.")
    print(json.dumps([encoder.vector(resample_poly(model.say(s, "eugene"), 2, 3).astype("float32"))
                      for s in phrases], allow_nan=False))
    sys.exit(0)

device = next(a["default_output_device"] for a in sd.query_hostapis() if a["name"] == "Windows WASAPI")
lines = ["Аэрис, покажи мне окно.", "Покажи вторую строку таблицы.", "Открой список документов.",
         "Аэрис, включи фильтр.", "Отбой.", "Стоп.", "Аэрис, не отправляй файл.",
         "Аэрис, покажи фильтр.", "Включи фильтр.", "Подожди.", "Продолжай."]
if len(sys.argv) > 1:
    audio = [waveform(model.say(phrase, "eugene"), 24000) for phrase in sys.argv[1:]]
else:
    audio = [waveform(model.say(phrase, "aidar"), 24000) for phrase in lines]
    audio.append(waveform(model.say(lines[3], "kseniya"), 24000))
print("ready", flush=True)
for command in sys.stdin:
    if command.strip() == "exit":
        break
    data = audio[int(command)]
    sd.play(data, samplerate=48000, device=device, blocking=True, latency="low")
    print("ok", flush=True)
