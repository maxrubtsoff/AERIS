"""Local stdin/stdout protocol. Only AERIS owns the private child process pipes."""
import base64
import collections
from concurrent.futures import ThreadPoolExecutor
import ctypes
import json
import os
from pathlib import Path
import re
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
# Small audio blocks do not benefit from a BLAS thread pool. Set this
# only for the private worker, before either numerical library loads.
if __name__ == "__main__":
    os.environ["OPENBLAS_NUM_THREADS"] = "1"
import numpy as np
from engines import RATE, CommandRecognizer, Encoder, Recognizer
from duplex import Sound

out_lock = threading.Lock()


def send(event, **details):
    with out_lock:
        print(json.dumps({"event": event, **details}, ensure_ascii=False, allow_nan=False), flush=True)


def normalize(text):
    return " ".join(re.findall(r"\w+", text.lower().replace("ё", "е")))


def audio_thread(function):
    # WASAPI needs a COM apartment on every thread which starts or closes a stream.
    def run(*args):
        status = ctypes.windll.ole32.CoInitializeEx(None, 0)
        try:
            function(*args)
        finally:
            if status in (0, 1):
                ctypes.windll.ole32.CoUninitialize()
    return run


class Worker:
    def __init__(self, audio=Sound):
        self.io = audio(self.events, self.submit)
        self.io.stream = None
        self.io.early = self.start_early
        self.io.cancel_early = self.cancel_early
        self.ready = threading.Condition()
        self.capture_lock = threading.Lock()
        self.resetting = False
        self.requests = collections.deque(maxlen=6)
        self.early_cache = None
        self.early_cancelled = set()
        self.embeddings = ThreadPoolExecutor(max_workers=1, thread_name_prefix="speaker")
        self.emergency = self.probe = self.ticket = None
        self.stop_words = ()
        self.asr = self.speaker = None
        self.configuration = self.pending_load = self.pending_stop = None
        self.omni = False
        self.stream_start = self.stream_peak = 0
        self.name = "Аэрис"
        self.enrolling = None
        self.running = True
        self.epoch = 0
        self.input = threading.Thread(target=self.recognize, daemon=True)
        self.priority = threading.Thread(target=self.check_stop, daemon=True)
        self.priority.start()
        self.input.start()

    def events(self, event, **values):
        if not self.resetting:
            if event == "gap":
                with self.ready:
                    if not self.resetting:
                        self.lost_turn(values["source"])
                return
            send(event, **values)

    def discard_probe(self):
        if self.probe is not None:
            self.probe[0].fill(0)
        self.probe = self.ticket = None

    def preview(self, raw, start, overlap):
        # Replace a queued pause without blocking the audio pump on either recognizer.
        with self.ready:
            self.discard_probe()
            if self.resetting or self.enrolling or not self.running or not self.stop_words or self.speaker is None:
                raw.fill(0)
                return
            self.ticket = object()
            self.probe = (raw, start, overlap, self.ticket)
            self.ready.notify_all()

    def check_stop(self):
        while self.running:
            with self.ready:
                self.ready.wait_for(lambda: self.pending_stop or self.probe is not None or not self.running)
                if not self.running:
                    return
                config, self.pending_stop = self.pending_stop, None
                if config is None:
                    raw, stamp, overlap, ticket = self.probe
                    self.probe = None
            if config is not None:
                self.prepare_stop(config)
                continue
            try:
                text = self.emergency.decode(raw)
                if ticket != self.ticket or normalize(text) not in self.stop_words:
                    continue
                vector = self.embeddings.submit(self.speaker.vector, raw).result()
                with self.ready:
                    if ticket == self.ticket and vector:
                        send("utterance", kind="interrupt", text=text, words=[], start=stamp,
                             final=False, embedding=vector)
            except Exception:
                # The full turn is still delivered to the main recognizer.
                pass
            finally:
                raw.fill(0)
                vector = text = None

    def discard_requests(self):
        self.discard_probe()
        self.early_cache = None
        self.early_cancelled.clear()
        while self.requests:
            self.requests.popleft()[1].fill(0)

    def start_early(self, raw, start):
        with self.ready:
            if self.resetting or not self.running or self.enrolling or self.io.stream is not None:
                raw.fill(0)
                return
            self.early_cancelled.discard(start)
            # Only enqueue an early local decode when there is room and no final turn is waiting.
            if len(self.requests) >= self.requests.maxlen or any(r[3] is True for r in self.requests):
                raw.fill(0)
                return
            self.requests.append((self.epoch, raw, start, "early", False, None))
            self.ready.notify_all()

    def cancel_early(self, start):
        with self.ready:
            self.early_cancelled.add(start)
            if self.early_cache is not None and self.early_cache[1] == start:
                self.early_cache = None
            kept = collections.deque(maxlen=self.requests.maxlen)
            while self.requests:
                item = self.requests.popleft()
                if item[2] == start and item[3] == "early":
                    item[1].fill(0)
                else:
                    kept.append(item)
            self.requests = kept

    def lost_turn(self, source):
        # Caller holds ready. Retire a decode in flight as well as queued
        # audio, otherwise it could arrive after the gap notification.
        self.epoch += 1
        self.discard_requests()
        send("gap", source=source)

    def submit(self, raw, start, final, overlap):
        with self.ready:
            if self.resetting or not self.running or self.enrolling and not final:
                raw.fill(0)
                return
            if final:
                self.discard_probe()
            # A final hypothesis supersedes pending partials, never the other way round.
            # Keep an already-queued "early" snapshot for this same turn so recognize() can reuse it.
            if self.requests and self.requests[-1][3] is False:
                self.requests.pop()[1].fill(0)
            if len(self.requests) >= self.requests.maxlen:
                raw.fill(0)
                # A missing prefix does not invalidate a complete turn.
                if final:
                    self.lost_turn("overload")
                return
            self.requests.append((self.epoch, raw, start, final, overlap, self.enrolling))
            self.ready.notify_all()

    @audio_thread
    def recognize(self):
        while self.running:
            with self.ready:
                self.ready.wait_for(lambda: self.pending_load or self.requests or not self.running)
                if not self.running:
                    return
                load, self.pending_load = self.pending_load, None
                if load is None:
                    epoch, raw, stamp, final, overlap, enroll = self.requests.popleft()
            if load is not None:
                self.initialize(load)
                continue
            try:
                if epoch != self.epoch:
                    continue
                if enroll:
                    vector = self.embeddings.submit(self.speaker.enrollment, raw, enroll["brief"]).result()
                    with self.capture_lock:
                        if epoch != self.epoch:
                            continue
                        self.io.listen(False)
                        self.enrolling = None
                        with self.ready:
                            self.discard_requests()
                        if len(raw) < (11200 if enroll["brief"] else 16000) or not vector:
                            send("error", source="sample", kind="short")
                            continue
                        clip = base64.b64encode((raw.clip(-1, 1) * 32767).astype("<i2").tobytes()).decode() if enroll["retain"] else None
                        send("sample", id=enroll["id"], embedding=vector, audio=clip)
                    continue
                if final == "early":
                    identity = self.embeddings.submit(self.speaker.vector, raw)
                    try:
                        text, words = self.asr.decode(raw, stamp, self.name, partial=False)
                    finally:
                        vector = identity.result()
                    with self.ready:
                        if epoch == self.epoch and stamp not in self.early_cancelled:
                            self.early_cache = (epoch, stamp, text, words, vector, len(raw))
                    continue
                cached = None
                if final is True:
                    with self.ready:
                        if (self.early_cache is not None and self.early_cache[0] == epoch
                                and self.early_cache[1] == stamp and stamp not in self.early_cancelled):
                            cached = self.early_cache
                            self.early_cache = None
                        self.early_cancelled.discard(stamp)
                if cached is not None:
                    _, _, text, words, vector, _ = cached
                else:
                    # The speaker encoder and ASR read the same immutable buffer. Finish both before wiping it.
                    identity = self.embeddings.submit(self.speaker.vector, raw)
                    try:
                        text, words = self.asr.decode(raw, stamp, self.name, partial=not final)
                    finally:
                        vector = identity.result()
                with self.ready:
                    if epoch != self.epoch or not final and any(r[2] == stamp and r[3] is True for r in self.requests):
                        continue
                    if not normalize(text):
                        if final:
                            send("noise", start=stamp, embedding=vector if self.io.stream else None)
                        continue
                    send("utterance", text=text, words=words, start=stamp, final=final, embedding=vector,
                         through=stamp + round(1000 * len(raw) / RATE),
                         pcm=base64.b64encode((raw.clip(-1, 1) * 32767).astype("<i2").tobytes()).decode()
                         if self.omni and vector and text else None)
            except Exception as exc:
                if epoch == self.epoch:
                    send("error", source="recognizer", kind=type(exc).__name__)
            finally:
                raw.fill(0)
                identity = text = words = vector = clip = enroll = None

    def reset(self, close=False):
        # Never take the device lock while holding ready: VAD submits under the opposite order.
        with self.ready:
            self.resetting = True
            self.epoch += 1
            self.enrolling = None
            self.discard_requests()
        try:
            if close:
                self.io.listen(False)
            else:
                self.io.reset()
        finally:
            with self.ready:
                self.resetting = False

    def pcm(self, start, part):
        if not self.resetting and not self.enrolling:
            # WASAPI levels vary widely. Keep a slowly decaying peak for this
            # utterance only. Local VAD and speaker verification keep the raw signal.
            if start != self.stream_start:
                self.stream_start, self.stream_peak = start, 0
            self.stream_peak = max(float(np.max(np.abs(part))), self.stream_peak * .99)
            gain = min(12., .6 / max(.001, self.stream_peak))
            packet = ((part * gain).clip(-1, 1) * 32767).astype("<i2").tobytes()
            self.events("pcm", start=start, pcm=base64.b64encode(packet).decode())

    def initialize(self, cmd):
        # The decoder thread owns model startup. The pipe remains available
        # for off/clear and queued audio keeps its original capture timestamps.
        try:
            if hasattr(self.io, "attach"):
                detector = self.io.segmenter()
                with self.capture_lock:
                    if self.configuration is not cmd or not self.running:
                        return
                    self.io.attach(detector)
            speaker = self.speaker or Encoder()
            asr = self.asr if self.asr and self.asr.mode == cmd["mode"] else Recognizer(cmd["mode"])
            asr.vocabulary = cmd.get("vocabulary", "")
            if "language" in cmd:
                asr.language = cmd.get("language") or None
            asr.short_prompt = cmd.get("shortPrompt", "")
            with self.capture_lock:
                if self.configuration is not cmd or not self.running:
                    return
                self.asr, self.speaker = asr, speaker
                send("listening", id=cmd.get("id"), device=asr.device,
                     source="warming" if getattr(self.io, "first_block", False) else None,
                     kind="interrupt" if self.stop_words else None)
        except Exception as error:
            with self.capture_lock:
                if self.configuration is cmd and self.running:
                    self.reset(close=True)
                    send("error", source="audio", kind=type(error).__name__)

    def prepare_stop(self, cmd):
        try:
            emergency = self.emergency or CommandRecognizer()
        except Exception:
            return
        with self.capture_lock:
            if self.configuration is cmd and self.running:
                self.emergency = emergency
                phrase = cmd["stop"]
                self.stop_words = (normalize(phrase), normalize(self.name + " " + phrase))

    def configure(self, cmd):
        cmd = dict(cmd)
        self.configuration = cmd
        self.reset(close=True)
        self.io.stream = self.pcm if cmd["op"] == "listen" and cmd.get("stream") else None
        self.omni = cmd["op"] == "listen" and cmd.get("omni", False)
        with self.ready:
            self.io.preview = None
            self.stop_words = ()
            self.pending_load = self.pending_stop = None
        if cmd["op"] == "off":
            return
        if cmd["op"] == "enroll":
            self.speaker = self.speaker or Encoder()
            self.enrolling = cmd
            self.io.listen(True)
            send("listening", id=cmd.get("id"), device="enroll")
            return
        self.name = cmd["name"]
        stop_phrase = cmd.get("stop") or ""
        # GigaAM-v4 fast stop model is Cyrillic-only; skip it for non-Cyrillic stop phrases.
        fast_stop = cmd["mode"] == "auto" and bool(stop_phrase) and bool(re.search(r"[а-яё]", stop_phrase.lower()))
        if fast_stop:
            self.io.preview = self.preview
        self.io.listen(True, early=True)
        with self.ready:
            self.pending_load = cmd
            if fast_stop:
                self.pending_stop = cmd
            self.ready.notify_all()

    def control(self, cmd):
        op = cmd["op"]
        if op in ("listen", "off", "enroll"):
            with self.capture_lock:
                self.configure(cmd)
        elif op == "meter":
            self.io.meter = bool(cmd.get("enabled"))
        elif op == "clear":
            with self.capture_lock:
                self.reset()

    def close(self):
        self.running = False
        with self.capture_lock:
            self.reset()
        with self.ready:
            self.ready.notify_all()
        self.io.close()
        self.input.join(timeout=2)
        self.priority.join(timeout=2)
        self.embeddings.shutdown(wait=False, cancel_futures=True)


def run(factory=Worker):
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")
    # Load native resampling code on the main thread before WASAPI starts
    # callbacks. A blocked DLL import here used to strand the VAD queue.
    if factory is Worker:
        from scipy import signal
    worker = factory()
    send("ready")
    try:
        for line in sys.stdin:
            try:
                message = json.loads(line)
                if message["op"] == "exit":
                    break
                worker.control(message)
                if message.get("request"):
                    send("applied", id=message["request"])
            except Exception as error:
                send("error", source="audio", kind=type(error).__name__)
    finally:
        worker.close()


if __name__ == "__main__":
    run()
