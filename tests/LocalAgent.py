"""Exercise the actual AERIS loop on a disposable changing window, with local text inference only."""
import argparse
import contextlib
import json
import re
import subprocess
import time

from LocalPlanning import HARNESS, OUTPUT, local_server, messages, response_format


def deliver(process, answer):
    try:
        process.stdin.write(json.dumps(answer) + "\n")
        process.stdin.flush()
        return True
    except OSError:
        # The lab watchdog can close the reader while a late answer is
        # being generated. Keep draining stdout for its final RESULT.
        process.wait(timeout=3)
        return False


def run(size, trials, speaker=None, recognizer="auto", all_tools=False):
    if any(not re.fullmatch(r"(?:min|max|change)-\d{1,8}|(?:sound|arrange|dialog)-[01]|(?:offers|revision)-[01]-[1-9]\d{0,7}|(?:spectrum|tree|scale|missing|ambiguous|uncertain)-[01](?:-[1-9]\d{0,7})?", trial) for trial in trials):
        raise ValueError("use min/max/change-SEED, sound/arrange/dialog-LAYOUT, offers/revision-LAYOUT-SEED or spectrum/tree/scale/missing/ambiguous/uncertain-LAYOUT[-SEED] (layout 0 or 1)")
    if not all_tools and any(t.startswith(("sound-", "arrange-", "offers-", "revision-")) for t in trials):
        raise ValueError("device/window/browser trials require --all-tools")
    OUTPUT.mkdir(parents=True, exist_ok=True)
    tag = f"agent-{size}-{time.strftime('%Y%m%d-%H%M%S')}"
    print("Agent trial", tag, flush=True)
    options = ["--speaker", speaker, "--recognizer", recognizer] if speaker else []
    if all_tools:
        options.append("--all-tools")
    cpu_planner = bool(speaker) and recognizer != "cpu"
    results = []
    with (OUTPUT / f"{tag}.jsonl").open("x", encoding="utf-8") as log, local_server(size, cpu=cpu_planner) as infer:
        process = subprocess.Popen([HARNESS, "--local-agent", *options, *trials], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                   text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            for line in process.stdout:
                kind, _, value = line.rstrip().partition(" ")
                if kind == "TRIAL":
                    print("Task", value, flush=True)
                elif kind in ("ASR", "Speech", "Dictation"):
                    print(line.rstrip(), flush=True)
                elif kind == "INFER":
                    data = json.loads(value)
                    start = time.perf_counter()
                    try:
                        response = infer(dict(model="local", temperature=0, max_tokens=1800,
                                              messages=messages(data),
                                              response_format=response_format(data.pop("schema")),
                                              chat_template_kwargs={"enable_thinking": False}))
                        answer = response["choices"][0]["message"]["content"] or ""
                    except Exception as error:
                        elapsed = round(1000 * (time.perf_counter() - start))
                        log.write(json.dumps(dict(error=type(error).__name__, elapsedMs=elapsed, delivered=False)) + "\n")
                        raise
                    ms = round(1000 * (time.perf_counter() - start))
                    delivered = deliver(process, answer)
                    sample = dict(**data, ms=ms, usage=response["usage"], answer=answer, delivered=delivered)
                    log.write(json.dumps(sample, ensure_ascii=False) + "\n")
                    log.flush()
                    print("Inference", ms, "ms", answer[:210].replace("\n", " "), flush=True)
                elif kind == "RESULT":
                    result = json.loads(value)
                    log.write(json.dumps(result, ensure_ascii=False) + "\n")
                    log.flush()
                    results.append(result)
                    print(result, flush=True)
            if process.wait(timeout=10) or len(results) != len(trials):
                raise RuntimeError("local test did not complete")
        finally:
            if process.poll() is None:
                # Close input and drain the final lines. Waiting without
                # draining can block the writer on a full stdout pipe.
                process.communicate(timeout=40)
            else:
                with contextlib.suppress(OSError):
                    process.stdin.close()
                process.stdout.close()
    print("Tasks meeting the expected outcome", sum(r["success"] for r in results), "of", len(results))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--size", choices=["2", "4"], default="2")
    parser.add_argument("--speaker", choices=["aidar", "baya", "eugene", "kseniya"])
    parser.add_argument("--all-tools", action="store_true", help="Offer default tools with isolated system devices")
    parser.add_argument("--recognizer", choices=["auto", "cpu"], default="auto")
    parser.add_argument("trials", nargs="*", default=["min-471", "max-471", "change-839"])
    args = parser.parse_args()
    if args.recognizer != "auto" and not args.speaker:
        parser.error("--recognizer requires --speaker")
    run(args.size, args.trials, args.speaker, args.recognizer, args.all_tools)
