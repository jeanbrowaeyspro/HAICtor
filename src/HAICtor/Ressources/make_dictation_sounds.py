"""Génère les sons de la dictée : dictation-start.wav (parler), dictation-stop.wav (écoute finie, plus aigu) et
dictation-fail.wav (dictée non démarrée, plus grave). Sons nets et bien audibles, à pleine amplitude (le volume est
réglé par HAICtor), distincts de la notification Windows.

Bibliothèque standard seule. Lancer depuis n'importe quel dossier : python make_dictation_sounds.py
"""

import math
import struct
import wave
from pathlib import Path

RATE = 22050
VOLUME = 0.95

# Notes de chaque son : (début en secondes, fréquence en Hz, durée en secondes).
SOUNDS = {
    "dictation-start": ((0.0, 659.3, 0.18), (0.16, 880.0, 0.30)),  # mi 5 puis la 5, montant : à vous
    "dictation-stop": ((0.0, 1318.5, 0.16), (0.14, 1046.5, 0.26)),  # mi 6 puis do 6, descendant : fini
    "dictation-fail": ((0.0, 311.1, 0.22), (0.22, 233.1, 0.40)),  # mi bémol 4 puis si bémol 3 : échec
}


def note(t: float, frequency: float, duration: float) -> float:
    """Une note timbrée (sinus, octave et quinte), attaque franche et extinction lente, t secondes après son début."""
    if t < 0 or t > duration:
        return 0.0
    envelope = min(1.0, t / 0.005) * math.exp(-1.2 * t / duration) * min(1.0, (duration - t) / 0.03)
    wave_ = (math.sin(2 * math.pi * frequency * t) + 0.45 * math.sin(4 * math.pi * frequency * t)
             + 0.25 * math.sin(6 * math.pi * frequency * t))
    return envelope * wave_


def write(name: str, notes: tuple) -> None:
    length = max(start + duration for start, _, duration in notes) + 0.02
    samples = [sum(note(i / RATE - start, f, d) for start, f, d in notes) for i in range(int(RATE * length))]
    peak = max(abs(s) for s in samples)
    frames = b"".join(struct.pack("<h", int(s / peak * VOLUME * 32767)) for s in samples)
    target = Path(__file__).with_name(name + ".wav")
    with wave.open(str(target), "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes(frames)
    print(f"{target} : {len(frames)} octets")


def main() -> None:
    for name, notes in SOUNDS.items():
        write(name, notes)


if __name__ == "__main__":
    main()
