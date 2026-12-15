"""Gera Assets/Brand/pulsar.ico e o SVG da marca ("estrela de pulso"). Requer Pillow.

Uso: python scripts/make-icon.py
"""
from pathlib import Path

from PIL import Image, ImageDraw

BRAND = Path(__file__).resolve().parent.parent / "src" / "Pulsar.App" / "Assets" / "Brand"

TILE, EDGE = "#171B24", "#3A4254"
GOLD = [(32, 5), (35, 33), (59, 38), (35.5, 43), (32, 58)]
BLUE = [(32, 5), (29, 33), (5, 38), (28.5, 43), (32, 58)]
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def render(size: int) -> Image.Image:
    scale = size * 8 / 64
    image = Image.new("RGBA", (size * 8, size * 8), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle([0, 0, size * 8 - 1, size * 8 - 1], radius=13.5 * scale, fill=TILE,
                           outline=EDGE, width=max(1, round(1.5 * scale)))
    # Nos tamanhos pequenos a estrela ocupa mais do azulejo, para não sumir.
    zoom = 1.12 if size <= 24 else 1.0
    for points, color in ((GOLD, "#F7B22B"), (BLUE, "#3B6FD4")):
        draw.polygon([((32 + (x - 32) * zoom) * scale, (32 + (y - 32) * zoom) * scale) for x, y in points],
                     fill=color)
    return image.resize((size, size), Image.LANCZOS)


def svg() -> str:
    def path(points):
        return "M" + " L".join(f"{x} {y}" for x, y in points) + " Z"

    return (
        '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 64 64">\n'
        f'  <rect x="0.75" y="0.75" width="62.5" height="62.5" rx="13.5" fill="{TILE}" stroke="{EDGE}" stroke-width="1.5"/>\n'
        f'  <path d="{path(GOLD)}" fill="#F7B22B"/>\n'
        f'  <path d="{path(BLUE)}" fill="#3B6FD4"/>\n'
        "</svg>\n"
    )


if __name__ == "__main__":
    images = [render(s) for s in SIZES]
    images[-1].save(BRAND / "pulsar.ico", format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    (BRAND / "pulsar-mark.svg").write_text(svg(), encoding="utf-8")
    print("ok", BRAND / "pulsar.ico")
