"""Verify VAD noise escape (steady fan after speech) and early local STT reuse/cancellation."""
from pathlib import Path
import sys
import threading
from types import SimpleNamespace
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import duplex
import worker


class FakeDetector:
    """Returns scripted VAD probabilities per feed call."""
    def __init__(self, probs):
        self.probs = list(probs)
        self.i = 0

    def speech(self, part):
        p = self.probs[self.i] if self.i < len(self.probs) else 0.0
        self.i += 1
        return p

    def reset(self):
        pass


def test_noise_escape_closes_turn_under_steady_fan():
    events = []
    finals = []
    # 10 voiced blocks (loud voice) followed by 20 steady fan blocks with prob=0.30 (above 0.26!)
    # and low amplitude (~15% of voice peak). Without noise escape, silence stays 0 forever.
    probs = [0.85] * 10 + [0.30] * 25
    seg = duplex.Segmenter(
        publish=lambda ev, **k: events.append(ev),
        submit=lambda raw, start, final, ov: finals.append((start, final, len(raw))),
    )
    seg.vad = FakeDetector(probs)

    loud = np.full(512, 0.25, dtype="float32")
    fan = np.full(512, 0.02, dtype="float32")
    for idx in range(10):
        seg.feed(loud.copy(), idx * 32)
    for idx in range(10, 35):
        seg.feed(fan.copy(), idx * 32)

    assert "onset" in events, events
    assert "endpoint" in events, f"Noise escape failed to close utterance: {events}"
    assert any(final for _, final, _ in finals), finals


def test_early_local_stt_reused_when_quiet_and_cancelled_on_resume():
    early_calls = []
    cancel_calls = []
    finals = []
    # Case 1: 10 voiced blocks then 14 silent blocks -> early fires at silence==8, no cancel, final at 12.
    probs = [0.85] * 10 + [0.05] * 14
    seg = duplex.Segmenter(
        publish=lambda ev, **k: None,
        submit=lambda raw, start, final, ov: finals.append((start, final)),
        early=lambda raw, start: early_calls.append(start),
        cancel_early=lambda start: cancel_calls.append(start),
    )
    seg.vad = FakeDetector(probs)
    loud = np.full(512, 0.25, dtype="float32")
    quiet = np.zeros(512, dtype="float32")
    for i in range(10):
        seg.feed(loud.copy(), i * 32)
    for i in range(10, 24):
        seg.feed(quiet.copy(), i * 32)
    assert len(early_calls) == 1, early_calls
    assert len(cancel_calls) == 0, cancel_calls
    assert any(final for _, final in finals), finals

    # Case 2: 10 voiced, 9 silent (early fires at 8), then soft trailing word -> cancel_early fires!
    early_calls.clear()
    cancel_calls.clear()
    finals.clear()
    probs2 = [0.85] * 10 + [0.05] * 9 + [0.80] * 3 + [0.05] * 14
    seg2 = duplex.Segmenter(
        publish=lambda ev, **k: None,
        submit=lambda raw, start, final, ov: finals.append((start, final)),
        early=lambda raw, start: early_calls.append(start),
        cancel_early=lambda start: cancel_calls.append(start),
    )
    seg2.vad = FakeDetector(probs2)
    for i in range(10):
        seg2.feed(loud.copy(), i * 32)
    for i in range(10, 19):
        seg2.feed(quiet.copy(), i * 32)
    for i in range(19, 22):
        seg2.feed(loud.copy(), i * 32)
    for i in range(22, 36):
        seg2.feed(quiet.copy(), i * 32)
    assert len(cancel_calls) >= 1, "Expected early STT to cancel when speaker resumed"
    assert any(final for _, final in finals), finals


def test_worker_reuses_early_decode_without_second_asr_call():
    class Silent:
        def __init__(self, *args):
            pass
        def reset(self, tail=0):
            pass
        def close(self):
            pass

    decode_count = 0
    done = threading.Event()
    emitted = []

    def fake_decode(raw, stamp, *args, **kwargs):
        nonlocal decode_count
        decode_count += 1
        return "открой заметки", []

    def fake_send(event, **details):
        emitted.append((event, details))
        if event == "utterance" and details.get("final"):
            done.set()

    orig_send = worker.send
    worker.send = fake_send
    svc = worker.Worker(Silent)
    svc.speaker = SimpleNamespace(vector=lambda raw: [1.0])
    svc.asr = SimpleNamespace(decode=fake_decode)
    try:
        svc.start_early(np.ones(4000, dtype="float32"), 100)
        svc.submit(np.ones(4500, dtype="float32"), 100, True, False)
        assert done.wait(3), "Worker did not emit final utterance"
        assert decode_count == 1, f"Expected 1 ASR decode (reused early), got {decode_count}"
        assert emitted[-1][1]["text"] == "открой заметки"
    finally:
        worker.send = orig_send
        svc.close()


if __name__ == "__main__":
    test_noise_escape_closes_turn_under_steady_fan()
    test_early_local_stt_reused_when_quiet_and_cancelled_on_resume()
    test_worker_reuses_early_decode_without_second_asr_call()
    print("Early STT + Noise Escape PASS")
