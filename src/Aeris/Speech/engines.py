"""Offline multilingual speech recognition and speaker embeddings. No microphone or networking here."""
import hashlib
from itertools import islice
import os
from pathlib import Path
import re
import time

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TOKENIZERS_PARALLELISM"] = "false"
import numpy as np

ROOT = Path(os.environ.get("AERIS_ASSETS", str(Path(os.environ["LOCALAPPDATA"]) / "AERIS/assets")))
SPEAKER = Path(os.environ["LOCALAPPDATA"]) / "AERIS/tools/speaker/wespeaker_en_voxceleb_resnet34_LM.onnx"
RATE = 16000
BLOCK = 512
dlls = []


def verify(file, digest):
    with open(file, "rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
            raise ValueError("Invalid local model")


class Encoder:
    def __init__(self):
        import sherpa_onnx as sh
        verify(SPEAKER, "ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b")
        config = sh.SpeakerEmbeddingExtractorConfig(model=str(SPEAKER), num_threads=2)
        self.model = sh.SpeakerEmbeddingExtractor(config)

    def vector(self, raw):
        if len(raw) < 4000 or np.max(np.abs(raw)) < 0.003:
            return []
        # A 400 ms pre-roll is important to Whisper but dominates the spectrum of a short speaker sample.
        n = len(raw) // 320
        energy = np.mean(raw[:n * 320].reshape(n, 320)**2, axis=1)
        voiced = np.flatnonzero(energy >= max(energy.max() * .002, 1e-7))
        if not len(voiced):
            return []
        begin, end = max(0, voiced[0] - 3) * 320, min(n, voiced[-1] + 4) * 320
        if end - begin >= 4000:
            raw = raw[begin:end]
        stream = self.model.create_stream()
        stream.accept_waveform(RATE, raw)
        stream.input_finished()
        if not self.model.is_ready(stream):
            return []
        value = np.asarray(self.model.compute(stream), dtype="float32")
        return (value / max(np.linalg.norm(value), 1e-8)).tolist() if np.isfinite(value).all() else []

    def enrollment(self, raw, brief):
        from scipy.signal import resample_poly
        base = self.vector(raw)
        if not base:
            return []
        # Tolerate small changes of pitch and speed without extra work on live commands.
        shift = 2 if brief else 3
        vectors = [base]
        for offset in (-shift, shift):
            variant = resample_poly(raw, 100 + offset, 100).astype("float32", copy=False)
            try:
                embedding = self.vector(variant)
                if embedding:
                    vectors.append(embedding)
            finally:
                variant.fill(0)
        center = np.mean(vectors, axis=0)
        return (center / max(np.linalg.norm(center), 1e-8)).tolist()


class Recognizer:
    def __init__(self, mode="auto", language="ru"):
        from faster_whisper import WhisperModel
        from faster_whisper.feature_extractor import FeatureExtractor
        self.mode = mode
        self.language = language
        self.short_prompt = ""
        self.vocabulary = ""
        cache = Path(os.environ.get("HF_HUB_CACHE", Path.home() / ".cache/huggingface/hub"))
        for candidate in (("cuda", "cpu") if mode == "auto" else (mode,)):
            try:
                gpu = candidate == "cuda"
                if gpu and not dlls:
                    candidates = [ROOT / "speech-cuda/nvidia" / part / "bin" for part in ("cublas", "cudnn")]
                    # Also support standard pip-installed nvidia-cublas-cu12 / nvidia-cudnn-cu12 inside site-packages.
                    for base in __import__("sys").path:
                        if not base:
                            continue
                        nv = Path(base) / "nvidia"
                        if nv.is_dir():
                            candidates.extend(nv / part / "bin" for part in ("cublas", "cudnn"))
                    existing = [p for p in candidates if p.is_dir()]
                    if existing:
                        os.environ["PATH"] = os.pathsep.join([str(p) for p in existing] + [os.environ["PATH"]])
                        dlls.extend(os.add_dll_directory(str(p)) for p in existing)
                repo = "mobiuslabsgmbh--faster-whisper-large-v3-turbo" if gpu else "Systran--faster-whisper-small"
                path = next(p for p in (cache / ("models--" + repo) / "snapshots").iterdir()
                            if (p / "model.bin").exists())
                self.model = WhisperModel(str(path), device=candidate, local_files_only=True,
                                          compute_type="int8_float16" if gpu else "int8", cpu_threads=5)
                if self.model.feature_extractor.mel_filters.shape[0] != self.model.model.n_mels:
                    self.model.feature_extractor = FeatureExtractor(feature_size=self.model.model.n_mels)
                self.device = candidate
                self.decode(np.zeros(8000, dtype="float32"), 0)
                break
            except (RuntimeError, StopIteration, OSError, ValueError):
                if not gpu or mode != "auto":
                    raise
                self.model = None

    def decode(self, raw, start, name="Аэрис", partial=False):
        if not len(raw) or float(np.max(np.abs(raw))) < 0.004:
            return "", []
        # Keep custom spelling hints out of short local controls.
        short = not partial and len(raw) < 1.68 * RATE
        lang = self.language if self.language else None
        hint = f"{name}, {self.vocabulary}." if self.vocabulary else f"{name}."
        default_short = f"Стоп. Отбой. Подожди. {name}." if lang == "ru" else f"Stop. Dismiss. Wait. {name}."
        short_prompt = self.short_prompt or default_short
        segments, _ = self.model.transcribe(
            raw, language=lang, beam_size=1, temperature=0, condition_on_previous_text=False,
            without_timestamps=partial or short, word_timestamps=not partial,
            initial_prompt=short_prompt if short else hint,
            hallucination_silence_threshold=None)
        # Short turns use a single untimed text segment for the entire VAD clip.
        # With word alignment the iterator would resume at the last word and
        # transcribe the trailing silence again. Long speech still needs all spans.
        if short:
            segments = islice(segments, 1)
        parts, words = [], []
        for segment in segments:
            if (segment.no_speech_prob > .62 or segment.avg_logprob < -1.0
                    or getattr(segment, "compression_ratio", 0.0) > 2.4):
                continue
            parts.append(segment.text.strip())
            for word in segment.words or ():
                words.append({"text": word.word.strip(), "start": round(start + 1000 * word.start),
                              "end": round(start + 1000 * word.end)})
        return " ".join(parts).strip(), words


class Detector:
    def __init__(self):
        from faster_whisper.vad import get_vad_model
        self.model = get_vad_model().session
        self.reset()

    def reset(self):
        self.h = np.zeros((1, 1, 128), dtype="float32")
        self.c = self.h.copy()
        self.context = np.zeros(64, dtype="float32")

    def speech(self, block):
        data = np.concatenate((self.context, block))[None, :]
        self.context = block[-64:].copy()
        p, self.h, self.c = self.model.run(None, {"input": data, "h": self.h, "c": self.c})
        return float(p.reshape(-1)[0])


def clock():
    return round(time.perf_counter() * 1000)


class CommandRecognizer:
    """CPU CTC model used for the emergency keyword while the full recognizer is busy."""

    def __init__(self, threads=4):
        import sherpa_onnx as sh
        folder = Path(os.environ["LOCALAPPDATA"]) / "AERIS/tools/gigaam-v4"
        model = folder / "model.int8.onnx"
        tokens = folder / "tokens.txt"
        verify(model, "0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462")
        verify(tokens, "c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e")
        self.asr = sh.OfflineRecognizer.from_nemo_ctc(model=str(model), tokens=str(tokens),
                                                     num_threads=threads, feature_dim=64, sample_rate=RATE)

    def decode(self, raw):
        stream = self.asr.create_stream()
        stream.accept_waveform(RATE, raw)
        self.asr.decode_stream(stream)
        return stream.result.text.strip()
