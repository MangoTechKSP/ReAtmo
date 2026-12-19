"""Prepare local-only Earth weather maps with Pillow. Never package these PNGs.

From the project root: python -B build/prepare-earth-clouds.py [--layer low|high]
Add --check to compare existing PNGs against the DDS without writing anything.
These 8K PNGs are optional inspection images. For deployment, run
python -B build/vectorize-earth.py directly on the original 16K DDSs.
Only the .rav files are needed under GameData/ReAtmoLocal/PluginData.
"""

import argparse
import struct
from pathlib import Path

from PIL import Image, ImageChops

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "Resources" / "Earth" / "EVE"
OUTPUT = ROOT / "build" / "local-clouds" / "ReAtmoLocal" / "PluginData"
LAYERS = {
    "low": ("EarthLowClouds", "lowtype2", "lowtypetest", 8192, "EarthWeather.png"),
    "high": ("EarthHighClouds", "highcoverage", "hightype", 8192, "EarthCirrus.png"),
}


def describe(label, hist):
    n = sum(hist)
    avg = sum(value * count for value, count in enumerate(hist)) / n
    quantiles = []
    cumulative = 0
    percentiles = (10, 50, 90, 99)
    for value, count in enumerate(hist):
        cumulative += count
        while len(quantiles) < len(percentiles) and cumulative * 100 >= percentiles[len(quantiles)] * n:
            quantiles.append(value)
    values = [v for v, count in enumerate(hist) if count]
    print(f"  {label} {values[0]}..{values[-1]} mean={avg:.2f} zero={hist[0]/n:.2%} "
          f"p10/50/90/99={quantiles} >=0.5={sum(hist[128:])/n:.2%}")


def source_width(path):
    with path.open("rb") as f:
        header = f.read(128)
    if len(header) != 128 or header[:4] != b"DDS " or header[84:88] != b"DXT5":
        raise ValueError(f"{path}: expected a DXT5 DDS")
    h, w = struct.unpack_from("<II", header, 12)
    if not 8 <= w <= 16384 or w != 2 * h or w & (w - 1):
        raise ValueError(f"{path}: expected a 2:1 power-of-two map up to 16K")
    return w


def read_red(path, w, width):
    # DXT5 stores 16 bytes per 4x4 block. Decode block-aligned stripes of
    # mip 0 only; never allocate a 512 MiB RGBA copy of the 16K source.
    h, factor = w // 2, w // width
    stripe_height = max(128, factor)
    red = Image.new("L", (width, width // 2))
    hist = [0] * 1024
    with path.open("rb") as f:
        f.seek(128)
        for row in range(0, h, stripe_height):
            height = min(stripe_height, h - row)
            data = f.read(w * height)
            if len(data) != w * height:
                raise ValueError(f"{path}: truncated DDS at row {row}")
            stripe = Image.frombytes("RGBA", (w, height), data, "bcn", (3, "DXT5"))
            hist = [a + b for a, b in zip(hist, stripe.histogram())]
            # Linear area average, no gamma, thresholds, or type stretching.
            # Raw DDS upload starts at v=0; PNG's first scanline is at v=1.
            # Keep U unchanged: Earth.cfg handles the -90 degree offset.
            band = stripe.getchannel("R").reduce(factor)
            red.paste(band.transpose(Image.Transpose.FLIP_TOP_BOTTOM),
                      (0, red.height - (row + height) // factor))
    print(f"{path.name} {w}x{h}")
    for i, channel in enumerate("RGBA"):
        describe(channel, hist[i * 256:(i + 1) * 256])
    return red


def verify(path, coverage, types):
    with Image.open(path) as png:
        if png.format != "PNG" or png.mode != "RGB" or png.size != coverage.size:
            raise ValueError(f"{path}: expected RGB PNG {coverage.size}")
        if {"gamma", "srgb", "icc_profile"}.intersection(png.info):
            raise ValueError(f"{path}: unexpected colour metadata")
        for channel, expected in (("R", coverage), ("G", types)):
            if ImageChops.difference(png.getchannel(channel), expected).getbbox():
                raise ValueError(f"{path}: channel {channel} does not match DDS")
        if png.getextrema()[2] != (0, 0):
            raise ValueError(f"{path}: nonzero B channel")


def prepare(layer, check):
    directory, cover_name, type_name, limit, filename = LAYERS[layer]
    paths = [SOURCE / directory / (name + ".dds") for name in (cover_name, type_name)]
    widths = [source_width(path) for path in paths]
    width = min(limit, *widths)
    coverage, types = [read_red(path, w, width) for path, w in zip(paths, widths)]
    target = OUTPUT / filename
    if check:
        verify(target, coverage, types)
    else:
        OUTPUT.mkdir(parents=True, exist_ok=True)
        temp = target.with_suffix(".png.tmp")
        try:
            with Image.merge("RGB", (coverage, types, Image.new("L", coverage.size))) as rgb:
                rgb.save(temp, format="PNG", compress_level=8)
            verify(temp, coverage, types)
            temp.replace(target)
        finally:
            temp.unlink(missing_ok=True)
    print(f"Verified {target.relative_to(ROOT)} {width}x{width // 2} "
          f"{target.stat().st_size / 2**20:.2f} MiB")
    describe("R coverage", coverage.histogram())
    describe("G type", types.histogram())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--layer", choices=LAYERS, help="default: prepare both layers")
    parser.add_argument("--check", action="store_true", help="verify only; do not write")
    args = parser.parse_args()
    for layer in ([args.layer] if args.layer else LAYERS):
        prepare(layer, args.check)
