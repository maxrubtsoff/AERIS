"""Summarize synthetic 1x AERIS trial logs. Durations are in milliseconds."""

import argparse
import json
import math
import statistics
from collections import defaultdict
from pathlib import Path


# A dispatch marks an attempted operation. It is not evidence that the operation succeeded.
DISPATCH = {
    "dispatch", "placement", "fragment-write", "background-write", "field-write", "device-write",
    "file-tool-run", "mouse-move", "mouse-first", "drag", "keyboard", "launch",
    "search", "visit", "browser-open", "range-move", "tab-select",
}
VERIFICATION = {
    "verified", "device-verified", "placed", "file-tool-installed", "file-selected", "receipt", "receipt-ocr",
    "tab-selected",
}


def distribution(values):
    ordered = sorted(values)
    size = len(ordered)
    return {
        "n": size,
        "median": round(statistics.median(ordered), 2),
        "p95": round(ordered[math.ceil(0.95 * size) - 1], 2),
        "max": round(ordered[-1], 2),
    }


def samples(turn):
    events = turn["events"]
    onset = next((e["ms"] for e in events if e["name"] == "onset"), None)
    if onset is not None:
        yield "onset_from_start", onset + turn["end"] - turn["begin"]
    for signal in ("vad-end", "final", "consent", "end"):
        times = [e["ms"] for e in events if e["name"] == signal]
        if times:
            yield signal, times[0]
    for metric, names in (("dispatch", DISPATCH), ("verification", VERIFICATION)):
        found = next((e for e in events if e["name"] in names), None)
        if found:
            yield metric, found["ms"]
    # A button or keyboard stop can also be present in an exercise.
    interrupt = next((e for e in events if e["name"] == "interrupt"), None)
    if interrupt:
        stop = next((e for e in events if e["name"] == "stop" and e["ms"] >= interrupt["ms"]), None)
        if stop:
            yield "voice_stop", stop["ms"]


def summarize(rows):
    measures = defaultdict(list)
    for row in rows:
        measures["exercise"].append(row["elapsed"])
        for turn in row["turns"]:
            for name, value in samples(turn):
                measures[name].append(value)
    return {
        "exercises": len(rows),
        "passed": sum(row["passed"] for row in rows),
        "failed": [row["code"] for row in rows if not row["passed"]],
        "passed_first_try": sum(row["passed"] and not row["retries"] for row in rows),
        "retries": sum(row["retries"] for row in rows),
        "utterances": sum(len(row["turns"]) for row in rows),
        "ms": {name: distribution(values) for name, values in measures.items()},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", nargs="+", type=Path)
    parser.add_argument("--each", action="store_true", help="group by scenario instead of A, B and W")
    args = parser.parse_args()
    groups = defaultdict(list)
    if len(set(p.resolve() for p in args.logs)) != len(args.logs):
        parser.error("a log was supplied twice")
    for path in args.logs:
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            row = json.loads(line)
            if row.get("format") != 1:
                parser.error(f"{path.name}: unsupported timing format")
            code = row["code"]
            groups[code if args.each else code[0]].append(row)
    if not groups:
        parser.error("no trials")
    print(json.dumps({key: summarize(rows) for key, rows in sorted(groups.items())}, indent=2))


if __name__ == "__main__":
    main()
