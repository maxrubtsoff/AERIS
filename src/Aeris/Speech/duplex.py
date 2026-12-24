"""WASAPI microphone input and rolling speech capture."""
from collections import deque
import ctypes
import queue
import threading
import time

import numpy as np
from engines import BLOCK, RATE, Detector

SYSTEM_RATE = 48000
CHUNK = BLOCK * 3
_tick = ctypes.windll.kernel32.GetTickCount64
_tick.restype = ctypes.c_uint64


def tick():
    return int(_tick())


def waveform(x, rate):
    from scipy import signal
    return signal.resample_poly(x, SYSTEM_RATE, rate).astype("float32")


def mono(x):
    from scipy import signal
    return signal.resample_poly(x, 1, 3).astype("float32")


class Segmenter:
    # Preview the first pause, but keep the same end-of-turn boundary for all commands.
    # Decode the first voiced prefix after ~640 ms. Later prefixes replace each
    # other in the worker queue. Keep the final endpoint independent of ASR.
    FIRST = 20
    UPDATE = 30
    PREVIEW = 3
    EARLY_PAUSE = 8
    END = 12
    MEDIUM_SPEECH = 95
    MEDIUM_END = 20
    LONG_SPEECH = 190
    LONG_END = 27

    def __init__(self, publish, submit, preview=None, early=None, cancel_early=None):
        self.preview = preview
        self.early = early
        self.cancel_early = cancel_early
        self.stream = None
        self.vad = Detector()
        self.publish = publish
        self.submit = submit
        self.ring = deque(maxlen=13)
        self.current = []
        self.silence = self.on = self.since = 0
        self.start = self.recover = 0
        self.speech_peak = 0.0
        self.low_energy_run = 0
        self.early_sent = False

    def clear(self):
        for block in (*self.ring, *self.current):
            block.fill(0)
        self.ring.clear()
        self.current.clear()
        self.vad.reset()
        self.silence = self.on = self.since = self.start = self.recover = 0
        self.speech_peak = 0.0
        self.low_energy_run = 0
        self.early_sent = False

    def feed(self, part, stamp):
        level = self.vad.speech(part)
        rms = float(np.sqrt(np.mean(part * part))) if len(part) else 0.0
        voiced = level >= .48 and np.max(np.abs(part)) >= .003
        if self.recover:
            # Never splice the tail of a damaged request onto a new one.
            self.recover = self.END if level >= .26 else self.recover - 1
            part.fill(0)
            return
        if not self.current:
            self.ring.append(part)
            self.on = self.on + 1 if voiced else 0
            if self.on < 2:
                return
            self.current = list(self.ring)
            self.start = stamp - 32 * (len(self.current) - 1)
            self.silence = self.since = 0
            self.speech_peak = rms
            self.low_energy_run = 0
            self.early_sent = False
            # start includes pre-roll for the decoder. voicedAt is the first
            # positive block, on the same timeline as the word offsets.
            self.publish("onset", start=self.start, voicedAt=self.start + (len(self.current) - 2) * 32)
            if self.stream:
                self.stream(self.start, np.concatenate(self.current))
            self.next_update = self.FIRST
            self.ring.clear()
            return
        self.current.append(part)
        if self.stream:
            self.stream(self.start, part)
        self.since += 1
        if voiced:
            self.speech_peak = max(rms, self.speech_peak * 0.92 + rms * 0.08)
            self.low_energy_run = 0
        elif self.speech_peak > 0.015 and rms <= self.speech_peak * 0.25:
            self.low_energy_run += 1
        else:
            self.low_energy_run = 0
        # Longer multi-sentence commands need more breath-pause room (~0.64-0.86 s),
        # while short commands (< 3 s) stay snappy (~0.38 s).
        blocks = len(self.current)
        end_limit = self.LONG_END if blocks >= self.LONG_SPEECH else (
            self.MEDIUM_END if blocks >= self.MEDIUM_SPEECH else self.END)
        # Noise escape: steady low-level room/fan hum well below speaker volume still closes the turn.
        steady_low_noise = self.low_energy_run >= end_limit
        previous_silence = self.silence
        if voiced or (level >= .26 and np.any(part) and not steady_low_noise):
            self.silence = 0
        else:
            self.silence += 1
        # Invalidate an early local STT snapshot if the speaker resumes (even softly).
        if self.early_sent and (self.silence == 0 or rms > max(0.008, self.speech_peak * 0.18)):
            self.early_sent = False
            if self.cancel_early:
                self.cancel_early(self.start)
        # A pause can start planning but cannot authorize any action.
        if self.stream and (self.silence == 5 or previous_silence >= 5 and not self.silence):
            self.publish("speechPause", start=self.start, paused=self.silence == 5)
        # A long utterance is split at a pause or the model window. It does not impose a task timeout.
        if self.silence >= end_limit or len(self.current) >= 860:
            self.publish("endpoint", start=self.start, through=self.start + (len(self.current) - self.silence) * 32)
            self.submit(np.concatenate(self.current), self.start, True, False)
            self.current.clear()
            self.on = self.silence = self.since = 0
            self.speech_peak = 0.0
            self.low_energy_run = 0
            self.early_sent = False
            self.vad.reset()
        elif self.silence == self.PREVIEW and self.preview and len(self.current) <= 125:
            self.preview(np.concatenate(self.current), self.start, False)
        elif (self.stream is None and self.early is not None and not self.early_sent
              and self.silence == self.EARLY_PAUSE and len(self.current) >= 8):
            self.early_sent = True
            self.early(np.concatenate(self.current), self.start)
        elif self.since >= self.next_update and self.silence == 0:
            self.since = 0
            self.next_update = self.UPDATE
            self.submit(np.concatenate(self.current), self.start, False, False)


