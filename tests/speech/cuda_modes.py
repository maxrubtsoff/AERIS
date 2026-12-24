"""Short offline GPU comparison, with the same locally installed model and recordings."""
import argparse
import json
from pathlib import Path
import time
from unittest.mock import patch

import ctranslate2
import faster_whisper
import numpy as np
from commands import Recognizer, Synth, segments, waveform

PHRASES = ("Аэрис, включи фильтр.", "Аэрис, не отправляй файл.", "Стоп.", "Что это?",
           "Перетащи вот это сюда.", "Аэрис, открой браузер и найди фотографии гор, нет, лучше океана.",
           "Который час?", "Отключи блютуз.")


def load(mode, flash):
    model = faster_whisper.WhisperModel

    def create(*args, **kwargs):
        kwargs.update(compute_type=mode, flash_attention=flash)
        return model(*args, **kwargs)

    with patch.object(faster_whisper, "WhisperModel", new=create):
        return Recognizer("cuda")


def compare(mode, flash, name):
    asr = load(mode, flash)
    print("backend", ctranslate2.__version__, asr.model.model.compute_type, "flash", flash, flush=True)
    tts = Synth()
    items = []
    for phrase in PHRASES:
        cuts = segments(waveform(tts.say(phrase, "aidar"), 24000))
        if len(cuts) != 1:
            raise AssertionError(f"Expected one segment for {phrase}")
        items.append((phrase, cuts[0]))
    output = Path(__file__).resolve().parents[2] / "artifacts/night/speech" / f"cuda-{name}.jsonl"
    output.parent.mkdir(exist_ok=True, parents=True)
    with output.open("w", encoding="utf-8") as file:
        for i in range(3):
            times = []
            for phrase, audio in items:
                start = time.perf_counter()
                text, words = asr.decode(audio, 0)
                elapsed = round((time.perf_counter() - start) * 1000, 3)
                times.append(elapsed)
                row = dict(text=text, words=words, phrase=phrase, ms=elapsed)
                print(json.dumps(row, ensure_ascii=False), file=file)
            file.flush()
            print(i, "p50", np.median(times), "times", times, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=("int8_float16", "float16"))
    parser.add_argument("name")
    parser.add_argument("--flash", action="store_true")
    args = parser.parse_args()
    compare(args.mode, args.flash, args.name)
