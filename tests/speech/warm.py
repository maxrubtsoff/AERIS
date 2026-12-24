"""Old configuration and protocol messages cannot enable synthesized output."""
from pathlib import Path
import sys
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import worker
from emergency import Silent, wait


def run():
    events = []
    worker.send = lambda event, **values: events.append(event)
    service = worker.Worker(Silent)
    service.speaker = object()
    service.asr = SimpleNamespace(mode="cpu", device="cpu")
    try:
        service.control(dict(op="listen", mode="cpu", name="Аэрис", warmVoice="eugene"))
        wait(lambda: events)
        service.control(dict(op="say", text="Тест.", voice="eugene"))
        for op in ("pause", "resume", "silence", "continue", "clear"):
            service.control(dict(op=op))
        assert not hasattr(service, "output") and not hasattr(service, "tts")
        assert events == ["listening"], events
        print("Legacy warmup and speech disabled")
    finally:
        service.close()


if __name__ == "__main__":
    run()
