"""Short WASAPI loop through real speakers and microphone. No microphone recordings on disk."""
import hashlib
from pathlib import Path
import sys
import numpy as np
import sounddevice as sd
from scipy.signal import resample_poly

root = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(root / 'tests/speech'), str(root / 'src/Aeris/Speech')]
from stimulus import Synth

# Cache only the generated stimulus. Never write microphone audio.
cache = root / "artifacts/model-lab/stimuli" / (hashlib.sha256(
    ("silero-v5_6-eugene:" + sys.argv[1]).encode()).hexdigest() + ".npy")
if cache.exists():
    tone = np.load(cache, allow_pickle=False)
else:
    tone = resample_poly(Synth().say(sys.argv[1]), 2, 1)
    cache.parent.mkdir(parents=True, exist_ok=True)
    np.save(cache, tone, allow_pickle=False)
if not 0 < len(tone) < 48000 * 12:
    raise ValueError("unexpected fixture duration")
device = next(a for a in sd.query_hostapis() if a["name"] == "Windows WASAPI")
if "--stream" in sys.argv[2:]:
    # Preserve the same padding, devices and stimulus as the buffered check.
    playback = np.pad(tone, (14400, 33600))
    sys.stdout.buffer.write(b"R")
    sys.stdout.buffer.flush()
    if sys.stdin.buffer.read(1) != b"G":
        sys.exit(1)
    if "--clean" in sys.argv[2:]:
        import time
        for start in range(0, len(playback), 4800):
            samples = playback[start:start + 4800]
            time.sleep(len(samples) / 48000)
            pcm = resample_poly(samples, 1, 3)
            sys.stdout.buffer.write((np.clip(pcm, -1, 1) * 32767).astype("<i2").tobytes())
            sys.stdout.buffer.flush()
        sys.exit(0)
    if "--levels" in sys.argv[2:]:
        from scipy.signal import correlate
        # A single playback supplies both gain settings. Keep the extra tail
        # locally to check whether the old capture window cut off playback.
        with sd.InputStream(device=device["default_input_device"], samplerate=48000,
                            channels=1, dtype="float32") as source:
            sd.play(playback, samplerate=48000, device=device["default_output_device"])
            try:
                chunks = []
                for start in range(0, len(playback) + 48000, 4800):
                    data, lost = source.read(min(4800, len(playback) + 48000 - start))
                    if lost:
                        raise RuntimeError("WASAPI overflow")
                    chunks.append(data[:, 0].copy())
            finally:
                sd.stop()
        capture = np.concatenate(chunks)
        reference = playback.astype("float32")
        corr = np.abs(correlate(capture, reference, mode="full", method="fft"))
        lag = int(np.argmax(corr)) - len(reference) + 1
        score = corr.max() / (np.linalg.norm(reference) * np.linalg.norm(capture) + 1e-10)
        print(f"acoustic lag_ms={lag/48:.1f} correlation={score:.3f} margin_ms={(33600-lag)/48:.1f}",
              file=sys.stderr)
        pcm = resample_poly(capture[:len(playback)], 1, 3)
        sys.stdout.buffer.write((np.clip(pcm, -1, 1) * 32767).astype("<i2").tobytes())
        sys.exit(0)
    with sd.InputStream(device=device["default_input_device"], samplerate=48000,
                        channels=1, dtype="float32") as source:
        sd.play(playback, samplerate=48000, device=device["default_output_device"])
        try:
            for start in range(0, len(playback), 4800):
                samples, lost = source.read(min(4800, len(playback) - start))
                if lost:
                    raise RuntimeError("WASAPI overflow")
                pcm = resample_poly(samples[:, 0], 1, 3)
                sys.stdout.buffer.write((np.clip(pcm, -1, 1) * 32767).astype("<i2").tobytes())
                sys.stdout.buffer.flush()
        finally:
            sd.stop()
    sys.exit(0)

capture = sd.playrec(np.pad(tone, (14400, 33600)), samplerate=48000, channels=1,
                     dtype="float32", blocking=True,
                     device=(device["default_input_device"], device["default_output_device"]))
signal = resample_poly(capture[:, 0], 1, 3)
if np.max(np.abs(signal)) < .003:
    raise ValueError("microphone was silent")
sys.stdout.buffer.write((np.clip(signal, -1, 1) * 32767).astype('<i2').tobytes())
