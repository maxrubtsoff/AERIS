"""Evaluate short synthetic questions against the same 40 saved phrases."""
import json
from pathlib import Path
import sys
import time

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/Aeris/Context"))
from encode import Encoder


def run():
    data = json.loads((ROOT / "tests/Fixtures/Recall.json").read_text(encoding="utf-8"))
    queries, docs = zip(*data["pairs"])
    negatives = data["unknown"]
    start = time.perf_counter()
    encoder = Encoder()
    ready = time.perf_counter()
    samples, costs = [], []
    for text in (*docs, *queries, *negatives):
        before = time.perf_counter()
        samples.append(encoder.encode(text))
        costs.append((time.perf_counter() - before) * 1000)
    vectors = np.stack(samples)
    assert np.allclose(np.linalg.norm(vectors, axis=1), 1)
    count = len(docs)
    scores = vectors[count:] @ vectors[:count].T
    ranks = np.argsort(-scores[:count], axis=1)
    positions = np.where(ranks == np.arange(count)[:, None])[1] + 1
    print("Sentence search", count, "top 1/3", sum(positions == 1), sum(positions <= 3),
          "no answer, max similarity", round(float(scores[count:].max()), 3),
          "load ms", round((ready - start) * 1000), "p50/p95 ms", np.percentile(costs, [50, 95]))
    # A close result is not sufficient evidence for a factual answer.
    assert sum(positions == 1) >= 27 and sum(positions <= 3) >= 34


if __name__ == "__main__":
    run()
