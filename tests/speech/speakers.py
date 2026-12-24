"""Compare synthetic voices through VAD and short-phrase matching, no audio files or devices."""
import argparse
from pathlib import Path
import sys
import time
import numpy as np
from scipy.signal import lfilter, resample_poly
import sherpa_onnx

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/Aeris/Speech"))
from duplex import CHUNK, mono, waveform
from stimulus import Playback, Segmenter
from engines import Encoder, SPEAKER
from stimulus import Synth, VOICES

TRAIN = ("Аэрис, покажи мне окно.", "Покажи вторую строку таблицы.", "Открой список документов.",
         "Стоп.", "Отбой.", "Слушай.", "Подтверждаю.", "Подожди.", "Замолчи.", "Отправляй.")
COMMAND = ("Аэрис, не отправляй файл.", "Аэрис, включи фильтр.", "Алиса, не отправляй файл.",
           "Подожди.", "Слушай.", "Не слушай.", "Замолчи.", "Открой отчёт.", "Сколько времени?",
           "Найди последнее письмо.", "Покажи мои задачи.", "Продолжай.", "Стоп.", "Отбой.")
CONSENT = ("Аэрис, разрешаю выполнить.", "Подтверждаю.", "Отправляй.")
PROBES = COMMAND + CONSENT


def segments(source):
    raw = np.pad(source, (CHUNK * 16, CHUNK * 42))
    cuts = []
    def submit(audio, stamp, final, overlap):
        if final:
            cuts.append(audio)
    detector = Segmenter(Playback(), lambda *_, **__: None, submit)
    for i in range(0, len(raw)-CHUNK+1, CHUNK):
        detector.feed(mono(raw[i:i+CHUNK]), i // CHUNK * 32, ())
    return cuts


def samples(variation):
    synth = Synth()
    rng = np.random.default_rng(1201 if variation else 433)
    recordings = []
    for voice in VOICES:
        case = []
        cache = {}
        for n, phrase in enumerate(TRAIN + PROBES + PROBES):
            if phrase not in cache:
                cache[phrase] = waveform(synth.say(phrase, voice), 24000)
            raw = cache[phrase]
            if variation and n >= len(TRAIN):
                raw = resample_poly(raw, 97 if n < len(TRAIN) + len(PROBES) else 103, 100)
            if n >= len(TRAIN) + len(PROBES):
                raw = lfilter([.35, .22, .1], [1], raw) + rng.normal(0., .00065, len(raw))
                raw = (raw + .125 * np.pad(raw, (720, 0))[:-720]).astype("float32")
            parts = segments(raw)
            if len(parts) != 1:
                raise AssertionError((voice, phrase, len(parts)))
            case.append(parts[0])
        recordings.append(case)
        print("Prepared", voice)
    return recordings


def profile_scores(recordings, model, augmented=True):
    if model == SPEAKER:
        encoder = Encoder()
    else:
        encoder = Encoder.__new__(Encoder)
        cfg = sherpa_onnx.SpeakerEmbeddingExtractorConfig(model=str(model), num_threads=2)
        encoder.model = sherpa_onnx.SpeakerEmbeddingExtractor(cfg)
    vectors = []
    times = []
    for case in recordings:
        encoded = []
        for raw in case:
            start = time.perf_counter()
            vector = (encoder.enrollment(raw, brief=len(encoded) >= 3)
                      if augmented and len(encoded) < len(TRAIN) else encoder.vector(raw))
            times.append((time.perf_counter() - start) * 1000)
            encoded.append(vector if vector else [0.] * encoder.model.dim)
        vectors.append(encoded)
    vectors = np.array(vectors)
    center = vectors[:, :3].mean(axis=1)
    center /= np.linalg.norm(center, axis=1)[:, None]
    consistency = np.sum(vectors[:, :3] * center[:, None, :], axis=2).min(axis=1)
    tests = vectors[:, len(TRAIN):]
    scores = tests @ center.T
    for i, phrase in enumerate(TRAIN[3:5]):
        index = PROBES.index(phrase)
        for k in (index, index + len(PROBES)):
            match = tests[:, k] @ vectors[:, 3+i].T
            if augmented and phrase == "Отбой.":
                match = np.where(match >= .50, 1., match)
            scores[:, k] = np.maximum(scores[:, k], match)
    print(model.name, vectors.shape[-1], "min enrollment", np.round(consistency, 3),
          "time median/p95", np.round(np.percentile(times, [50, 95]), 2))
    # Each custom confirmation is enrolled in a separate configuration. The candidate for
    # one phrase only participates in the comparison for that exact utterance.
    calibrated = scores.copy()
    for i, phrase in enumerate(TRAIN[5:]):
        index = PROBES.index(phrase)
        for k in (index, index + len(PROBES)):
            template = tests[:, k] @ vectors[:, 5+i].T
            calibrated[:, k][(scores[:, k] > .35) & (template >= .70)] = 1.
    return scores, calibrated


def report(scores, command=.52, confirmation=.56):
    rejected = admitted = 0
    count = len(PROBES)
    for group, indexes, cutoff in (("control", range(len(COMMAND)), command),
                                    ("consent", range(len(COMMAND), count), confirmation)):
        idx = list(indexes) + [n + count for n in indexes]
        selected = scores[:, idx].copy()
        same = np.array([v[:, i] for i, v in enumerate(selected)])
        for i in range(len(VOICES)):
            selected[i, :, i] = -1
        worst = selected.max(axis=2)
        print(group, same.size, "min same", round(float(same.min()), 4),
              "max other", round(float(worst.max()), 4), "wrong top", np.sum(worst >= same))
        for title, matrix in (("refusals", same < cutoff), ("admissions", worst >= cutoff)):
            errors = np.argwhere(matrix)
            if title == "refusals":
                rejected += len(errors)
            else:
                admitted += len(errors)
            print(title, len(errors), [(VOICES[i], PROBES[idx[k] % count], round(float(same[i, k]), 3),
                  VOICES[np.argmax(selected[i, k])], round(float(worst[i, k]), 3)) for i, k in errors[:6]])
    return rejected, admitted


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("models", nargs="*", type=Path)
    parser.add_argument("--variation", action="store_true", help="Also vary pitch and duration by 3%")
    args = parser.parse_args()
    recordings = samples(args.variation)
    failures = 0
    for model in [SPEAKER, *args.models]:
        general, _ = profile_scores(recordings, model, augmented=False)
        print("Previous thresholds with stop and end samples")
        report(general, .44, .53)
        general, calibrated = profile_scores(recordings, model)
        print("Current thresholds with stop and end samples")
        report(general)
        print("With matching short phrases")
        rejected, admitted = report(calibrated)
        if model == SPEAKER:
            failures += admitted
            if not args.variation:
                failures += rejected
    assert not failures, f"Unexpected decisions for synthetic voices: {failures}"


if __name__ == "__main__":
    main()
