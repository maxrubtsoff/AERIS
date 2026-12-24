"""Measure report commands and nearby statements on synthetic voices. No devices."""
import re
from speakers import Synth, segments, waveform
from engines import Recognizer

COMMANDS = ("Открой отчёт.", "Открой отчёт!", "Открой отчёт в этом окне.",
            "Открой отчёт, пожалуйста.", "Пожалуйста, открой отчёт.")
STATEMENTS = ("Открою отчёт.", "Я открою отчёт.", "Не открывай отчёт.")
OTHER = ("Нажми отправить файл.", "Нажми кнопку Отправить файл.", "Слушай.")


def norm(text):
    return " ".join(re.findall(r"\w+", text.lower().replace("ё", "е")))


def run():
    synth = Synth()
    asr = Recognizer()
    false_orders = []
    results = []
    for voice in ("aidar", "kseniya", "baya", "eugene"):
        for phrase in COMMANDS + STATEMENTS + OTHER:
            cuts = segments(waveform(synth.say(phrase, voice), 24000))
            recognized = " ".join(asr.decode(cut, 0)[0] for cut in cuts)
            if phrase in STATEMENTS and norm(recognized).startswith("открой "):
                false_orders.append((voice, phrase))
            results.append((phrase, norm(recognized) == norm(phrase)))
            print(voice, phrase, "->", recognized)
    for name, group in (("short", COMMANDS[:2]), ("explicit", COMMANDS[2:3]),
                        ("polite", COMMANDS[3:]), ("statement or denial", STATEMENTS), ("other", OTHER)):
        hits = [hit for phrase, hit in results if phrase in group]
        print(name, sum(hits), "/", len(hits))
    assert not false_orders, false_orders


if __name__ == "__main__":
    run()