class Sound:
    def __init__(self, publish, submit):
        import sounddevice as sd
        self.sd = sd
        self.publish = publish
        self.submit = submit
        self.recording = self.detector = None
        # Up to 12 seconds of PCM during VAD initialization. Restore the
        # normal one-second backpressure limit once the backlog drains.
        self.messages = queue.Queue(maxsize=375)
        self.warming = False
        self.first_block = False
        self.lock = threading.RLock()
        self.attached = threading.Condition(self.lock)
        self.epoch = 0
        self.after = 0
        self.dropped = self.accounted = 0
        self.meter = False
        self.exiting = False
        self.api = next(a for a in sd.query_hostapis() if a["name"] == "Windows WASAPI")
        self.consumer = threading.Thread(target=self.process, name="speech detector", daemon=True)
        self.consumer.start()

    def segmenter(self):
        # Prime the resampler off the device lock, before draining.
        mono(np.zeros(CHUNK, dtype="float32"))
        detector = Segmenter(self.publish, self.submit, getattr(self, "preview", None),
                             getattr(self, "early", None), getattr(self, "cancel_early", None))
        detector.stream = getattr(self, "stream", None)
        return detector

    def reset(self, tail_ms=0):
        # A session boundary must also cut an utterance which has not reached ASR yet.
        # The input stream stays open so detection of the next wake word can continue.
        with self.lock:
            self.after = tick() + tail_ms
            self.epoch += 1
            self.attached.notify_all()
            self.accounted = self.dropped
            if self.detector is not None:
                self.detector.clear()
            while True:
                try:
                    self.messages.get_nowait()[2].fill(0)
                except queue.Empty:
                    break

    def attach(self, detector):
        with self.attached:
            self.detector = detector
            self.attached.notify_all()

    def listen(self, enabled, *, early=False):
        with self.lock:
            if self.recording is not None:
                self.recording.abort()
                self.recording.close()
                self.recording = None
            self.reset()
            if not enabled:
                self.detector = None
                return
            device = self.api["default_input_device"]
            if device < 0:
                raise RuntimeError("No microphone")
            self.detector = None if early else self.segmenter()
            self.warming = self.first_block = early
            def capture(indata, frames, times, status):
                epoch = self.epoch
                stamp = tick() - 32 - round(max(0., times.currentTime - times.inputBufferAdcTime - .032) * 1000)
                if stamp < self.after:
                    return
                if getattr(status, "input_overflow", False):
                    self.dropped += 1
                if not self.warming and self.messages.qsize() >= 32:
                    self.dropped += 1
                    return
                copy = indata[:, 0].copy()
                try:
                    self.messages.put_nowait((epoch, stamp, copy))
                except queue.Full:
                    copy.fill(0)
                    self.dropped += 1
            stream = self.sd.InputStream(device=device, channels=1, samplerate=SYSTEM_RATE,
                                         blocksize=CHUNK, dtype="float32", callback=capture, latency="low")
            try:
                stream.start()
            except Exception:
                stream.close()
                raise
            self.recording = stream

    def process(self):
        peak, until, generation = 0., 0, -1
        while not self.exiting:
            try:
                epoch, stamp, audio = self.messages.get(timeout=.25)
            except queue.Empty:
                continue
            try:
                with self.lock:
                    if epoch != self.epoch or stamp < self.after:
                        continue
                    if self.first_block:
                        self.publish("capturing")
                        self.first_block = False
                    self.attached.wait_for(lambda: epoch != self.epoch or self.detector is not None)
                    if epoch == self.epoch and self.detector is not None:
                        if self.warming and self.messages.qsize() < 32:
                            self.warming = False
                        if self.dropped != self.accounted:
                            # Drain on the consumer, never block the WASAPI callback.
                            self.reset()
                            self.detector.recover = self.detector.END
                            self.publish("gap", source="microphone")
                            continue
                        self.detector.feed(mono(audio), stamp)
                        # Report only the peak of the existing stream while
                        # opt-in diagnostics are active.
                        if not self.meter or generation != epoch:
                            peak, until, generation = 0., stamp, epoch
                        if self.meter:
                            peak = max(peak, float(np.max(np.abs(audio))))
                            if stamp >= until:
                                self.publish("meter", through=stamp + 32, level=min(1., peak))
                                peak, until = 0., stamp + 240
            except Exception as exc:
                self.reset()
                self.publish("error", source="detector", kind=type(exc).__name__)
                time.sleep(.25)
            finally:
                audio.fill(0)

    def close(self):
        self.exiting = True
        self.listen(False)
        self.consumer.join(timeout=1)
