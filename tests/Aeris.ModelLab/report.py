"""Summarize every comparison attempt, including aborted runs, without sending data."""
import json
from collections import Counter, defaultdict
from decimal import Decimal
from pathlib import Path
from statistics import median
import sys


def read(path):
    if not path.exists():
        return []
    return [json.loads(line, parse_float=Decimal) for line in path.read_text(encoding="utf-8-sig").splitlines()]


def seconds(values):
    return f"{median(values) / 1000:.3f}" if values else "-"


# Include only tasks with exactly one graded success per mode and no other attempts.
def unique_successes(rows):
    by_trial = defaultdict(list)
    for row in rows:
        by_trial[row[0]["trial"]].append(row)
    return {k: v[0] for k, v in by_trial.items() if len(v) == 1 and v[0][3]}


def first_action(events, receipts):
    # A rejected first batch, a wait or a missing receipt must not be attributed
    # to the next dispatch. Only split a first input from the very first reply.
    replies = []
    for event in events:
        value = event["value"]
        if "latency" in value:
            replies.append(event)
        if "dispatched" not in value:
            continue
        if not receipts or len(replies) != 1 or value["dispatched"] == "wait":
            return None
        reply, = replies
        latency = reply["value"]["latency"]
        request = receipts[0]["ms"]
        # The receipt clock includes HTTP body download and usage parsing.
        parts = (reply["ms"] - latency, latency - request, request, event["ms"] - reply["ms"])
        if min(parts) < 0:
            raise ValueError("Non-monotonic first action timing")
        return parts
    return None


def compare_streams(groups, controls):
    # Compare like-for-like tasks, including failures. Do not silently choose
    # the fastest attempt when a task was repeated.
    for model in sorted({model for mode, model in groups if mode.startswith("fast--")}):
        paired = []
        for mode in controls:
            old = groups.get((mode, model), [])
            new = groups.get(("fast" + mode, model), [])
            for trial in sorted({r[0]["trial"] for r in new}):
                left, right = ([r for r in rows if r[0]["trial"] == trial] for rows in (old, new))
                if len(left) != 1 or len(right) != 1:
                    print("unpaired", model, mode, trial, len(left), len(right))
                    continue
                a, b = left[0], right[0]
                paired.append((a, b))
                print("pair", model, mode, trial, "first_ms", a[1], b[1], "end_ms", a[2], b[2],
                      "passed", a[3], b[3])
        if not paired:
            continue
        for label, rows in zip(("baseline", "fast"), zip(*paired)):
            print(label, model, f"{sum(x[3] for x in rows)}/{len(rows)}",
                  "first_s", seconds([x[1] for x in rows if x[1] is not None]),
                  "success_s", seconds([x[2] for x in rows if x[3]]),
                  "calls", sum(x[0]["calls"] for x in rows),
                  "usd", sum(x[0]["reported"] for x in rows),
                  "estimate", sum(x[0]["usdEstimate"] for x in rows),
                  "held", sum(x[0]["usdHeld"] for x in rows))


def voice_report(run, result, events):
    # Each utterance starts a new timer. A follow-up can have no action at
    # all, for example if the current screen already satisfies the request.
    times = []
    current = None
    pending = None
    for event in events:
        value = event["value"]
        if "speechPreview" in value:
            current = value["turn"]
        if value.get("endOfSpeech"):
            if pending is not None:
                raise ValueError(f"Unpaired measurements in {run}")
            pending = value
        if value.get("dispatched") not in (None, "wait") and pending is not None:
            if value["turn"] != current or pending["firstActionMs"] < pending["finalMs"]:
                raise ValueError(f"Invalid dispatch timing in {run}")
            times.append(pending["firstActionMs"])
            print("speech_ms", run, current, "discarded", pending["discardedRequestMs"],
                  "plan", pending["requestMs"], "final", pending["finalMs"],
                  "ready", pending["actionReadyMs"], "first", pending["firstActionMs"])
            pending = None
    if pending is not None:
        raise ValueError(f"Missing dispatch in {run}")
    print("live_voice", run, result["verdict"], result["grade"], "turns", result["speechCalls"],
          "with_input", len(times), "first_s", seconds(times), "model_usd", result["reported"],
          "speech_estimate", result["speechEstimate"], "held", result["usdHeld"])


