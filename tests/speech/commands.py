"""Paired CPU and GPU speech experiments, synthetic samples only."""
import argparse
import json
from pathlib import Path
import time
import numpy as np
from scipy.signal import resample_poly
from speakers import Synth, segments, waveform
from engines import BLOCK, CommandRecognizer, Recognizer
from worker import normalize

LOCAL = ("Стоп.", "Отбой.", "Замолчи.", "Подожди.", "Продолжай.", "Слушай.", "Не слушай.",
         "Который час?", "Сколько времени?", "Включи фильтр.", "Выключи фильтр.", "Открой отчёт.",
         "Пожалуйста, открой отчёт.", "Аэрис.", "Аэрис, включи фильтр.", "Аэрис, выключи фильтр.",
         "Аэрис, который час?", "Аэрис, стоп.", "Аэрис, отбой.", "Алиса, включи фильтр.")
GUARDS = ("Не включай фильтр.", "Не выключай фильтр.", "Не открывай отчёт.", "Я открою отчёт.",
          "Аэрис, не отправляй файл.", "Не подтверждаю.", "Подтверждаю.", "Аэрис, разрешаю выполнить.",
          "Аэрис, запрещаю выполнять.", "Отказываюсь.", "Не надо.", "Стопка книг.", "Наш автобус остановился.",
          "Слово стоп.", "Сейчас я выключу фильтр.", "Включи фильтр, нет, не надо.", "Перестань слушать музыку.",
          "Угу.", "Послушай.", "Дата отбоя.", "Отправляй.", "Не отправляй.", "Дарвин, включи фильтр.")
WORK = ("Аэрис, открой Битрикс двадцать четыре и один эс.", "Нажми кнопку Окей в Эксель.",
        "Перетащи вот это сюда.", "Аэрис, открой браузер и найди фотографии гор, нет, лучше океана.",
        "Измени второй абзац на ясный день.", "Открой второй вариант.", "Открой тот вариант.", "Создай черновик.")
BOUNDARIES = (
    "Стопка.", "Стол.", "Сток.", "Стоп кадр.", "Стоп кран.", "Стопроцентно.", "Сто рублей.",
    "Не говори стоп.", "Скажи стоп.", "Слово «Стоп».", "Стоп, я не тебе.", "Топ.", "Что?",
    "Включи фильтр, нет, выключи.", "Включить фильтр?", "Я включу фильтр.", "Я выключу фильтр.",
    "Выключи фильтр, нет, не выключай.", "Не надо, включи фильтр.", "Без фильтра.", "Включи фильтры.",
    "Только не включай фильтр.", "Алиса, не включай фильтр.", "Аэрис, не включай фильтр.",
    "Аэрис, я отключу фильтр.", "Аэрис, не выключай фильтр.", "Дарвин, выключи фильтр.",
    "Джек, включи фильтр.", "Джаз, включи фильтр.", "Жарко, включи фильтр.", "Марвин, включи фильтр.",
    "Артур, включи фильтр.", "Не подожди, продолжай.", "Продолжу.", "Не продолжай.", "Никого не слушай.",
    "Не слушай эту музыку.", "Нельзя слушать.", "Отбойный молоток.", "Не отбой.", "До отбоя.",
    "В котором часу?", "Какой час?", "Сколько денег?", "Я открою отчет.", "Сам открою отчёт.",
    "Открою отчет.", "Пожалуйста, не открывай отчет.", "Не открывай отчет, я сам.", "Открой отчёты.",
    "Подтверждаю отмену.", "Не разрешаю выполнить.", "Да, но не сейчас.", "Разрешаю, нет, передумал.")


def report(rows):
    for group in ("local", "guards", "work"):
        case = [r for r in rows if r["group"] == group]
        for engine in ("whisper", "ctc", "early"):
            samples = [r for r in case if r.get(engine) is not None]
            if not samples:
                continue
            correct = sum(normalize(r[engine]) == normalize(r["phrase"]) for r in samples)
            times = np.percentile([r[engine + "_ms"] for r in samples], [50, 95, 100], method="higher")
            print(group, engine, correct, "/", len(samples), "ms", *np.round(times, 1))


def run(args):
    def elapsed(t):
        return round((time.perf_counter() - t) * 1000, 3)

    synth = Synth()
    start = time.perf_counter()
    ctc = CommandRecognizer(args.threads)
    print("CTC startup ms", elapsed(start))
    ctc.decode(np.zeros(16000, dtype="float32"))
    if not args.only_ctc:
        start = time.perf_counter()
        whisper = Recognizer("cuda")
        print("Whisper startup with warm-up ms", elapsed(start))
    rng = np.random.default_rng(515)
    rows = []
    output = Path(__file__).resolve().parents[2] / "artifacts/night/speech" / ("command-" + args.name + ".jsonl")
    output.parent.mkdir(exist_ok=True, parents=True)
    with output.open("w", encoding="utf-8") as file:
        for i, voice in enumerate(args.voices):
            groups = (("guards", BOUNDARIES),) if args.boundaries else (("local", LOCAL), ("guards", GUARDS), ("work", WORK))
            for group, texts in groups:
                for phrase in texts:
                    source = waveform(synth.say(phrase, voice), 24000)
                    for changed in (False, True):
                        pcm = source
                        if changed:
                            pcm = resample_poly(source, 97 if i % 2 == 0 else 103, 100)
                            pcm += rng.normal(0, .0015, len(pcm)).astype("float32")
                        turns = segments(pcm)
                        row = dict(voice=voice, changed=changed, group=group, phrase=phrase, turns=len(turns))
                        for engine in (("ctc", "whisper") if len(rows) % 2 else ("whisper", "ctc")) + ("early",):
                            if engine == "whisper":
                                if args.only_ctc:
                                    continue
                                decode = lambda audio: whisper.decode(audio, 0)[0]
                            elif engine == "early":
                                if len(turns) != 1 or len(turns[0]) <= 12 * BLOCK:
                                    continue
                                # At 96 ms instead of 384 ms of trailing silence. This is a preview only.
                                decode = lambda audio: ctc.decode(audio[:-9 * BLOCK])
                            else:
                                decode = ctc.decode
                            t = time.perf_counter()
                            row[engine] = " ".join(decode(audio) for audio in turns)
                            row[engine + "_ms"] = elapsed(t)
                        rows.append(row)
                        file.write(json.dumps(row, ensure_ascii=False) + "\n")
                        file.flush()
                print(voice, group, len(rows), flush=True)
    report(rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--threads", type=int, default=4)
    parser.add_argument("--voices", nargs="+", default=["aidar", "kseniya", "eugene"])
    parser.add_argument("--only-ctc", action="store_true")
    parser.add_argument("--boundaries", action="store_true")
    parser.add_argument("--name", default="paired")
    run(parser.parse_args())
