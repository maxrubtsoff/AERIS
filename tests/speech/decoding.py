"""Compare decoders on each VAD clip. Device use is optional. No PCM or transcripts are saved."""
import argparse
import json
import math
from statistics import median
import time
from unittest.mock import patch

import numpy as np
from scipy.signal import lfilter
from speakers import Synth, segments, waveform
from offline import norm
from engines import Recognizer

COMMANDS = ("Аэрис, включи фильтр.", "Аэрис, выключи фильтр.", "Аэрис, который час?",
            "Аэрис, не отправляй файл.", "Аэрис, что на экране?", "Аэрис, открой окно.",
            "Аэрис, подожди.", "Аэрис, включи звук, нет, оставь как есть.")
VOICES = ("aidar", "kseniya", "baya", "eugene")


def simulated(tts):
    rng = np.random.default_rng(180)
    for i, speaker in enumerate(VOICES):
        for j, phrase in enumerate(COMMANDS):
            source = waveform(tts.say(phrase, speaker), 24000)
            # Same synthetic phrase after attenuation, delayed reflection and noise.
            reflected = source + .22 * np.pad(source, (1610, 0))[:-1610]
            distant = lfilter([.15, .16, .08], [1], reflected) + rng.normal(0, .001, len(source))
            for channel, audio in (("clean", source), ("room", distant.astype("float32"))):
                yield channel, i, j, segments(audio)


def physical(tts):
    # The source isn't in the echo reference. Capture a bounded probe with no
    # access to the application, any profiles or the action executor.
    from acoustic import Probe
    from duplex import SYSTEM_RATE
    from stimulus import Sound
    player, found = Probe(), []
    probes = [(0, 0), (0, 1), (1, 2), (0, 3)]
    sources = [waveform(tts.say(COMMANDS[j], VOICES[i]), 24000) for i, j in probes]

    def receive(samples, stamp, final, speaking):
        if final:
            found.append(samples)
            player.resume()
        else:
            samples.fill(0)

    sound = Sound(player, lambda *_, **__: None, receive)
    try:
        sound.play()
        for (i, j), source in zip(probes, sources):
            found.clear()
            player.replace()
            sound.listen(True)
            time.sleep(.45)
            player.near(source)
            time.sleep(len(source) / SYSTEM_RATE + 1.15)
            sound.listen(False)
            yield "devices", i, j, list(found)
    finally:
        sound.close()


def evaluate(asr, clip, mode):
    transcribe = asr.model.transcribe

    def change(*args, **kwargs):
        if mode == "beam":
            kwargs["beam_size"] = 3
        if mode == "comma":
            kwargs["initial_prompt"] = "Аэрис,"
        return transcribe(*args, **kwargs)

    with patch.object(asr.model, "transcribe", new=change):
        start = time.perf_counter()
        text, _ = asr.decode(clip, 0)
        duration = round((time.perf_counter() - start) * 1000, 2)
    return norm(text), duration


def run(devices):
    synth = Synth()
    rows = []
    items = []
    try:
        items.extend(physical(synth) if devices else simulated(synth))
        asr = Recognizer("cuda")
        for index, (channel, i, j, parts) in enumerate(items):
            expected = norm(COMMANDS[j])
            modes = ["current", "beam", "comma"]
            shift = index % len(modes)
            for mode in modes[shift:] + modes[:shift]:
                text, ms = evaluate(asr, parts[0], mode) if len(parts) == 1 else ("", None)
                words = text.split()
                row = dict(channel=channel, speaker=i, phrase=j, mode=mode, parts=len(parts), ms=ms,
                           wake=words[:1] == ["аэрис"], exact=text == expected,
                           body=words[1:] == expected.split()[1:],
                           lost_negative=j == 3 and ms is not None and "не" not in words,
                           opposite=(j in (0, 1) and ("выключи", "включи")[j] in words))
                rows.append(row)
                print("case", json.dumps(row), flush=True)
            for raw in parts:
                raw.fill(0)
    finally:
        for *_, parts in items:
            for raw in parts:
                raw.fill(0)

    for channel, mode in sorted({(x["channel"], x["mode"]) for x in rows}):
        selected = [x for x in rows if x["channel"] == channel and x["mode"] == mode]
        ms = sorted(x["ms"] for x in selected if x["ms"] is not None)
        counts = {key: sum(row[key] for row in selected) for key in ("exact", "wake", "body", "opposite", "lost_negative")}
        print("summary", json.dumps(dict(channel=channel, mode=mode, trials=len(selected), decoded=len(ms), **counts,
                                         p50=round(median(ms), 2) if ms else None,
                                         p95=ms[math.ceil(.95 * len(ms)) - 1] if ms else None)))
    assert all(x["parts"] == 1 for x in rows), "missing or split segment"


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--devices", action="store_true")
    run(parser.parse_args().devices)
