"""Hold VAD and ASR separately. No microphone, model weights, synthesis or network."""
from pathlib import Path
import sys
import threading
from types import SimpleNamespace
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import duplex
import worker
from emergency import wait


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


def run(boundary):
    now = 10000
    events, decoded = [], []
    vad = threading.Event()
    asr = threading.Event()
    sys.modules["sounddevice"] = SimpleNamespace(InputStream=Stream, query_hostapis=lambda: [
        {"name": "Windows WASAPI", "default_input_device": 1}])
    duplex.tick = lambda: now
    duplex.mono = lambda frame: frame[::3].copy()

    class Detector:
        def __init__(self):
            assert vad.wait(4)

        def speech(self, block):
            return float(block[0])

        def reset(self):
            pass

    class Model:
        def __init__(self, mode):
            assert asr.wait(4)
            self.device = self.mode = mode

        def decode(self, raw, stamp, *args, **kwargs):
            decoded.append((stamp, raw.copy()))
            return "text", []

    worker.send = lambda event, **info: events.append(event)
    duplex.Detector = Detector
    worker.Recognizer = Model
    worker.Encoder = lambda: SimpleNamespace(vector=lambda raw: [1.])
    service = worker.Worker()
    try:
        service.control(dict(op="listen", mode="cpu", name="name"))
        capture = service.io.recording
        assert capture and not events
        for n in range(64):
            now += 32
            samples = np.full((duplex.CHUNK, 1), 1. if n < 8 else 0., dtype="float32")
            capture.callback(samples, len(samples), SimpleNamespace(currentTime=0., inputBufferAdcTime=-.032), None)
        wait(lambda: "capturing" in events)
        assert events == ["capturing"] and not service.io.dropped
        vad.set()
        wait(lambda: bool(service.requests))
        assert not decoded and "listening" not in events
        raw = service.requests[0][1]
        if boundary:
            service.control(dict(op=boundary))
            assert not raw.any() and not service.requests
        asr.set()
        if boundary == "off":
            assert capture.closed
        elif boundary == "clear":
            wait(lambda: "listening" in events)
            assert not capture.closed
        else:
            wait(lambda: "utterance" in events and not raw.any())
            assert events.count("utterance") == len(decoded) == 1
            stamp, samples = decoded[0]
            assert stamp == 10000 and np.all(samples[:8 * duplex.BLOCK] == 1)
        if boundary:
            assert not decoded
    finally:
        vad.set()
        asr.set()
        service.close()
    if boundary == "off":
        assert "listening" not in events and not decoded


if __name__ == "__main__":
    for op in (None, "clear", "off"):
        run(op)
    print("Startup audio, timestamps, clear, off PASS")
