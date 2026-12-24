"""Measure word alignment on short final utterances, offline and without changing device settings."""
import argparse
from collections import Counter
import json
from pathlib import Path
import time

from commands import BOUNDARIES, GUARDS, LOCAL, WORK, Recognizer, Synth, normalize, segments, waveform
from engines import RATE

POINT = ("Что это?", "Нажми вот это.", "Что за точка?", "Как это называется?", "Возьми здесь.",
         "Чуть правее.", "Что в овале?", "Вот эта.", "Где я?", "Это где?", "Нажми сюда.", "Что тут?")


def chronological(sample):
    words = sample["aligned"]["words"]
    return bool(words) and all(0 <= w["start"] < w["end"] <= 1000 * sample["duration"] for w in words) and all(
        a["end"] <= b["start"] for a, b in zip(words, words[1:]))


def trial(name, voices, full, device):
    asr = Recognizer(device)
    synth = Synth()
    output = Path(__file__).resolve().parents[2] / "artifacts/night/speech"
    output.mkdir(parents=True, exist_ok=True)
    transcribe = asr.model.transcribe

    def original(raw, **kwargs):
        kwargs["word_timestamps"] = False
        return transcribe(raw, **kwargs)

    groups = {"point": POINT, "local": LOCAL, "guards": GUARDS}
    if full:
        groups.update(work=WORK, more=BOUNDARIES)
    i = 0
    changed = 0
    with (output / f"alignment-{name}.jsonl").open("w", encoding="utf-8") as file:
        for voice in voices:
            counter = Counter()
            for group, phrases in groups.items():
                for phrase in phrases:
                    turns = segments(waveform(synth.say(phrase, voice), 24000))
                    if len(turns) != 1 or len(turns[0]) >= 1.68 * RATE:
                        counter["skipped"] += 1
                        continue
                    audio = turns[0]
                    sample = {"voice": voice, "group": group, "phrase": phrase, "duration": len(audio) / RATE}
                    for key in (("current", "aligned") if i % 2 == 0 else ("aligned", "current")):
                        asr.model.transcribe = original if key == "current" else transcribe
                        start = time.perf_counter()
                        text, words = asr.decode(audio, 0)
                        sample[key] = dict(text=text, ms=round((time.perf_counter() - start) * 1000, 3), words=words)
                    i += 1
                    counter["tested"] += 1
                    if sample["current"]["text"] != sample["aligned"]["text"]:
                        counter["changed"] += 1
                        changed += 1
                    counter["correct"] += normalize(sample["aligned"]["text"]) == normalize(phrase)
                    if not chronological(sample):
                        raise AssertionError(f"unusable times for {voice} {phrase}")
                    counter["aligned"] += 1
                    file.write(json.dumps(sample, ensure_ascii=False) + "\n")
                file.flush()
                print(voice, group, dict(counter), flush=True)
    if i == 0 or changed:
        raise AssertionError(f"{changed} changed transcripts for {i} pairs")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--voices", nargs="+", default=["aidar", "kseniya", "eugene"])
    parser.add_argument("--device", choices=("cuda", "cpu"), default="cuda")
    parser.add_argument("--full", action="store_true")
    parser.add_argument("--name", default="sample")
    args = parser.parse_args()
    trial(args.name, args.voices, args.full, args.device)
