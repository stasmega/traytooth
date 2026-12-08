"""Generates the monochrome tray icons (Bluetooth rune) into src/Traytooth/Assets."""
import os
import sys
from PIL import Image, ImageDraw

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "Traytooth", "Assets")
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]

# Bluetooth rune on a 24x24 grid.
RUNE = [(6.5, 7.5), (17, 16.5), (12, 21.5), (12, 2.5), (17, 7.5), (6.5, 16.5)]


def render(size, color, alpha=255, slash=False, bg=None):
    ss = 8
    big = size * ss
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if bg is not None:
        d.rounded_rectangle([0, 0, big - 1, big - 1], radius=big * 0.22, fill=bg)
    k = big / 24.0
    w = max(1, round(2.0 * k * (1.15 if size <= 20 else 1.0)))
    pts = [(x * k, y * k) for x, y in RUNE]
    d.line(pts, fill=color + (alpha,), width=w, joint="curve")
    for p in pts:
        r = w / 2
        d.ellipse([p[0] - r, p[1] - r, p[0] + r, p[1] + r], fill=color + (alpha,))
    if slash:
        d.line([(3 * k, 3 * k), (21 * k, 21 * k)], fill=color + (255,), width=w)
    return img.resize((size, size), Image.LANCZOS)


def save_ico(name, **kw):
    imgs = [render(s, **kw) for s in SIZES]
    path = os.path.join(OUT, name)
    imgs[-1].save(path, format="ICO", sizes=[(s, s) for s in SIZES], append_images=imgs[:-1])
    print(path)


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    save_ico("tray-dark.ico", color=(255, 255, 255))              # for dark taskbar
    save_ico("tray-light.ico", color=(0, 0, 0))                   # for light taskbar
    save_ico("tray-dark-off.ico", color=(255, 255, 255), alpha=110, slash=True)
    save_ico("tray-light-off.ico", color=(0, 0, 0), alpha=110, slash=True)
    save_ico("app.ico", color=(255, 255, 255), bg=(32, 32, 36, 255))
    sys.exit(0)
