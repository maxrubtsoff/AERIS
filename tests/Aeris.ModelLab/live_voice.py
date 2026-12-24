"""One local speech segment from WASAPI. No recording on disk."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import queue
import struct
import sys
import threading
import time
import winsound

import numpy as np
import sounddevice as sd

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from duplex import CHUNK, Segmenter, mono

output = sys.stdout.buffer
lock = threading.Lock()


def packet(data):
    with lock:
        output.write(data)
        output.flush()


def send(start, part):
    pcm = (np.clip(part, -1, 1) * 32767).astype("<i2").tobytes()
    packet(struct.pack("<I", len(pcm)) + pcm)


def listen(decoder=None):
    blocks = queue.Queue(maxsize=400)
    end_ms = None
    stamps = []
    paused = False
    device = next(a for a in sd.query_hostapis() if a["name"] == "Windows WASAPI")

    def read(data, frames, timing, status):
        # Map the end of the last voiced block to the system performance
        # counter shared with Stopwatch. Queueing and trailing silence count.
        age = timing.currentTime - timing.inputBufferAdcTime - frames / 48000
        valid = not status and frames == CHUNK and -.05 <= age < .5
        end = time.perf_counter_ns() - round(max(0, age) * 1e9)
        blocks.put_nowait((valid, end, data[:, 0].copy()))

    def event(kind, **fields):
        nonlocal end_ms
        if kind == "endpoint":
            end_ms = fields["through"]

    # Decode at most one hypothesis at a time. Never queue a backlog of
    # obsolete hypotheses or hold up the microphone while decoding.
    finished = threading.Event()
    work = None

    def decode(audio):
        try:
            text = decoder.decode(audio).encode("utf-8")
            if text and len(text) <= 4096 and not finished.is_set():
                packet(struct.pack("<i", -len(text)) + text)
        finally:
            audio.fill(0)

    segment = Segmenter(event, lambda *_: None)
    segment.stream = send
    with ThreadPoolExecutor(max_workers=1) as pool, sd.InputStream(
            device=device["default_input_device"], samplerate=48000, channels=1,
            dtype="float32", blocksize=CHUNK, callback=read):
        winsound.Beep(880, 150)
        for i in range(900):
            valid, end, data = blocks.get(timeout=2)
            if not valid:
                raise RuntimeError("WASAPI discontinuity")
            stamps.append(end)
            segment.feed(mono(data), i * 32)
            # Inform the coordinator after 160 ms of silence. This is
            # independent of the words, language and surrounding application.
            if segment.current and (segment.silence >= 5) != paused:
                paused = not paused
                packet(struct.pack("<i", -65536 if paused else -65537))
            if decoder and segment.current and (work is None or work.done()):
                length = len(segment.current)
                if length >= 20 and (length % 5 == 0 or segment.silence == 3):
                    if work is not None:
                        work.result()
                    work = pool.submit(decode, np.concatenate(segment.current))
            if end_ms is not None:
                finished.set()
                if not 0 < end_ms <= len(stamps) * 32:
                    raise RuntimeError("invalid speech boundary")
                packet(struct.pack("<Iq", 0, stamps[end_ms // 32 - 1]))
                return
            if (not segment.current and i >= 500) or len(segment.current) > 370:
                break
    raise RuntimeError("no complete utterance")


if __name__ == "__main__":
    # Ready only when the VAD is loaded. Confirm both processes share the clock.
    from engines import Detector
    Detector().speech(np.zeros(512, dtype="float32"))
    local = None
    if "--human-local" in sys.argv:
        from engines import CommandRecognizer
        local = CommandRecognizer(threads=3)
        local.decode(np.zeros(16000, dtype="float32"))
    output.write(b"R" + struct.pack("<q", time.perf_counter_ns()))
    output.flush()
    if sys.stdin.buffer.read(1) == b"G":
        listen(local)
