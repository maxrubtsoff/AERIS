"""Emergency recognition races, no microphone, model weights, network or speech generation."""
from pathlib import Path
import sys
import threading
import time
from types import SimpleNamespace
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import worker


class Silent:
    def __init__(self, *args):
        pass

    def reset(self, tail=0):
        pass

    def listen(self, enabled, *, early=False):
        pass

    def close(self):
        pass


def wait(condition):
    limit = time.monotonic() + 4
    while not condition():
        assert time.monotonic() < limit, "worker timeout"
        time.sleep(.002)


def run():
    full_size = 15000
    started, release = threading.Event(), threading.Event()
    stalled, resume = threading.Event(), threading.Event()
    events = []
    calls = []

    def decode(raw, stamp, *args, **kwargs):
        calls.append(stamp)
        if stamp == 1:
            started.set()
            assert release.wait(5)
        return "Обычная фраза", []

    def ctc(raw):
        key = round(float(raw[0]))
        if key == 6:
            stalled.set()
            assert resume.wait(5)
        if key == 5:
            raise OSError()
        return {2: "Включи фильтр", 3: "Подтверждаю", 4: "Отбой", 7: "Алиса, стой!", 8: "Стопка книг"}.get(key, "Стоп")

    def send(event, **details):
        events.append((event, details))

    unavailable = threading.Event()

    def fail():
        unavailable.set()
        raise FileNotFoundError()

    worker.send = send
    worker.CommandRecognizer = fail
    service = worker.Worker(Silent)
    service.speaker = SimpleNamespace(vector=lambda raw: [len(raw)])
    service.asr = SimpleNamespace(mode="auto", device="cpu", decode=decode)
    listen = dict(op="listen", name="Аэрис", mode="auto", stop="Стоп")

    def part(key, stamp, overlap=False):
        data = np.full(10000, key, dtype="float32")
        service.preview(data, stamp, overlap)
        return data

    def finish(key, stamp, extra=0, overlap=False):
        data = np.full(full_size + extra, key, dtype="float32")
        service.submit(data, stamp, True, overlap)
        return data

    def transcripts(stamp):
        return [v for k, v in events if k == "utterance" and v["start"] == stamp]

    try:
        # A missing optional asset leaves the main path in service.
        service.control(listen)
        assert unavailable.wait(3)
        wait(lambda: events and events[-1][0] == "listening")
        assert not service.stop_words and events[-1][1]["kind"] is None
        worker.CommandRecognizer = lambda: SimpleNamespace(decode=ctc)
        service.control(listen)
        wait(lambda: service.stop_words and len(events) == 2)
        assert service.io.preview
        # Stop must reach the policy before an earlier, stalled Whisper result.
        slow = finish(1, 1)
        assert started.wait(3)
        early = part(1, 2)
        wait(lambda: not early.any())
        assert not transcripts(1) and len(transcripts(2)) == 1
        assert transcripts(2)[0]["embedding"] == [10000] and not transcripts(2)[0]["final"]
        final = finish(1, 2)
        release.set()
        wait(lambda: not slow.any() and not final.any())
        assert calls == [1, 2]
        assert transcripts(2)[0]["kind"] == "interrupt" and transcripts(2)[-1]["final"]
        assert transcripts(2)[-1]["embedding"] == [full_size] and "kind" not in transcripts(2)[-1]
        # An application instruction, consent, End, CTC failures and homophones never get priority.
        for stamp, value in enumerate((2, 3, 4, 5, 8), 3):
            early = part(value, stamp)
            wait(lambda: not early.any())
            assert not transcripts(stamp)
            final = finish(value, stamp)
            wait(lambda: not final.any())
            assert calls[-1] == stamp and len(transcripts(stamp)) == 1
        # No local playback exists. The stop recognizer cannot discard a matching command as self-echo.
        early = part(1, 8, True)
        wait(lambda: not early.any())
        assert len(transcripts(8)) == 1
        # End wipes the waiting slot and suppresses both an in-flight and a queued preview.
        first = part(6, 9)
        assert stalled.wait(3)
        queued = part(2, 10)
        service.control(dict(op="clear"))
        assert not queued.any()
        resume.set()
        wait(lambda: not first.any())
        assert not transcripts(9) and not transcripts(10)
        service.control(dict(listen, name="Алиса", stop="Стой"))
        wait(lambda: service.stop_words)
        for key in (1, 7):
            early = part(key, 11)
            wait(lambda: not early.any())
        assert len(transcripts(11)) == 1 and transcripts(11)[0]["text"] == "Алиса, стой!"
        assert not any(k == "error" for k, _ in events)
        print("Emergency PASS: stalled main, full speaker, control isolation, echo, failures, reset and custom command")
    finally:
        release.set()
        resume.set()
        service.close()


if __name__ == "__main__":
    run()
