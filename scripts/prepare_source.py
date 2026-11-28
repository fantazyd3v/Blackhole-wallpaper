"""Prepare blackhole source image for ASCII point sampling, keeping deep blacks and pinpoint stars."""

from pathlib import Path
from PIL import Image, ImageChops, ImageFilter, ImageOps

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "source" / "blackhole.jpg"
OUT = ROOT / "source" / "blackhole_prepared.png"


def main():
    with Image.open(SRC) as opened:
        img = ImageOps.exif_transpose(opened).convert("L")

    # Dilate only sharp pinpoint stars (3x3) so single stars survive box-reduce sampling
    blurred = img.filter(ImageFilter.GaussianBlur(radius=5))
    peak_diff = ImageChops.subtract(img, blurred)
    star_peaks = peak_diff.point(lambda v: 255 if v > 36 else 0)
    dilated_stars = img.filter(ImageFilter.MaxFilter(3))
    star_layer = ImageChops.multiply(dilated_stars, star_peaks.filter(ImageFilter.MaxFilter(3)))

    combined = ImageChops.lighter(img, star_layer)
    combined.save(OUT)
    print(f"Prepared source saved to {OUT} ({combined.size})")


if __name__ == "__main__":
    main()
