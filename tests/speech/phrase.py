"""One short synthetic PCM test phrase, passed in memory to the opt-in WASAPI test."""
import base64
from pathlib import Path
import sys

from scipy.signal import resample_poly

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from stimulus import Synth

voice = Synth().say("Проверка звука.")
pcm = (resample_poly(voice, 2, 3).clip(-1, 1) * 12300).astype("<i2")
print(base64.b64encode(pcm.tobytes()).decode("ascii"))
