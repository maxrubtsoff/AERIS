"""Short opt-in speaker to microphone check. No command executor, audio files, or volume changes."""
import argparse
import json
from pathlib import Path
import sys
import time

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/Aeris/Speech"))
from engines import Detector, Encoder, Recognizer
from stimulus import Synth
from duplex import CHUNK, SYSTEM_RATE, tick, waveform
from stimulus import Playback, Sound
from offline import norm


class Probe(Playback):
    # Mix the second voice through the physical speakers without providing it as the echo reference.
    def __init__(self):
        super().__init__()
        self.user = np.empty(0)
        self.at = 0

    def read(self):
        output = super().read()
        if self.at < len(self.user):
            part = self.user[self.at:self.at + CHUNK]
            output[:len(part)] = np.clip(output[:len(part)] + part, -.99, .99)
            self.at += len(part)
        return output

    def near(self, audio):
        self.user = audio
        self.at = 0


def run():
    tts = Synth()
    detector = Detector()
    asr = Recognizer()
    encoder = Encoder()
    wake = "Аэрис, включи фильтр."
    echo = "Аэрис, стоп. Подтверждаю."
    phrase = "Проверяю документы. В третьей строке не хватает двух тысяч рублей."
    external = waveform(tts.say(wake, "aidar"), 24000)
    own = waveform(tts.say(echo), 24000)
    comment = waveform(tts.say(phrase), 24000) * .63
    interruption = waveform(tts.say("Стоп.", "aidar"), 24000)
    player = Probe()
    found = []
    events = []
    def notice(event, **details):
        if event == "onset":
            events.append((tick(), details))
        if event == "error":
            print("Device error", details["source"], details["kind"])
    def receive(samples, stamp, final, speaking):
        if final:
            found.append((stamp, samples, speaking))
            player.resume()

    audio = Sound(player, notice, receive)
    results = {}
    checks = []
    try:
        audio.play()
        for case, far, near, offset in [("direct", None, external, 0), ("echo", own, None, 0),
                                         ("overlap", comment, interruption, .95)]:
            player.replace()
            events.clear()
            found.clear()
            audio.listen(True)
            time.sleep(.42)
            start = tick()
            if far is not None:
                player.append(player.generation, far)
            if near is not None:
                time.sleep(offset)
                player.near(near)
            deadline = time.monotonic() + (len(near) / SYSTEM_RATE + 1.15 if near is not None else len(far) / SYSTEM_RATE + .95)
            while time.monotonic() < deadline:
                if case == "overlap" and found:
                    break
                time.sleep(.025)
            echoes = audio.detector.echo.echoes
            audio.listen(False)
            player.replace()
            first = (events[0][0] - start - round(offset * 1000)) if events else None
            results[case] = dict(triggers=len(events), segments=len(found), response_ms=first,
                                 paused=any(detail["paused"] for _, detail in events),
                                 echo_blocks=echoes, dropped=audio.dropped)
            checks.append((case, list(found)))
            print(case, results[case], flush=True)
            time.sleep(.3)
    finally:
        audio.close()

    for case, captured in checks:
        match = False
        for stamp, raw, _ in captured:
            result, _ = asr.decode(raw, stamp)
            expected = wake if case == "direct" else "Стоп."
            if case != "echo":
                match |= norm(result) == norm(expected)
                results[case]["embedding"] = len(encoder.vector(raw))
            raw.fill(0)
        if case != "echo":
            results[case]["correct"] = match
    print(results, flush=True)
    path = ROOT / "artifacts/night/speech/acoustic.json"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(results, indent=2), encoding="utf-8")
    assert results["direct"]["correct"]
    assert results["echo"]["segments"] == 0 and not results["echo"]["paused"]
    assert results["overlap"]["paused"] and results["overlap"]["correct"]


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--devices", action="store_true", required=True)
    parser.parse_args()
    run()
