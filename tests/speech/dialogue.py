"""A deterministic audio driver for the production speech process, no devices or recordings."""
from collections import deque
from pathlib import Path
import math
import os
import sys
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
import numpy as np
from stimulus import Synth
from duplex import CHUNK, mono, tick, waveform
from stimulus import Segmenter
from worker import Worker, run, send


class Cable:
    def __init__(self, player, publish, submit):
        self.player = player
        self.publish = publish
        self.submit = submit
        self.source = Synth()
        self.detector = None
        self.signal = {}
        self.delay = deque([np.zeros(CHUNK, dtype="float32") for _ in range(4)])
        self.stamp = 0
        self.instrument = False

    def play(self):
        pass

    def listen(self, enabled, *, early=False):
        self.reset()
        self.detector = Segmenter(self.player, self.publish, self.segment, getattr(self, "preview", None)) if enabled else None
        if enabled:
            self.detector.stream = getattr(self, "stream", None)

    def segment(self, raw, start, final, overlap):
        if self.instrument and final:
            send("vad-end", start=time.perf_counter_ns() // 1000)
        self.submit(raw, start, final, overlap)

    def reset(self, tail_ms=0):
        if self.detector is not None:
            self.detector.clear()
        for block in self.delay:
            block.fill(0)

    def close(self):
        self.listen(False)

    def recording(self, words, voice):
        key = words, voice
        if key not in self.signal:
            self.signal[key] = waveform(self.source.say(*key), 24000)
        return self.signal[key]

    def advance(self, cmd):
        spoken = cmd.get("text")
        self.instrument = cmd.get("measure", False)
        answer = cmd.get("answer", False)
        cues = {}
        second = None
        if cmd.get("gesture"):
            # Move the physical test pointer between the two audible parts, without consulting ASR.
            def phrase(text):
                samples = waveform(self.source.say(text, cmd["voice"]), 24000)
                region = np.flatnonzero(abs(samples) > .005)
                return samples[max(0, region[0]-960):region[-1]+960]
            head = phrase("Перетащи вот это")
            tail = phrase("Сюда.")
            silence = np.zeros(4 * CHUNK, dtype="float32")
            body = np.pad(np.concatenate((head, silence, tail)), (16 * CHUNK, 40 * CHUNK))
            cues[16 + math.ceil(len(head) / CHUNK) + 1] = "there"
            cues[20 + math.ceil((len(head) + len(tail)) / CHUNK) + 1] = "away"
            begin = 16 * 32
        elif cmd.get("noise"):
            # Two short breath-like bursts, a repeatable noise control, not a human recording.
            times = np.arange(24000) / 48000
            envelope = np.exp(-((times - .08) / .04)**2) + .62 * np.exp(-((times - .24) / .062)**2)
            samples = np.random.default_rng(59).normal(0., .14, len(times))
            sound = np.convolve(samples, np.hanning(12) / 5.5, "same") * envelope
            body = np.pad(sound.astype("float32"), (16 * CHUNK, 40 * CHUNK))
            begin = 16 * 32
        elif spoken:
            speech = self.recording(spoken, cmd["voice"])
            if cmd.get("correction"):
                # Put both utterances on one audio clock. The gap cannot include
                # synthesis, IPC, or waiting for the first transcript to arrive.
                follow = self.recording(cmd["correction"], cmd["voice"])
                split = int(np.flatnonzero(abs(speech) > .005)[-1]) + 1
                skip = int(np.flatnonzero(abs(follow) > .005)[0])
                gap = np.zeros(48 * cmd["gap"], dtype="float32")
                speech = np.concatenate((speech[:split], gap, follow[skip:]))
                first_end = 16 * CHUNK + split
                second = first_end + len(gap)
            body = np.pad(speech, (16 * CHUNK, (250 if answer else 40) * CHUNK))
            sound = np.flatnonzero(abs(speech) > .005)
            begin = (16 + int(sound[0]) / CHUNK) * 32
            if cmd.get("point"):
                cues[16 + math.ceil((int(sound[-1]) + 1) / CHUNK) + 1] = "away"
        else:
            body = np.zeros(CHUNK * cmd["blocks"], dtype="float32")
            begin = 0.
        self.stamp = tick() + 1 if cmd.get("pace") else max(tick() + 1, self.stamp)
        if cmd.get("pace"):
            send("origin", start=self.stamp)
        already_paused = self.player.paused
        if self.instrument and spoken:
            region = np.flatnonzero(abs(body) > .005)
            begin = int(region[0]) / 48
            end = int(region[-1]) + 1
            length = round(((first_end if second else end) - int(region[0])) / 48)
        start = time.perf_counter()
        if self.instrument and spoken:
            # Windows perf_counter and .NET Stopwatch both use QueryPerformanceCounter.
            send("signal", start=round((start + begin / 1000) * 1e6), position=length)
        pause = None
        for i in range(math.floor(len(body) / CHUNK)):
            if second and i == second // CHUNK and self.instrument:
                send("signal", start=round((start + second / 48000) * 1e6), position=round((end - second) / 48))
            if i in cues:
                send("cue", id=cues[i], start=self.stamp)
            output = self.player.read()
            if answer and np.any(abs(output) > .005):
                first = int(np.flatnonzero(abs(output) > .005)[0])
                send("first-sample", start=time.perf_counter_ns() // 1000 + round(first / 48000 * 1e6))
                break
            self.delay.append(output)
            incoming = body[i*CHUNK:(i+1)*CHUNK] + self.delay.popleft() * cmd.get("echo", .045)
            detector = self.detector
            if detector is not None:
                detector.feed(mono(incoming), self.stamp, self.player.history())
            if not already_paused and self.player.paused and not self.player.finished.is_set() and pause is None:
                pause = round((i+1) * 32 - begin)
            self.stamp += 32
            if cmd.get("pace"):
                time.sleep(max(0., start + .032 * (i+1) - time.perf_counter()))
        self.instrument = False
        self.state("fed", pause)

    def state(self, event, pause=None):
        with self.player.lock:
            send(event, start=pause or 0, position=self.player.position, paused=self.player.paused,
                 kind="finished" if self.player.finished.is_set() else "active",
                 id=str(self.player.generation))


class Conversation(Worker):
    def __init__(self):
        from stimulus import Playback
        super().__init__(lambda publish, submit: Cable(Playback(), publish, submit))

    def control(self, cmd):
        if cmd["op"] == "meter":
            send("meter", id=str(os.getpid()))
        elif cmd["op"] == "advance" and cmd.get("measure"):
            # Like the WASAPI callback, the audio clock runs independently of the command pipe.
            threading.Thread(target=self.io.advance, args=(cmd,), daemon=True).start()
        elif cmd["op"] == "advance":
            self.io.advance(cmd)
        elif cmd["op"] == "snapshot":
            self.io.state("snapshot")
        else:
            super().control(cmd)


if __name__ == "__main__":
    run(Conversation)
