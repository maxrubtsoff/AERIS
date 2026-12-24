"""Compare the two prompt formats on the same isolated browser run.

Use tiktoken 0.14.0. No request goes to a model. These encoding estimates
exclude service envelopes, cache writes, cache hits and hidden output.
"""
import argparse
import gzip
import json
from pathlib import Path
from statistics import median

import tiktoken


def pairs(path):
    with gzip.open(path, "rt", encoding="utf-8-sig") as stream:
        for encoded in stream:
            sample = json.loads(encoded)
            full, actual = sample["full"], sample["actual"]
            if full != actual:
                old = json.loads(full.rsplit("\n", 1)[-1])
                new = json.loads(actual.rsplit("\n", 1)[-1])
                if old.pop("available") != "answer ask look check arrow" or new.pop("available") != "ask check arrow":
                    raise ValueError("unexpected tool set")
                if old != new:
                    raise ValueError("different inputs for the two prompts")
            yield full, actual, sample["reply"]


def measure(path, vocab):
    codec = tiktoken.get_encoding(vocab)
    before, after, output = [], [], []
    for full, actual, reply in pairs(path):
        before.append(len(codec.encode_ordinary(full)))
        after.append(len(codec.encode_ordinary(actual)))
        output.append(len(codec.encode_ordinary(reply)))
    changed = sum(a != b for a, b in zip(before, after))
    if changed == 0:
        raise ValueError("no paired navigation samples")
    print(f"{vocab}: {len(after)} calls, {changed} shortened, {sum(output)} synthetic reply tokens")
    for mode, counts in [("full", before), ("actual", after)]:
        p95 = sorted(counts)[(len(counts) * 95 - 1) // 100]
        print(f"  {mode} input: {sum(counts)}, median {median(counts):g}, p95 {p95}")
    print(f"  input reduction: {1 - sum(after) / sum(before):.2%}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("samples", type=Path, help="web-requests-*.jsonl.gz produced by CheckWebTask -Play")
    args = parser.parse_args()
    for vocab in ["o200k_base", "cl100k_base"]:
        measure(args.samples, vocab)


if __name__ == "__main__":
    main()
