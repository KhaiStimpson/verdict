"""Builds the Verdict app icon and MSIX images from the Sagaro brand PNGs.

    python tools/brand/build-icons.py

Sources are in tools/brand/source/, copied unmodified from sagaro-site/brand/icons/ (the art is
never redrawn here; refresh them from there). Needs Pillow. Writes:

    src/DumpDebugger.Host/Assets/AppIcon.ico      16, 32, 48 and 256 px frames
    src/DumpDebugger.Host/Assets/*.png            the MSIX logos, tile and splash images
    web/public/brand/                             the title bar and About icons
"""
import shutil
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "tools" / "brand" / "source"
ASSETS = ROOT / "src" / "DumpDebugger.Host" / "Assets"
PUBLIC = ROOT / "web" / "public" / "brand"


def load(name: str) -> Image.Image:
    return Image.open(SRC / name).convert("RGBA")


def scaled(name: str, size: int) -> Image.Image:
    image = load(name)
    return image if image.size == (size, size) else image.resize((size, size), Image.LANCZOS)


def centred(name: str, width: int, height: int, icon: int) -> Image.Image:
    canvas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    canvas.alpha_composite(scaled(name, icon), ((width - icon) // 2, (height - icon) // 2))
    return canvas


def main() -> None:
    # The .ico: the 16 and 32 px frames are the simplified "small" art.
    frames = [load("verdict-small-16.png"), load("verdict-small-32.png"), load("verdict-48.png"), load("verdict-256.png")]
    frames[-1].save(ASSETS / "AppIcon.ico", format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])

    msix = {
        "Square150x150Logo.scale-200.png": scaled("verdict-1024.png", 300),
        "Square44x44Logo.scale-200.png": scaled("verdict-1024.png", 88),
        "Square44x44Logo.targetsize-24_altform-unplated.png": scaled("verdict-small-32.png", 24),
        "Square44x44Logo.targetsize-48_altform-lightunplated.png": scaled("verdict-48.png", 48),
        "LockScreenLogo.scale-200.png": scaled("verdict-48.png", 48),
        "StoreLogo.png": scaled("verdict-1024.png", 50),
        "Wide310x150Logo.scale-200.png": centred("verdict-1024.png", 620, 300, 300),
        "SplashScreen.scale-200.png": centred("verdict-1024.png", 1240, 600, 300),
    }
    for name, image in msix.items():
        image.save(ASSETS / name)

    PUBLIC.mkdir(parents=True, exist_ok=True)
    for name in ["verdict-small-16.png", "verdict-small-32.png", "verdict-64.png", "verdict-128.png"]:
        shutil.copyfile(SRC / name, PUBLIC / name)

    print(f"Wrote AppIcon.ico, {len(msix)} MSIX images and the web brand icons.")


if __name__ == "__main__":
    main()
