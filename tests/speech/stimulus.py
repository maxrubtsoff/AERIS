"""Test-only audio fixtures. The shipped worker has no output device or synthesizer."""
from collections import deque
import re
import threading
import numpy as np
from scipy import signal
from engines import ROOT, verify
from duplex import CHUNK, SYSTEM_RATE, Segmenter as Capture, Sound as Input

VOICES = ("eugene", "aidar", "kseniya", "baya", "xenia")


class Synth:
    def __init__(self):
        import torch
        torch.set_num_threads(4)
        file = ROOT / "silero/v5_6_ru.pt"
        verify(file, "04cc9b1d08ce38bcaa9d02c488d80d3e6806d17f7eaa7c95982f36a3cbf50b2e")
        self.model = torch.package.PackageImporter(str(file)).load_pickle("tts_models", "model")

    def say(self, text, voice="eugene"):
        import torch
        if voice not in VOICES:
            raise ValueError("Unknown voice")
        text = re.sub(r"[<>*_]", " ", text).replace("₽", " рублей ")
        with torch.inference_mode():
            audio = self.model.apply_tts(text=text, speaker=voice, sample_rate=24000)
        return audio.clamp(-1, 1).numpy().astype("float32")


class Playback:
    def __init__(self):
        self.lock = threading.Lock()
        self.pending = deque()
        self.cursor = 0
        self.position = 0
        self.paused = False
        self.held = False
        self.listening = None
        self.generation = 0
        self.busy = False
        self.finished = threading.Event()
        self.finished.set()
        self.reference = deque(maxlen=23)

    def replace(self, wipe=False):
        with self.lock:
            self.generation += 1
            if wipe:
                for block in (*self.reference, *self.pending):
                    block.fill(0)
                self.reference.clear()
            self.pending.clear()
            self.cursor = self.position = 0
            if wipe:
                self.listening = None
            self.paused = self.listening is not None
            self.held = False
            self.busy = False
            self.finished.set()
            return self.generation

    def append(self, generation, audio):
        with self.lock:
            if generation == self.generation and len(audio):
                self.pending.append(audio)
                self.finished.clear()

    def pause(self, hold=False):
        with self.lock:
            self.paused = True
            self.held |= hold
            return self.position

    def await_turn(self, stamp):
        with self.lock:
            self.listening = stamp
            self.paused = True

    def complete_turn(self, stamp=None):
        with self.lock:
            if stamp is None or self.listening == stamp:
                self.listening = None

    def resume(self, explicit=False):
        with self.lock:
            if explicit:
                self.held = False
            self.paused = self.held or self.listening is not None

    def read(self):
        output = np.zeros(CHUNK, dtype="float32")
        with self.lock:
            n = 0
            while self.pending and not self.paused and n < CHUNK:
                audio = self.pending[0]
                use = min(CHUNK - n, len(audio) - self.cursor)
                output[n:n + use] = audio[self.cursor:self.cursor + use]
                self.cursor += use
                self.position += use
                n += use
                if self.cursor == len(audio):
                    self.cursor = 0
                    self.pending.popleft()
            if not self.pending and not self.busy:
                self.finished.set()
            self.reference.append(output[::3].copy())
        return output

    def history(self):
        with self.lock:
            return tuple(self.reference)


class Echo:
    """Track short-term far-end correlation before VAD. Delay includes device and driver buffering."""
    def __init__(self):
        self.recent = deque(maxlen=3)
        self.last = 0
        self.peak = 0.
        self.ratio = 0.
        self.echoes = 0
        self.path = deque(maxlen=4)

    def filter(self, block, reference):
        self.recent.append(block)
        if len(reference) < len(self.recent) or not any(np.max(np.abs(x)) > .002 for x in reference):
            self.peak = 0.
            self.path.clear()
            self.last = 0
            return block
        far = np.concatenate(reference)
        near = np.concatenate(self.recent)
        # Compare the same interval across all likely playback delays using a normalized dot product.
        xy = signal.correlate(far, near, mode="valid", method="fft")
        energy = np.cumsum(np.r_[0., far.astype("float64")**2])
        xx = energy[len(near):] - energy[:-len(near)]
        yy = float(near @ near)
        similarity = np.abs(xy) / np.sqrt((xx + 1e-4) * (yy + 1e-6))
        best = int(np.argmax(similarity))
        self.peak = float(similarity[best])
        self.ratio = float(np.sqrt(yy / max(xx[best], 1e-8)))
        # A stable direct echo (e.g. monitoring or a loopback) has a measurable delay
        # and gain. Subtract that path when a second voice dominates the current block.
        # Searching the full history for a new peak then often matches unrelated vowels.
        if self.peak >= .88 and xx[best] > .01:
            self.path.append((len(far) - len(near) - best, xy[best] / xx[best]))
        if len(self.path) == self.path.maxlen:
            delays, gains = zip(*self.path)
            if max(delays) == min(delays) and max(gains) - min(gains) < .05:
                end = len(far) - delays[-1]
                projected = far[end-len(block):end] * np.float32(sum(gains) / len(gains))
                residual = block - projected
                energy = projected @ projected
                if residual @ residual > 2 * energy + .002:
                    self.last = 0
                    # The echo path may just have disappeared. Do not mix it back in.
                    return residual if block @ projected > .5 * energy else block
        if self.peak >= .25 and self.ratio < 2.5:
            self.last = 2
        elif self.last:
            self.last -= 1
        else:
            return block
        self.echoes += 1
        return np.zeros_like(block)


class Segmenter(Capture):
    def __init__(self, player, publish, submit, preview=None):
        self.player = player
        self.echo = Echo()
        self.overlap = False

        def event(kind, **values):
            if kind == "onset":
                self.overlap = not self.player.finished.is_set()
                values.update(paused=self.overlap, position=self.player.pause())
            publish(kind, **values)

        def audio(raw, start, final, _):
            submit(raw, start, final, self.overlap)

        super().__init__(event, audio, preview)

    def clear(self):
        super().clear()
        for block in self.echo.recent:
            block.fill(0)
        self.echo = Echo()

    def feed(self, raw, stamp, reference=None):
        if reference is None:
            reference = self.player.history()
        super().feed(self.echo.filter(raw, reference), stamp)


class Sound(Input):
    def __init__(self, player, publish, submit):
        self.player = player
        self.speaking = None
        super().__init__(publish, submit)

    def segmenter(self):
        return Segmenter(self.player, self.publish, self.submit, getattr(self, "preview", None))

    def play(self):
        with self.lock:
            if self.speaking is not None:
                return
            device = self.api["default_output_device"]
            if device < 0:
                raise RuntimeError("No audio output")
            def output(outdata, frames, times, status):
                outdata[:] = self.player.read()[:, None]
            channels = min(2, self.sd.query_devices(device)["max_output_channels"])
            stream = self.sd.OutputStream(device=device, channels=channels, samplerate=SYSTEM_RATE,
                                          blocksize=CHUNK, dtype="float32", callback=output, latency="low")
            stream.start()
            self.speaking = stream

    def close(self):
        super().close()
        if self.speaking is not None:
            self.speaking.abort()
            self.speaking.close()
            self.speaking = None
