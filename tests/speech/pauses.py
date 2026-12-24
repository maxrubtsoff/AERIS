"""Audit every possible early command, including within-turn pauses and split phrases."""
import argparse
from collections import Counter
import numpy as np
from scipy.signal import resample_poly
from commands import BOUNDARIES, GUARDS, LOCAL, WORK, Synth, CommandRecognizer, normalize, waveform
from duplex import CHUNK, mono
from stimulus import Playback, Segmenter

STOP = {"стоп", "аэрис стоп"}


def audit(args):
    asr = CommandRecognizer()
    synth = Synth()
    rng = np.random.default_rng(515)
    stats = Counter()
    mistakes = []

    for i, voice in enumerate(args.voices):
        for phrase in LOCAL + GUARDS + WORK + BOUNDARIES:
            source = waveform(synth.say(phrase, voice), 24000)
            reference = normalize(phrase)
            for changed in (False, True):
                pcm = source
                if changed:
                    pcm = resample_poly(source, 97 if i % 2 == 0 else 103, 100)
                    pcm += rng.normal(0, .0015, len(pcm)).astype("float32")
                audio = np.pad(pcm, (16 * CHUNK, 42 * CHUNK))
                stats["samples"] += 1

                def check(key, stage):
                    if reference == key:
                        stats["standalone"] += 1
                        return
                    # R02/R10: do not infer an addressee or revive work after a complete stop.
                    if "," in phrase and normalize(phrase.partition(",")[0]) == key:
                        stats["stop before continuation"] += 1
                        return
                    mistakes.append((voice, changed, phrase, key, stage))

                def preview(raw, start, overlap):
                    key = normalize(asr.decode(raw))
                    stats["previews"] += 1
                    if key in STOP:
                        stats["early stops"] += 1
                        check(key, "early")

                def submit(raw, start, final, overlap):
                    if final:
                        stats["turns"] += 1

                detector = Segmenter(Playback(), lambda *a, **k: None, submit, preview)
                for pos in range(0, len(audio) - CHUNK + 1, CHUNK):
                    detector.feed(mono(audio[pos:pos + CHUNK]), pos // CHUNK * 32, ())
        print(voice, dict(stats), len(mistakes), flush=True)

    for item in mistakes:
        print("Unexpected decision", *item)
    assert not mistakes and stats["standalone"] == 4 * len(args.voices)
    print("Pauses PASS", dict(stats))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--voices", nargs="+", default=["aidar", "kseniya", "eugene"])
    audit(parser.parse_args())
