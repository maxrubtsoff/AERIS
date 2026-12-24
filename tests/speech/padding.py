"""Profile the stock encoder and compare shorter padding, on synthetic speech only."""
from collections import defaultdict
import json
from pathlib import Path
import time

import numpy as np
from commands import GUARDS, LOCAL, WORK, Recognizer, Synth, normalize, segments, waveform
from cuda_modes import PHRASES
from engines import RATE


def run():
    synth = Synth()
    asr = Recognizer("cuda")
    original = asr.model.encode
    output = Path(__file__).resolve().parents[2] / "artifacts/night/speech"
    output.mkdir(parents=True, exist_ok=True)
    total, encoding = [], []
    results = defaultdict(list)

    def decode(raw, seconds):
        # The input clip never gets cut. Reduce only the trailing Mel padding.
        frames = max(seconds, int(np.ceil(len(raw) / RATE + .8))) * 100
        cost = []

        def timed(features):
            chunk = np.ascontiguousarray(features[..., :frames])
            start = time.perf_counter()
            value = original(chunk)
            cost.append((time.perf_counter() - start) * 1000)
            return value

        asr.model.encode = timed
        try:
            start = time.perf_counter()
            text, words = asr.decode(raw, 0)
            return dict(text=text, words=words, ms=round((time.perf_counter() - start) * 1000, 3),
                        encoder=round(sum(cost), 3), passes=len(cost), frames=frames)
        finally:
            asr.model.encode = original

    sentences = dict.fromkeys(LOCAL + GUARDS + WORK + PHRASES)
    with (output / "padding.jsonl").open("w", encoding="utf-8") as file:
        for i, speaker in enumerate(("aidar", "kseniya")):
            for phrase in sentences:
                samples = segments(waveform(synth.say(phrase, speaker), 24000))
                for raw in samples:
                    lengths = (30, 20, 10, 6, 3) if phrase in PHRASES else (30,)
                    runs = {n: decode(raw, n) for n in (lengths[::-1] if i else lengths)}
                    reference = runs[30]
                    if phrase in LOCAL + GUARDS + WORK:
                        total.append(reference["ms"])
                        encoding.append(reference["encoder"])
                    if len(runs) > 1:
                        for seconds, value in runs.items():
                            change = normalize(reference["text"]) != normalize(value["text"])
                            drift = reference["words"] != value["words"]
                            results[seconds].append((change, drift, value["ms"]))
                    print(json.dumps(dict(speaker=speaker, phrase=phrase, runs=runs), ensure_ascii=False), file=file)
            file.flush()
            print(speaker, len(total), "completed", flush=True)

    def stats(values):
        return [round(float(np.median(values)), 1), round(float(np.percentile(values, 95, method="inverted_cdf")), 1)]

    print("full", len(total), "total", stats(total), "encoder", stats(encoding),
          "share", stats(100 * np.array(encoding) / total))
    for seconds in sorted(results, reverse=True):
        change, drift, elapsed = zip(*results[seconds])
        print(seconds, "s minimum", len(change), "text changed", sum(change),
              "word records changed", sum(drift), "time", stats(elapsed))


if __name__ == "__main__":
    run()
