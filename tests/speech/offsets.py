"""Check the number of spans consumed and local word timing without loading models."""
from pathlib import Path
import sys
from types import SimpleNamespace

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from engines import RATE, Recognizer


class Probe:
    def transcribe(self, audio, **options):
        self.options = options
        self.consumed = 0

        def parts():
            for i, text in enumerate((" Первое.", " Второе.")):
                self.consumed += 1
                word = SimpleNamespace(word=text, start=i + .2, end=i + .6)
                yield SimpleNamespace(no_speech_prob=.05, avg_logprob=0., text=text,
                                      words=[word] if options["word_timestamps"] else None)

        return parts(), None


if __name__ == "__main__":
    asr = Recognizer.__new__(Recognizer)
    asr.vocabulary = "Орион"
    asr.model = model = Probe()
    for seconds in (.86, 1.679, 1.68, 3.4):
        short = seconds < 1.68
        samples = np.zeros(round(RATE * seconds), dtype=np.float32)
        text, words = asr.decode(samples, 500)
        assert model.options["without_timestamps"] == short and model.options["word_timestamps"]
        assert ("Орион" in model.options["initial_prompt"]) == (not short)
        assert len(words) == model.consumed == (1 if short else 2)
        assert words[0] == {"text": "Первое.", "start": 700, "end": 1100}
        assert text == ("Первое." if short else "Первое. Второе.")
        if not short:
            assert words[1] == {"text": "Второе.", "start": 1700, "end": 2100}
        _, words = asr.decode(samples, 500, partial=True)
        assert not words and model.options["without_timestamps"] and not model.options["word_timestamps"]
    print("Word alignment PASS: short, threshold, continuous and interim speech")
