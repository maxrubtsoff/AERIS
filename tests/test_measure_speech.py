import unittest

from MeasureSpeech import distribution, samples, summarize


def turn(*events):
    return {"begin": 100, "end": 1000, "events": [{"name": name, "ms": ms} for name, ms in events]}


class SpeechMeasures(unittest.TestCase):
    def test_p95_nearest_rank_and_median(self):
        self.assertEqual(distribution(range(20, 0, -1)), {"n": 20, "median": 10.5, "p95": 19, "max": 20})

    def test_detection_and_early_step_use_different_origins(self):
        actual = dict(samples(turn(("onset", -863), ("browser-open", -700), ("final", 780), ("search", 1700))))
        self.assertEqual(actual, {"onset_from_start": 37, "dispatch": -700, "final": 780})

    def test_button_is_not_voice(self):
        self.assertNotIn("voice_stop", dict(samples(turn(("stop", 120)))))
        self.assertEqual(dict(samples(turn(("interrupt", 80), ("stop", 82), ("final", 985))))["voice_stop"], 82)

    def test_failed_or_repeated_cases_count_towards_totals(self):
        rows = [
            {"code": "A1", "passed": False, "elapsed": 25000, "retries": 1,
             "turns": [turn(("dispatch", 900)), turn(("error", 1950))]},
            {"code": "A2", "passed": True, "elapsed": 13000, "retries": 1,
             "turns": [turn(("dispatch", 100), ("verified", 200), ("verified", 400))]},
        ]
        data = summarize(rows)
        self.assertEqual(data["exercises"], 2)
        self.assertEqual(data["passed"], 1)
        self.assertEqual(data["failed"], ["A1"])
        self.assertEqual(data["passed_first_try"], 0)
        self.assertEqual(data["utterances"], 3)
        self.assertEqual(data["retries"], 2)
        self.assertEqual(data["ms"]["dispatch"]["median"], 500)
        self.assertEqual(data["ms"]["verification"], {"n": 1, "median": 200, "p95": 200, "max": 200})


if __name__ == "__main__":
    unittest.main()
