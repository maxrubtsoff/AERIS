"""Calibrate short local stop phrases with a synthetic voice through the physical devices."""
import argparse
from pathlib import Path
import sys
import time
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from duplex import SYSTEM_RATE, waveform
from stimulus import Sound
from engines import Encoder, Recognizer
from stimulus import Synth
from offline import norm
from acoustic import Probe


def run():
    tts = Synth()
    asr = Recognizer()
    encoder = Encoder()
    phrases = ["Аэрис, покажи мне окно.", "Покажи вторую строку таблицы.", "Открой список документов.",
               "Отбой.", "Стоп.", "Аэрис, отбой.", "Подожди.", "Открой браузер."]
    audio = [waveform(tts.say(s, "aidar"), 24000) for s in phrases]
    player = Probe()
    found = []
    def receive(samples, stamp, final, speaking):
        if final:
            found.append(samples)
            player.resume()

    device = Sound(player, lambda *args, **kw: None, receive)
    records = []
    try:
        device.play()
        for data in audio:
            found.clear()
            device.listen(True)
            time.sleep(.48)
            player.near(data)
            time.sleep(len(data) / SYSTEM_RATE + .91)
            device.listen(False)
            records.append(max(found, key=len) if found else None)
    finally:
        device.close()
    vectors = np.stack([encoder.vector(x) if x is not None else np.zeros(256) for x in records])
    centroid = vectors[:3].mean(axis=0)
    centroid /= np.linalg.norm(centroid)
    print("centroid", np.round(vectors @ centroid, 3))
    for i, raw in enumerate(records):
        if i < 3 or raw is None:
            continue
        expected = norm(phrases[i])
        predictions = {}
        for profile in ("default", "blank", "commands", "rescale"):
            if profile in ("default", "rescale"):
                x = raw if profile == "default" else raw * (.7 / np.abs(raw).max())
                result = asr.decode(x, 0)[0]
            else:
                prompt = None if profile == "blank" else "Стоп. Отбой. Подожди. Аэрис."
                hypothesis, _ = asr.model.transcribe(raw, language="ru", beam_size=1, temperature=0,
                    condition_on_previous_text=False, without_timestamps=True, initial_prompt=prompt)
                result = " ".join(s.text for s in hypothesis)
            value = norm(result)
            safe = {norm(x) for x in phrases} | {"от бой", "отбои", "отбоем", "отбой отбой", "отбойка", "отбоя",
                "бой", "обои", "а твой", "а бой", "а тобой", "отбой аэрис", "стоп", "подожди", "открой", "стоп стоп"}
            predictions[profile] = "ok" if value == expected else value if value in safe else "other"
        print(i, expected, predictions, flush=True)
        raw.fill(0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--devices", action="store_true", required=True)
    parser.parse_args()
    run()
