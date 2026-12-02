"""Génère bell.wav, le son de cloche des rappels : deux coups de clochette synthétisés.

Bibliothèque standard seule. Lancer depuis n'importe quel dossier : python make_bell.py
"""

import math
import struct
import wave
from pathlib import Path

RATE = 22050
DURATION = 1.8
STRIKES = (0.0, 0.32)
FUNDAMENTAL = 1046.5  # do 6

# Partiels d'une cloche (rapport à la fondamentale, amplitude, durée d'extinction en secondes).
PARTIALS = (
    (0.5, 0.35, 1.2),
    (1.0, 1.0, 0.9),
    (1.183, 0.45, 0.6),
    (1.506, 0.35, 0.45),
    (2.0, 0.3, 0.35),
    (2.514, 0.18, 0.25),
    (2.662, 0.12, 0.2),
)


def strike(t: float) -> float:
    """Un coup de cloche, t secondes après la frappe."""
    if t < 0:
        return 0.0
    attack = min(1.0, t / 0.004)
    return attack * sum(
        amplitude * math.exp(-t / decay) * math.sin(2 * math.pi * FUNDAMENTAL * ratio * t)
        for ratio, amplitude, decay in PARTIALS
    )


def main() -> None:
    samples = [sum(strike(i / RATE - start) for start in STRIKES) for i in range(int(RATE * DURATION))]
    peak = max(abs(s) for s in samples)
    fade = int(RATE * 0.05)
    frames = bytearray()
    for i, sample in enumerate(samples):
        gain = min(1.0, (len(samples) - i) / fade)
        frames += struct.pack("<h", int(sample / peak * 0.6 * gain * 32767))
    target = Path(__file__).with_name("bell.wav")
    with wave.open(str(target), "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes(bytes(frames))
    print(f"{target} : {len(frames)} octets")


if __name__ == "__main__":
    main()
