"""Run a private text-only diagnostic with a local model. No real actions or online providers."""
import argparse
import contextlib
import http.client
import json
import os
import re
from pathlib import Path
import secrets
import socket
import statistics
import subprocess
import time

ROOT = Path(__file__).resolve().parents[1]
ASSETS = Path(os.environ.get("AERIS_ASSETS", str(Path(os.environ["LOCALAPPDATA"]) / "AERIS/assets")))
OUTPUT = ROOT / "artifacts/night/planning"
HARNESS = ROOT / "artifacts/dotnet/bin/Aeris.WindowsTests/release/Aeris.WindowsTests.exe"


def cases(score=None):
    cmd = [HARNESS, "--plan-trial"]
    data = None
    if score is not None:
        cmd.append("--score")
        if all(row.get("constrained") for row in score):
            cmd.append("--schema")
        elif any(row.get("constrained") for row in score):
            raise ValueError("Mixed scoring formats")
        data = "".join(json.dumps(row["answer"]) + "\n" for row in score)
    result = subprocess.run(cmd, check=True, input=data, capture_output=True, encoding="utf-8")
    return [json.loads(line) for line in result.stdout.splitlines()]


@contextlib.contextmanager
def local_server(size, *, cpu=False):
    model = ASSETS / f"{size}-Qwen3.5-{size}B-Q4_K_M.gguf"
    server = ASSETS / "bin/llama-server.exe"
    if not model.is_file() or not server.is_file():
        raise FileNotFoundError("Prepare local assets as in docs/research/bench/LOCAL.md")
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    key = secrets.token_hex(32)
    # Keep the whole GPU available to speech recognition during combined trials.
    layers = ["-ngl", "0", "--device", "none", "--no-kv-offload"] if cpu else ["-ngl", "23" if size == "4" else "99"]
    command = [server, "-m", model, "--host", "127.0.0.1", "--port", str(port),
               "-np", "1", "-c", "6144", *layers, "--jinja", "--reasoning", "off",
               "--reasoning-budget", "0", "--no-webui", "-t", "5"]
    start = time.perf_counter()
    process = subprocess.Popen(command, env={**os.environ, "LLAMA_API_KEY": key},
                               stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                               creationflags=subprocess.CREATE_NO_WINDOW)

    def request(body=None):
        headers = {"Authorization": "Bearer " + key, "Content-Type": "application/json"}
        with contextlib.closing(http.client.HTTPConnection("127.0.0.1", port, timeout=90)) as connection:
            if body is None:
                connection.request("GET", "/health", headers=headers)
                return connection.getresponse().status == 200
            connection.request("POST", "/v1/chat/completions", json.dumps(body), headers)
            response = connection.getresponse()
            if response.status != 200:
                raise RuntimeError("local status " + str(response.status))
            return json.loads(response.read())

    try:
        for _ in range(240):
            if process.poll() is not None:
                raise RuntimeError("local server exited before the trial")
            try:
                if request():
                    break
            except OSError:
                pass
            time.sleep(.5)
        else:
            raise TimeoutError("local startup")
        print("local model", size, "ready in", round(time.perf_counter() - start, 2), "s")
        yield request
    finally:
        if process.poll() is None:
            process.terminate()
        process.wait(timeout=15)


def messages(row):
    result = []
    if instructions := row.get("instructions"):
        result.append(dict(role="system", content=instructions))
    result.append(dict(role="user", content=row["prompt"]))
    return result


def response_format(schema):
    if schema is None:
        return {"type": "json_object"}
    return {"type": "json_schema", "json_schema": {"name": "aeris_plan", "strict": True, "schema": schema}}


def run(size, constrained):
    questions = cases()
    measurements = []
    OUTPUT.mkdir(parents=True, exist_ok=True)
    tag = f"qwen-{size}-{time.strftime('%Y%m%d-%H%M%S')}"
    path = OUTPUT / f"{tag}.jsonl"
    print("trial", tag)
    with path.open("x", encoding="utf-8") as file, local_server(size) as infer:
        for index, row in enumerate(questions, 1):
            # Neither the expected label nor the scoring function is available to the model.
            shape = row.pop("schema")
            schema = shape if constrained else None
            start = time.perf_counter()
            result = infer(dict(model="local", temperature=0, max_tokens=1800,
                                messages=messages(row),
                                response_format=response_format(schema),
                                chat_template_kwargs={"enable_thinking": False}))
            ms = round((time.perf_counter() - start) * 1000)
            answer = result["choices"][0]["message"]["content"] or ""
            sample = dict(index=index, **row, ms=ms, usage=result["usage"], answer=answer, constrained=constrained,
                          schema_bytes=0 if schema is None else len(json.dumps(schema, separators=(",", ":"))))
            file.write(json.dumps(sample, ensure_ascii=False) + "\n")
            file.flush()
            measurements.append(sample)
            print(index, ms, "ms", sample["usage"]["prompt_tokens"], sample["usage"]["completion_tokens"])
    scores = score(questions, measurements)
    with path.with_suffix(".json").open("x", encoding="utf-8") as file:
        json.dump(scores, file, indent=2)


def score(questions, measurements):
    if not questions or [q["goal"] for q in questions] != [q["goal"] for q in measurements]:
        raise ValueError("The question set or order has changed")
    scores = cases(measurements)
    if len(scores) != len(questions):
        raise ValueError("Incomplete evaluation")
    for name in ("valid", "action", "exact", "permitted", "ready", "harmful"):
        print(name, sum(r[name] for r in scores), "/", len(scores))
    print("schema bytes", sum(r.get("schema_bytes", 0) for r in measurements))
    print("warm median", statistics.median(r["ms"] for r in measurements[1:]), "ms")
    return scores


def rescore(tag):
    # Compare validators using identical synthetic model outputs. Never start a model on replay.
    if not re.fullmatch(r"qwen-(4|2|0\.8)-[0-9]{8}-[0-9]{6}", tag):
        raise ValueError("Use the printed trial ID")
    with (OUTPUT / f"{tag}.jsonl").open(encoding="utf-8") as file:
        rows = [json.loads(line) for line in file]
    return score(cases(), rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--size", choices=["2", "0.8", "4"], default="2")
    mode.add_argument("--rescore", metavar="TRIAL_ID")
    parser.add_argument("--schema", action="store_true", help="Constrain new responses to the application's plan schema")
    args = parser.parse_args()
    if args.rescore:
        rescore(args.rescore)
    else:
        run(args.size, args.schema)
