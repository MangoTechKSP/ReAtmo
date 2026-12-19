"""Trace the original 16K Earth DDS channels as compressed RAV2 vector paths.

Requires Pillow. Only .rav files are needed in
GameData/ReAtmoLocal/PluginData. Neither the PNGs nor paths are distributable.
"""
import gzip
import struct
import re
import argparse
import runpy
from pathlib import Path
from PIL import Image, ImageFilter

BUILD = Path(__file__).resolve().parent
DDS = runpy.run_path(str(BUILD / "prepare-earth-clouds.py"))


def simplify(path):
    """Preserve the native grid; simplify each path to ~1.4 source pixels."""
    n = len(path)
    path.append(path[0])
    keep = {0, n // 2}
    stack = [(0, n // 2), (n // 2, n)]
    while stack:
        lo, hi = stack.pop()
        x, y = path[lo]
        dx, dy = path[hi][0] - x, path[hi][1] - y
        limit = 1.4 ** 2 * (dx * dx + dy * dy)
        at = None
        for i in range(lo + 1, hi):
            u, v = path[i]
            error = (dx * (v - y) - dy * (u - x)) ** 2
            if error > limit:
                limit, at = error, i
        if at is not None:
            keep.add(at)
            stack.extend(((lo, at), (at, hi)))
    return [path[i] for i in sorted(keep)]


def contours(field, threshold):
    # Trace exact pixel boundaries, with the region on the right. The
    # symmetric difference of successive scanlines gives horizontal edges.
    mask = field.point([int(i >= threshold) for i in range(256)]).tobytes()
    runs = re.compile(b"\x01+")
    edges, extra = {}, {}
    width = field.width
    previous, last = set(), b""
    for y in range(field.height + 1):
        base = y << 14
        row = mask[y * width:(y + 1) * width]
        current = set()
        for run in runs.finditer(row):
            a, b = run.span()
            current.add(a)
            current.add(b)
            edges[base + 16384 + a] = base + a
            start = base + b
            if start in edges:
                extra[start] = start + 16384
            else:
                edges[start] = start + 16384
        ends = sorted(current | previous)
        for i in range(len(ends) - 1):
            a, b = ends[i], ends[i + 1]
            above, below = bool(last and last[a]), bool(row and row[a])
            if above == below:
                continue
            start, end = (base + a, base + b) if below else (base + b, base + a)
            if start in edges:
                extra[start] = end
            else:
                edges[start] = end
        previous, last = current, row
    while edges:
        first, k = edges.popitem()
        path = [(first & 16383, first >> 14)]
        if first in extra:
            edges[first] = extra.pop(first)
        while k != first:
            path.append((k & 16383, k >> 14))
            k = extra.pop(k) if k in extra else edges.pop(k)
        if len(path) >= 12:
            poly = simplify(path)
            if len(poly) >= 3:
                yield poly


def encode(poly):
    # Short displacements dominate. Reserve 0xff for absolute coordinates.
    buf = bytearray(struct.pack("<IHH", len(poly), *poly[0]))
    px, py = poly[0]
    for x, y in poly[1:]:
        dx, dy = x - px, y - py
        if -7 <= dx <= 7 and -7 <= dy <= 7:
            buf.append((dx + 7) * 15 + dy + 7)
        else:
            buf.extend(struct.pack("<BHH", 255, x, y))
        px, py = x, y
    return buf


def vectorize(layer):
    folder, cover, types, _, filename = DDS["LAYERS"][layer]
    sources = [DDS["SOURCE"] / folder / (stem + ".dds") for stem in (cover, types)]
    width = 16384
    if any(DDS["source_width"](p) != width for p in sources):
        raise ValueError("Expected native 16K source maps")
    levels = ([28, 61, 94, 120, 145, 169, 194, 220, 247],
              [16, 36, 57, 83, 117, 163, 218])
    target = (DDS["OUTPUT"] / filename).with_suffix(".rav")
    target.parent.mkdir(parents=True, exist_ok=True)
    vertices = 0
    temp = target.with_suffix(".rav.tmp")
    with gzip.GzipFile(filename=str(temp), mode="wb", compresslevel=6, mtime=0) as out:
        out.write(struct.pack("<4sHB", b"RAV2", width, sum(map(len, levels))))
        for channel, values in enumerate(levels):
            raw = DDS["read_red"](sources[channel], width, width)
            # Blur across the longitude seam, not across opposite poles.
            extended = Image.new("L", (width + 16, raw.height))
            for x in (8 - width, 8, 8 + width):
                extended.paste(raw, (x, 0))
            blurred = extended.filter(ImageFilter.GaussianBlur(1.85 if channel == 0 else 3.6))
            field = blurred.crop((8, 0, width + 8, raw.height))
            del raw, extended, blurred
            previous = 0
            for value in values:
                # Bound memory by tracing one strip at a time. Shared edges
                # cancel under the rasterizer's even/odd fill rule.
                payload = bytearray()
                count = 0
                for x in range(0, width, 4096):
                    strip = field.crop((x, 0, x + 4096, field.height))
                    for poly in contours(strip, (previous + value) // 2):
                        count += 1
                        vertices += len(poly)
                        payload.extend(encode([(u + x, v) for u, v in poly]))
                out.write(struct.pack("<BBI", channel, value, count))
                out.write(payload)
                previous = value
                print(f"{target.name} channel={channel} level={value}: {count} paths, {vertices} vertices so far", flush=True)
            del field
    if vertices > 24_000_000:
        raise ValueError("Exceeded runtime path budget")
    temp.replace(target)
    print(f"{target.name}: {vertices:,} vertices, {target.stat().st_size:,} bytes "
          f"({target.stat().st_size / sum(p.stat().st_size for p in sources):.1%} of DDS)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--layer", choices=("low", "high"))
    layer = parser.parse_args().layer
    for name in ([layer] if layer else ("low", "high")):
        vectorize(name)
