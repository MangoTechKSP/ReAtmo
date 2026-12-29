"""Build compact coastline crossings for the synthetic calendar.

Usage: python build/storm-coasts.py ne_50m_land.geojson
Requires numpy and shapely 2. Natural Earth 1:50m land is public domain.
https://www.naturalearthdata.com/downloads/50m-physical-vectors/50m-land/
"""
import json
import re
import sys
from pathlib import Path

import numpy as np
import shapely as sh
from shapely.geometry import shape

root = Path(__file__).resolve().parents[1]
source = root / 'Source/ReAtmo/RenderCore/EarthWeather.cs'
editor = root / 'UnityProject/Assets/ReAtmo/Editor/RenderCore/EarthWeather.cs'
assert source.read_bytes() == editor.read_bytes()
text = source.read_text(encoding='utf8')
basins = [list(map(int, re.findall('-?[0-9]+', m))) for m in re.findall(r'new Basin\(([^)]+)\)', text)]
land = sh.union_all([shape(f['geometry']) for f in json.loads(Path(sys.argv[1]).read_text())['features']])
sh.prepare(land)
ages = np.linspace(0, 1, 1001)
lines = []
count = 0
for b, values in enumerate(basins):
    lon, spread, lat, west, pole, turn, *peaks = values
    for peak in peaks:
        state = 7919 * (b + 1) + 137 * peak
        draws = []
        for _ in range(10):
            state = (state * 1664525 + 1013904223) & 0xffffffff
            draws.append((state >> 8) / 16777216)
        duration, seed, drift, curve, latitude, travel, speed, radius, size, steering = draws
        # Match Storm.Track. Keep the centre over water through the peak.
        bend = (np.maximum(ages - .4, 0) / .6) ** 2
        wave = np.sin(np.pi * ages)
        phase = 2 * np.pi * (ages + steering)
        x = lon + spread * (2 * seed - 1) - west * ages * (.8 + .4 * drift)
        x += turn * bend * (.25 + curve) + 1.65 * wave * np.sin(phase)
        if b == 7:
            x += 33 * ages * max(0, (curve - .5) * 2)
        y = lat + np.sign(lat) * (5 * latitude - 2 + pole * ages * (.45 + ages * .55) *
                                  (.7 + .6 * travel) + .85 * wave * np.cos(phase))
        for shift in [0] + [sign * n for n in range(1, 41) for sign in (1, -1)]:
            mask = sh.contains_xy(land, (x + shift * .25 + 180) % 360 - 180, y)
            if not mask[:501].any():
                break
        else:
            raise ValueError(f'No ocean corridor for {b}/{peak}')
        assert min(abs(y)) >= 5
        assert max(abs(np.diff(x))) < .2
        crossings = np.flatnonzero(np.diff(mask)) + 1
        if mask[-1]:
            crossings = np.append(crossings, 1000)
        # Ignore sub-hour island grazes.
        edges = [i for a, z in zip(crossings[::2], crossings[1::2]) if z-a >= 5 for i in (a, z)]
        if shift or edges:
            args = ', '.join(str(i) for i in [shift] + edges)
            lines.append(f'                case {1000*b+peak}: return new Coast({args});')
        count += 1
print(f'{count} tracks checked, {len(lines)} coastal adjustments')
start = '                // Begin generated coastlines'
end = '                // End generated coastlines'
if start in text:
    for file in (source, editor):
        original = file.read_bytes()
        eol = b'\r\n' if b'\r\n' in original else b'\n'
        data = original[:original.index(start.encode())] + (start + '\n' + '\n'.join(lines) + '\n').encode().replace(b'\n', eol)
        file.write_bytes(data + original[original.index(end.encode()):])
else:
    print('\n'.join(lines))
