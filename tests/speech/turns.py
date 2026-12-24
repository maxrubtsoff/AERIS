"""Keep overlapping input turns distinct, even with an obsolete playback request."""
from pathlib import Path
import sys
import threading
from types import SimpleNamespace
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import worker


class Silent:
    def __init__(self, *args):
        pass

    def reset(self, tail=0):
        pass

    def close(self):
        pass


def run():
    decoded = threading.Event()
    started = threading.Event()
    release = threading.Event()
    output = threading.Event()
    events = []

    def decode(raw, stamp, *args, **kwargs):
        if stamp == 1:
            started.set()
            assert release.wait(5)
        return "", []

    def send(event, **details):
        events.append(event)
        if event == "noise":
            decoded.set()
        if event == "speaking":
            output.set()

    worker.send = send
    service = worker.Worker(Silent)
    service.speaker = SimpleNamespace(vector=lambda raw: [1.])
    service.asr = SimpleNamespace(decode=decode)
    try:
        service.events("onset", start=1)
        service.submit(np.ones(4000, dtype="float32"), 1, True, False)
        assert started.wait(3)
        service.events("onset", start=2)
        service.control({"op": "say", "voice": "eugene", "text": "Результат."})
        release.set()
        assert decoded.wait(3)
        decoded.clear()
        service.submit(np.ones(4000, dtype="float32"), 2, True, False)
        assert decoded.wait(3)
        assert events == ["onset", "onset", "noise", "noise"] and not output.is_set(), events
        print("Turns PASS: microphone input only")
    finally:
        release.set()
        service.close()


if __name__ == "__main__":
    run()
