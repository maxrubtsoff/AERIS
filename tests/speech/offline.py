"""Synthetic speech only, no capture, playback, API or user profiles."""
import json
from pathlib import Path
import re
import sys

import numpy as np
from scipy.signal import resample_poly

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/Aeris/Speech"))
from engines import Encoder, Recognizer, Detector, clock
from stimulus import Synth, VOICES

ENROLL = ("Я работаю за этим компьютером.", "Покажи мне список документов.", "Сегодня хорошая погода, открой окно.")
EXAMPLES = ("Аэрис, включи фильтр.", "Стоп.", "Аэрис, не отправляй файл.", "Подтверждаю.",
            "Отбой.", "Аэрис, подтверждаю действие.", "Аэрис, разрешаю выполнить.",
            "Аэрис, открой Битрикс двадцать четыре и один эс.", "Перетащи вот это сюда.",
            "Открой браузер и найди горы. Нет, лучше океан.")


def norm(text):
    return " ".join(re.findall(r"\w+", text.lower().replace("ё", "е")))


def run():
    synth = Synth()
    encoder = Encoder()
    detector = Detector()
    asr = Recognizer()
    samples = {}
    def say(speaker, phrase):
        if (speaker, phrase) not in samples:
            samples[speaker, phrase] = resample_poly(synth.say(phrase, speaker), 2, 3).astype("float32")
        return samples[speaker, phrase]

    def enroll(name, phrases):
        vectors = np.stack([encoder.vector(say(name, b)) for b in phrases])
        center = vectors.mean(axis=0)
        return center / np.linalg.norm(center)

    result = {"device": asr.device, "profiles": {}, "speech": []}
    for training in (ENROLL, ("Аэрис, покажи мне окно.", "Покажи вторую строку таблицы.", "Открой список документов.")):
        profiles = np.stack([enroll(name, training) for name in VOICES[:3]])
        stats = {"min_same": 1., "max_other": -1., "reject": [], "false_accept": []}
        for i, speaker in enumerate(VOICES[:3]):
            for word in EXAMPLES[:7]:
                scores = profiles @ encoder.vector(say(speaker, word))
                stats["min_same"] = min(stats["min_same"], round(float(scores[i]), 4))
                stats["max_other"] = max(stats["max_other"], round(float(np.delete(scores, i).max()), 4))
                if scores[i] < (.56 if "подтверждаю" in word.lower() or "разрешаю" in word else .52):
                    stats["reject"].append((speaker, word))
                if np.delete(scores, i).max() >= .52:
                    stats["false_accept"].append((speaker, word))
        result["profiles"][training[0]] = stats
        print(stats, flush=True)

    for phrase in EXAMPLES:
        raw = np.pad(say("aidar", phrase), (5100, 5200))
        detector.reset()
        speech = max(detector.speech(raw[i:i + 512]) for i in range(0, len(raw) - 511, 512))
        start = clock()
        text, words = asr.decode(raw, 0)
        row = dict(input=phrase, recognized=text, ms=clock() - start, seen=speech > .5, words=len(words))
        result["speech"].append(row)
        print(row, flush=True)
    directory = ROOT / "artifacts/night/speech"
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "offline.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    assert norm(result["speech"][2]["recognized"]) == norm(EXAMPLES[2]), "negation"
    assert norm(result["speech"][1]["recognized"]) == "стоп"
    assert not result["profiles"][ENROLL[0]]["false_accept"]


if __name__ == "__main__":
    run()
