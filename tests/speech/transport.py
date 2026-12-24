"""Stalled or broken private pipe. No sound devices, model or network."""
import json
import os
import sys
import time

sys.stdin.reconfigure(encoding="utf-8")
sys.stdout.reconfigure(encoding="utf-8")
print(json.dumps(dict(event="ready", id=str(os.getpid()))), flush=True)
for line in sys.stdin:
    command = json.loads(line)
    op = command["op"]
    if op == "exit":
        break
    if op == "broken":
        print("{}", flush=True)
        print("broken", flush=True)
        time.sleep(20)
        break
    if op == "listen" and command.get("mode") == "stalled":
        print('{"event":"capturing"}', flush=True)
        time.sleep(20)
        break
    if op == "stall":
        print('{"event":"listening"}', flush=True)
        time.sleep(20)
        break
    if op in ("recover", "listen"):
        print(json.dumps(dict(event="listening", text=command.get("stop"))), flush=True)
    if "request" in command:
        print(json.dumps(dict(event="applied", id=command["request"])), flush=True)
    if op == "ping":
        print('{"event":"pong"}', flush=True)
