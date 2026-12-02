"""Génère l'icône de HAICtor (HAICtor.ico multi-tailles) et, en option, un aperçu PNG.

Dessin : carré arrondi violet en dégradé, roue dentée blanche à 8 dents, étoile à 4 branches
découpée au centre de la roue (on y revoit le dégradé du fond). Chaque taille est dessinée
séparément, en suréchantillonnage, avec des proportions adaptées aux petites tailles.

Utilisation (Python 3.11 ou plus, Pillow) :
    python make_icon.py                     -> écrit HAICtor.ico à côté du script
    python make_icon.py --apercu C:\\x.png  -> écrit aussi un aperçu de toutes les tailles
"""

from __future__ import annotations

import argparse
import math
from pathlib import Path

from PIL import Image, ImageDraw

TAILLES = (16, 24, 32, 48, 64, 128, 256)
SURECHANTILLONNAGE = 8

FOND_HAUT = (132, 84, 222)
FOND_BAS = (92, 48, 178)
ROUE = (250, 248, 243, 255)  # blanc cassé
DENTS = 8
R_ETOILE = 0.34  # pointes de l'étoile juste sous le pied des dents


def _proportions(taille: int) -> dict[str, float]:
    """Coin du carré, rayons de tête et de pied des dents, largeur de dent, creux de l'étoile."""
    if taille <= 16:
        return {"coin": 0.20, "r_tete": 0.475, "r_pied": 0.355, "larg_dent": 0.42, "creux": 0.75}
    if taille <= 32:
        return {"coin": 0.21, "r_tete": 0.46, "r_pied": 0.365, "larg_dent": 0.44, "creux": 0.75}
    return {"coin": 0.22, "r_tete": 0.43, "r_pied": 0.355, "larg_dent": 0.44, "creux": 0.62}


def _fond(cote: int, rayon: int) -> Image.Image:
    degrade = Image.new("RGBA", (1, cote))
    for y in range(cote):
        t = y / max(cote - 1, 1)
        couleur = tuple(round(h + (b - h) * t) for h, b in zip(FOND_HAUT, FOND_BAS))
        degrade.putpixel((0, y), (*couleur, 255))
    degrade = degrade.resize((cote, cote))
    masque = Image.new("L", (cote, cote), 0)
    ImageDraw.Draw(masque).rounded_rectangle((0, 0, cote - 1, cote - 1), radius=rayon, fill=255)
    image = Image.new("RGBA", (cote, cote), (0, 0, 0, 0))
    image.paste(degrade, (0, 0), masque)
    return image


def _roue(dessin: ImageDraw.ImageDraw, cote: int, p: dict[str, float]) -> None:
    c = cote / 2
    pas = 2 * math.pi / DENTS
    tete, pied = p["larg_dent"] * 0.80, p["larg_dent"] * 1.20
    points = []
    for i in range(480):
        a = 2 * math.pi * i / 480
        frac = abs(((a + pas / 2) % pas) - pas / 2) / (pas / 2)  # 0 centre de dent, 1 creux
        if frac <= tete:
            r = p["r_tete"]
        elif frac >= pied:
            r = p["r_pied"]
        else:
            r = p["r_tete"] + (p["r_pied"] - p["r_tete"]) * (frac - tete) / (pied - tete)
        a2 = a - math.pi / 2
        points.append((c + r * cote * math.cos(a2), c + r * cote * math.sin(a2)))
    dessin.polygon(points, fill=ROUE)


def _etoile(dessin: ImageDraw.ImageDraw, c: float, rayon: float, creux: float) -> None:
    """Étoile à 4 branches à flancs concaves (superellipse d'exposant < 1)."""
    points = []
    for i in range(720):
        t = 2 * math.pi * i / 720
        ct, st = math.cos(t), math.sin(t)
        points.append((c + rayon * math.copysign(abs(ct) ** (2 / creux), ct),
                       c + rayon * math.copysign(abs(st) ** (2 / creux), st)))
    dessin.polygon(points, fill=255)


def dessiner(taille: int) -> Image.Image:
    cote = taille * SURECHANTILLONNAGE
    p = _proportions(taille)
    fond = _fond(cote, round(p["coin"] * cote))
    image = fond.copy()
    _roue(ImageDraw.Draw(image), cote, p)
    masque = Image.new("L", (cote, cote), 0)
    _etoile(ImageDraw.Draw(masque), cote / 2, R_ETOILE * cote, p["creux"])
    image.paste(fond, (0, 0), masque)
    return image.resize((taille, taille), Image.Resampling.LANCZOS)


def generer_ico(chemin: Path) -> list[Image.Image]:
    images = [dessiner(t) for t in TAILLES]
    plus_grande = images[-1]
    plus_grande.save(chemin, format="ICO", sizes=[(t, t) for t in TAILLES],
                     append_images=images[:-1])
    return images


def generer_apercu(images: list[Image.Image], chemin: Path) -> None:
    """Toutes les tailles côte à côte, sur fond clair puis sur fond sombre."""
    ecart = 16
    largeur = sum(i.width for i in images) + ecart * (len(images) + 1)
    hauteur_bande = max(i.height for i in images) + 2 * ecart
    apercu = Image.new("RGBA", (largeur, 2 * hauteur_bande), (0, 0, 0, 0))
    for bande, fond in enumerate(((243, 243, 243, 255), (32, 32, 32, 255))):
        y0 = bande * hauteur_bande
        ImageDraw.Draw(apercu).rectangle((0, y0, largeur, y0 + hauteur_bande), fill=fond)
        x = ecart
        for img in images:
            apercu.alpha_composite(img, (x, y0 + hauteur_bande - ecart - img.height))
            x += img.width + ecart
    apercu.save(chemin)


def main() -> None:
    analyse = argparse.ArgumentParser(description="Génère l'icône HAICtor.ico")
    analyse.add_argument("--apercu", type=Path, help="chemin d'un aperçu PNG à écrire")
    arguments = analyse.parse_args()
    images = generer_ico(Path(__file__).resolve().with_name("HAICtor.ico"))
    if arguments.apercu:
        generer_apercu(images, arguments.apercu)


if __name__ == "__main__":
    main()
