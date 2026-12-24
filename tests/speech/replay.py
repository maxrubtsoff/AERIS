"""Playback offset, new answers, and echo isolation in memory. Opens no devices."""
from pathlib import Path
import sys
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/Aeris/Speech"))
from duplex import CHUNK
from stimulus import Playback, Echo


def run():
    sound = Playback()
    values = np.linspace(-1, 1, CHUNK * 5, dtype="float32")
    generation = sound.replace()
    sound.append(generation, values)
    np.testing.assert_equal(sound.read(), values[:CHUNK])
    pos = sound.pause()
    assert not sound.read().any()
    assert not sound.read().any()
    assert sound.position == pos
    sound.resume()
    np.testing.assert_equal(sound.read(), values[CHUNK:2 * CHUNK])
    sound.pause(hold=True)
    sound.pause()
    sound.resume()
    assert not sound.read().any()
    sound.resume(explicit=True)
    np.testing.assert_equal(sound.read(), values[CHUNK * 2:3 * CHUNK])
    sound.replace()
    sound.append(generation, values)
    assert not sound.read().any()
    rng = np.random.default_rng(42)
    echo = Echo()
    for _ in range(24):
        pcm = rng.normal(0, .12, CHUNK).astype("float32")
        sound.append(sound.generation, pcm)
        sound.read()
        if len(sound.reference) >= 12:
            far = sound.reference[-7] * .3
            assert not echo.filter(far, sound.history()).any()
    for _ in range(6):
        sound.read()
        other = rng.normal(0, .09, 512).astype("float32")
        result = echo.filter(other, sound.history())
    np.testing.assert_equal(result, other)
    print("Playback, pause position, stale generation and synthetic echo PASS")


if __name__ == "__main__":
    run()
