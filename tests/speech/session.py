"""Split one local capture at End, including a busy decoder. No real audio devices."""
from pathlib import Path
import sys
import threading
import time
from types import SimpleNamespace
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import duplex
import worker
from stimulus import Synth


def until(ready, description, seconds=4):
    end = time.perf_counter() + seconds
    while not ready():
        if time.perf_counter() > end:
            raise TimeoutError(description)
        time.sleep(.002)


class Stream:
    def __init__(self, callback, **_):
        self.callback = callback
        self.closed = False

    def start(self):
        pass

    def abort(self):
        pass

    def close(self):
        self.closed = True


class Slow:
    def __init__(self):
        self.started = threading.Event()
        self.finish = threading.Event()

    def decode(self, raw, stamp, name, partial):
        if not self.started.is_set():
            self.started.set()
            assert self.finish.wait(8)
            return "previous", []
        return "current", []


def run():
    now = 180000
    duplex.tick = lambda: now
    sys.modules["sounddevice"] = SimpleNamespace(InputStream=Stream, query_hostapis=lambda: [
        {"name": "Windows WASAPI", "default_input_device": 3}])
    source = duplex.waveform(Synth().say("Аэрис, прочитай эти документы.", "aidar"), 24000)
    messages = []
    worker.send = lambda event, **fields: messages.append((event, fields))
    service = worker.Worker()
    service.asr = Slow()
    service.speaker = SimpleNamespace(vector=lambda raw: [1.])
    chunk = duplex.CHUNK
    idle = np.zeros(chunk, dtype="float32")
    try:
        service.io.listen(True)
        capture = service.io.recording

        def feed(part):
            nonlocal now
            now += 32
            capture.callback(part[:, None], chunk, SimpleNamespace(currentTime=0., inputBufferAdcTime=-.032), None)
            until(service.io.messages.empty, "pump")

        for _ in range(8):
            feed(idle)
        for i in range(0, len(source) - chunk, chunk):
            feed(source[i:i + chunk])
            if any(k == "onset" for k, _ in messages):
                break
        until(lambda: any(k == "onset" for k, _ in messages), "actual onset")
        detector = service.io.detector
        until(lambda: len(detector.current) > 2, "partial speech")
        raw = list(detector.current)
        assert any(block.any() for block in raw)
        waiting, partial, initial = [np.ones(10000, dtype="float32") for _ in range(3)]
        service.submit(initial, now, True, False)
        assert service.asr.started.wait(3)
        service.submit(partial, now, False, False)
        service.submit(waiting, now, True, False)
        service.control({"op": "clear"})
        boundary = now
        service.asr.finish.set()
        until(lambda: not initial.any(), "in-flight request not cleared")
        assert not detector.current and not detector.ring, "previous phrase retained"
        assert not detector.vad.context.any() and all(not block.any() for block in raw)
        assert not waiting.any() and not partial.any() and not service.requests
        assert service.io.recording is capture and not capture.closed
        # A late callback from the previous period must not occupy the new pre-roll.
        old = now
        now -= 500
        feed(np.ones(chunk, dtype="float32"))
        with service.io.lock:
            assert not service.io.detector.ring, "late input escaped the cutoff"
        now = old
        for _ in range(20):
            feed(idle)
        assert all(not block.any() for block in service.io.detector.ring)
        assert not any(k in ("utterance", "error") for k, _ in messages), messages
        for i in range(0, len(source) - chunk, chunk):
            feed(source[i:i + chunk])
        for _ in range(20):
            feed(idle)
        until(lambda: any(k == "utterance" and data["final"] for k, data in messages), "new speech")
        assert all(data["text"] == "current" and data["start"] >= boundary
                   for k, data in messages if k == "utterance")
        assert len([1 for k, _ in messages if k == "onset"]) == 2, messages
        assert not service.io.dropped
        print("End PASS: unfinished speech, buffered PCM, pending and slow ASR, delayed capture, next utterance")
    finally:
        service.asr.finish.set()
        service.close()
        assert capture.closed


if __name__ == "__main__":
    run()
