"""Digital overlap with an exact delayed reference. Neither endpoint opens a physical device."""
from dialogue import Cable, CHUNK, waveform
from stimulus import Playback


class Probe(Cable):
    def state(self, event, pause=None):
        self.pause = pause


def check():
    player = Playback()
    onsets = []
    cuts = []
    def submit(audio, stamp, final, overlap):
        if final:
            cuts.append(overlap)
    def publish(event, **details):
        if event == "onset":
            onsets.append(details["paused"])

    driver = Probe(player, publish, submit)
    far = waveform(driver.source.say(
        "В первой строке указаны дата и номер документа, во второй строке указана сумма к оплате.", "eugene"), 24000)
    for gain in (.045, .35):
        delays = []
        for example in ("", "Угу.", "Ага.", "Который час?", "Стоп.", "Не слушай.", "Открой отчёт.",
                        "Замолчи.", "Подожди.", "Не объясняй, просто делай."):
            driver.listen(False)
            player.replace()
            driver.advance(dict(blocks=30))
            player.append(player.generation, far)
            driver.listen(True)
            onsets.clear()
            cuts.clear()
            driver.advance(dict(blocks=8, echo=gain))
            if not example:
                driver.advance(dict(blocks=len(far) // CHUNK + 25, echo=gain))
                assert not onsets and not cuts and player.finished.is_set(), "self-trigger"
                continue
            driver.advance(dict(text=example, voice="aidar", echo=gain))
            print("Overlap", gain, example, driver.pause, onsets, cuts)
            assert onsets == cuts == [True] and 0 < driver.pause < 450
            delays.append(driver.pause)
        print("Overlap PASS", gain, "median", sorted(delays)[4], "max", max(delays))


if __name__ == "__main__":
    check()
