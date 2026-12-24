"""Compare a padded first-pause hypothesis with Whisper on a complete synthetic turn."""
import argparse
from collections import Counter
import json
from pathlib import Path

import numpy as np
from commands import BOUNDARIES, GUARDS, LOCAL, WORK, Recognizer, Synth, normalize, waveform
from duplex import BLOCK, CHUNK, mono
from stimulus import Playback, Segmenter


def audit(args):
    recognizer = Recognizer("cuda") if args.compare else None
    synth = Synth()
    rng = np.random.default_rng(815)
    output = Path(__file__).resolve().parents[2] / "artifacts/night/speech"
    output.mkdir(parents=True, exist_ok=True)
    label = "compare" if args.compare else "energy"
    if args.pause != Segmenter.PREVIEW:
        label += f"-{args.pause}"
    with (output / f"tails-{label}.jsonl").open("w", encoding="utf-8") as file:
        for voice in args.voices:
            counts = Counter()
            for group, phrases in (("local", LOCAL), ("guards", GUARDS), ("work", WORK), ("boundaries", BOUNDARIES)):
                for phrase in phrases:
                    samples = waveform(synth.say(phrase, voice), 24000)
                    for noise in args.noise:
                        body = np.pad(samples, (16 * CHUNK, 40 * CHUNK))
                        if noise:
                            body += rng.normal(0, noise, len(body)).astype("float32")
                        for row in endings(body, recognizer, args.limit, args.pause):
                            counts[row["result"]] += 1
                            data = dict(voice=voice, group=group, phrase=phrase, noise=noise, **row)
                            file.write(json.dumps(data, ensure_ascii=False) + "\n")
                file.flush()
                print(voice, group, dict(counts), flush=True)


def endings(body, recognizer, limit, pause_blocks):
    rows = []
    preview = None
    pauses = 0

    def pause(raw, start, overlap):
        nonlocal preview, pauses
        preview = (raw, start)
        pauses += 1

    def complete(raw, start, final, overlap):
        nonlocal preview, pauses
        if not final:
            return
        row = dict(pauses=pauses, result="continued")
        rows.append(row)
        guess, preview, pauses = preview, None, 0
        count = (Segmenter.END - pause_blocks) * BLOCK
        if guess is None or guess[1] != start or len(guess[0]) + count != len(raw):
            return
        assert np.array_equal(guess[0], raw[:-count]), "prefix changed"
        tail = raw[-count:]
        peak = float(np.max(np.abs(tail)))
        row.update(peak=peak, rms=float(np.sqrt(np.mean(tail**2))))
        if peak == 0:
            row.update(result="identical")
        elif peak > limit:
            row.update(result="loud")
        elif recognizer is None:
            row.update(result="quiet")
        else:
            actual, words = recognizer.decode(raw, start)
            early, early_words = recognizer.decode(np.pad(guess[0], (0, count)), start)
            result = "different" if normalize(actual) != normalize(early) else (
                "format" if actual != early else "alignment" if words != early_words else "same")
            row.update(result=result, actual=actual, early=early)

    detector = Segmenter(Playback(), lambda *a, **k: None, complete, pause)
    detector.PREVIEW = pause_blocks
    for pos in range(0, len(body) - CHUNK + 1, CHUNK):
        detector.feed(mono(body[pos:pos + CHUNK]), pos // CHUNK * 32, ())
    return rows or [{"pauses": pauses, "result": "missed"}]


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--voices", nargs="+", default=["aidar", "kseniya", "eugene"])
    parser.add_argument("--noise", nargs="+", type=float, default=[0, .00015, .0015])
    parser.add_argument("--limit", type=float, default=.003)
    parser.add_argument("--pause", type=int, default=Segmenter.PREVIEW, choices=range(1, Segmenter.END))
    parser.add_argument("--compare", action="store_true")
    audit(parser.parse_args())