def report(root):
    groups = defaultdict(list)
    control_modes = ("--pixels", "--tree", "--mixed", "--hybrid")
    operations, timings = Counter(), defaultdict(list)
    comparison = []
    splits = defaultdict(list)
    for path in sorted(root.glob("*/result.json")):
        result, = read(path)
        if str(result.get("mode")).startswith("diagnostic--"):
            print("diagnostic", result["mode"], result["verdict"], "speech_calls", result["speechCalls"],
                  "estimate", result["speechEstimate"], "held", result["usdHeld"])
            continue
        if not result.get("candidate"):
            continue
        events = read(path.with_name("events.jsonl"))
        receipts = read(path.with_name("receipts.jsonl"))
        if result["calls"] > len(receipts) + (result.get("speechCalls") or 0) and not result["usdHeld"]:
            raise ValueError(f"Missing usage or hold in {path.parent.name}")
        if len(receipts) != result["receipts"] or sum(r["cost"] for r in receipts) != result["reported"]:
            raise ValueError(f"Inconsistent receipts in {path.parent.name}")
        if any(r["model"] != result["model"] for r in receipts):
            raise ValueError(f"Unexpected route in {path.parent.name}")
        inputs = [e["ms"] for e in events if e["value"].get("dispatched") not in (None, "wait")]
        first = inputs[0] if inputs else None
        verdict = result["verdict"]
        end = events[-1]["ms"] if events and verdict in ("done", "stop") else None
        passed = verdict == "done" and result["grade"] == "matched"
        # Early --compare builds recorded --live for named candidates.
        mode = "--compare" if result["mode"] == "--live" else result["mode"]
        if mode.startswith(("conversation--", "free--")):
            voice_report(path.parent.name, result, events)
            continue
        if mode.startswith(("listen--", "listen-local--")):
            measured = [e for e in events if e["value"].get("endOfSpeech")]
            if len(measured) != int(first is not None):
                raise ValueError(f"Unpaired voice timing in {path.parent.name}")
            if measured:
                event, = measured
                v = event["value"]
                # Standard summary columns use the local VAD boundary too.
                first = v["firstActionMs"]
                end = None if end is None else first + end - event["ms"]
                print("from_speech_ms", mode, result["trial"], "plan", v["requestMs"], "final", v["finalMs"],
                      "ready", v["actionReadyMs"], "input", first, "head_start", v["finalMs"] - v["requestMs"])
        groups[(mode, result["model"])].append((result, first, end, passed, receipts))
        if mode in control_modes:
            parts = first_action(events, receipts)
            if parts is not None:
                splits[result["model"]].append(parts)
            comparison.append((result, first, inputs[-1] if inputs else None, end, passed))
            for event in events:
                v = event["value"]
                if "observed" in v:
                    timings[v["observed"], "scan"].append(v["scanMs"])
                if "route" in v:
                    operations[v["route"], v["status"]] += 1
                    if v["status"] in ("Verified", "Submitted"):
                        timings[v["route"], "operation"].append(v["elapsedMs"])
                    operations[v["route"], "cursor_moved"] += int(v["cursorMoved"])
                if "discarded" in v and v.get("revision"):
                    operations["correction", "discarded"] += v["discarded"]
        print(path.parent.name, mode, result["candidate"], verdict, result["grade"], result["failure"] or "",
              "input_ms", first, "end_ms", end, "calls", result["calls"], "cost", result["reported"],
              "held", result["usdHeld"])
    for (mode, model), runs in groups.items():
        firsts = [f for _, f, _, _, _ in runs if f is not None]
        ends = [t for _, _, t, passed, _ in runs if passed]
        latencies = [r["ms"] for *_, receipts in runs for r in receipts]
        answered = sum(bool(x[4]) for x in runs)
        denominator = len(runs) if mode in control_modes or mode.startswith(("fast--", "voice--", "listen--", "listen-local--", "diagnostic--")) else answered
        if mode.startswith(("voice--", "listen--", "listen-local--", "diagnostic--")):
            print("speech", mode, model, "calls", sum(x[0].get("speechCalls") or 0 for x in runs),
                  "estimate", sum(x[0].get("speechEstimate") or 0 for x in runs))
        print(mode, model, f"{sum(x[3] for x in runs)}/{denominator}", "no_receipts", len(runs) - answered,
              "replies", len(latencies),
              "median_s", seconds(latencies), "first_s", seconds(firsts), "success_s", seconds(ends),
              "cost", sum(x[0]["reported"] for x in runs), "held", sum(x[0]["usdHeld"] for x in runs))

    for mode, model in groups:
        if mode != "--batch" or ("--compare", model) not in groups:
            continue
        singles = groups["--compare", model]
        batches = groups[mode, model]
        single, batch = map(unique_successes, (singles, batches))
        common = sorted(single.keys() & batch.keys())
        if not common:
            print(model, "no paired successes")
            continue
        for label, data in [("single", single), ("batch", batch)]:
            print(model, label, ",".join(common), "sum_ms", sum(data[k][2] for k in common),
                  "calls", sum(data[k][0]["calls"] for k in common),
                  "cost", sum(data[k][0]["reported"] for k in common))

    compare_streams(groups, control_modes)

    if comparison:
        for (route, kind), values in sorted(timings.items()):
            print(route, kind, "median_ms", median(values), "samples", len(values))
        for key, n in sorted(operations.items()):
            print(*key, n)
        for model in sorted({x[0]["model"] for x in comparison}):
            attempts = [x for x in comparison if x[0]["model"] == model]
            phases = splits[model]
            if phases:
                names = ("prepare", "client", "request", "dispatch")
                print(model, "first_action_ms", len(phases), "of", len(attempts),
                      {name: median(values) for name, values in zip(names, zip(*phases))},
                      "total_median", median(map(sum, phases)))
            print(model, f"{sum(x[4] for x in attempts)}/{len(attempts)}",
                  "first_s", seconds([x[1] for x in attempts if x[1] is not None]),
                  "success_s", seconds([x[3] for x in attempts if x[4]]),
                  "usd", sum(x[0]["reported"] for x in attempts))
        for task in sorted({x[0]["trial"] for x in comparison}):
            for mode in control_modes:
                rows = [x for x in comparison if x[0]["trial"] == task and x[0]["mode"] == mode]
                if not rows:
                    continue
                print(task, mode, f"{sum(x[4] for x in rows)}/{len(rows)}",
                      "first_s", seconds([x[1] for x in rows if x[1] is not None]),
                      "last_input_success_s", seconds([x[2] for x in rows if x[4] and x[2] is not None]),
                      "success_s", seconds([x[3] for x in rows if x[4]]),
                      "usd", sum(x[0]["reported"] for x in rows))
        print("control comparison", len(comparison), {k: sum(x[0][k] for x in comparison)
              for k in ("calls", "receipts", "reported", "usdEstimate", "usdHeld")})


if __name__ == "__main__":
    report(Path(sys.argv[1]) if len(sys.argv) > 1 else Path("artifacts/model-lab"))
