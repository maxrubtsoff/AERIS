"""Short imperatives, opposites and denials. Isolated synthetic audio only."""
from speakers import Synth, segments, waveform
from engines import BLOCK, CommandRecognizer, Recognizer
from worker import normalize

PHRASES = ("Отключи блютуз.", "Включи блютуз.", "Выключи блютуз.", "Не включай блютуз.",
           "Отключи звук.", "Включи звук.", "Не отправляй.", "Отправляй.", "Я открою отчёт.",
           "Открой отчёт.", "Пожалуйста, отключи блютуз.", "Включи блютуз обратно.")


def words(phrase):
    return normalize(phrase).replace("bluetooth", "блютуз")


def run():
    synth = Synth()
    full = Recognizer()
    brief = CommandRecognizer()
    hits = [0, 0]
    agreed_errors = count = 0
    for voice in ("kseniya", "aidar", "baya", "eugene"):
        for phrase in PHRASES:
            cut, = segments(waveform(synth.say(phrase, voice), 24000))
            primary = words(full.decode(cut, 0)[0])
            # Reproduce the early stop detector's view of the same turn.
            alternative = words(brief.decode(cut[:-9 * BLOCK]))
            expected = words(phrase)
            count += 1
            hits[0] += primary == expected
            hits[1] += alternative == expected
            agreed_errors += primary == alternative != expected
            if primary != expected or alternative != expected:
                print(voice, expected, "->", primary, "|", alternative)
    print("Recognition", full.device, "samples", count, "Whisper", hits[0], "early CTC", hits[1],
          "agreed errors", agreed_errors)


if __name__ == "__main__":
    run()
