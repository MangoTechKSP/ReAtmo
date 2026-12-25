"""Build the redistributable RAV2 atlases. Requires numpy, opencv-python-headless.
Pass the original NASA Cloudy Earth GeoTIFF (see README). No local DDS input.
"""
import argparse
import gzip
import hashlib
from pathlib import Path
import struct

import cv2
import numpy as np

W, H = 16384, 8192
SOURCE_HASH = "d2ff622c4e3b6226e7531f9fe655c1700ed3d8a23d027025d46dbe4182242c81"
OUT = Path(__file__).resolve().parents[1] / "build/local-clouds/atlas"


def climate(path):
    if hashlib.sha256(path.read_bytes()).hexdigest() != SOURCE_HASH:
        raise ValueError("Expected the NASA July 2002 to April 2015 Mollweide GeoTIFF")
    # Red brightness in the published blue-to-white palette is a *relative*
    # cloudiness prior. Do not interpret the colour key as a daily measurement.
    red = cv2.imread(str(path))[:, :, 2].astype(np.float32)
    lat = np.pi * (0.5 - (np.arange(1800) + 0.5) / 1800)
    theta = lat.copy()
    for _ in range(12):
        theta -= (2*theta + np.sin(2*theta) - np.pi*np.sin(lat)) / (2+2*np.cos(2*theta))
    x = 1799.5 + np.cos(theta[:, None]) * (np.arange(3600) - 1799.5)
    y = np.broadcast_to(899.5 - 900*np.sin(theta[:, None]), x.shape)
    data = cv2.remap(red, x.astype('f'), y.astype('f'), cv2.INTER_LINEAR)
    # Ignore the antialiased edge of the projection near the poles/dateline.
    for row in (data[:24], data[-24:][::-1]):
        edge = row[-1].copy()
        row[:] = edge.mean() + (edge-edge.mean())*np.linspace(0,1,24)[:,None]
    cross = np.linspace(data[:,-13], data[:,12], 26)
    data[:,-12:] = cross[1:13].T
    data[:,:12] = cross[13:25].T
    return np.clip((data - 169) / 245, -0.46, 0.28)


def fields(prior):
    def noise_bank(seed, scales):
        rng = np.random.default_rng(seed)
        return {s: rng.standard_normal((H//s, W//s), dtype='f') for s in scales}

    lower = noise_bank(142 if prior is not None else 601, (512, 256, 128, 64, 32, 16, 8, 4))
    upper = noise_bank(1171 if prior is not None else 3131, (256, 128, 32, 16, 8))
    low = np.empty((H, W), 'uint8')
    ice = np.empty_like(low)
    for start in range(0, H, 256):
        y, x = np.mgrid[start:start+256, :W].astype('f')
        lat = (0.5 - (y+0.5)/H) * np.pi

        def sample(grid, u, v):
            return cv2.remap(grid, u, v, cv2.INTER_CUBIC, borderMode=cv2.BORDER_WRAP)

        def noise(scale, u, v):
            return sample(grids[scale], u/scale, v/scale)

        # Cartesian coordinates in equatorial atlas pixels. At either pole
        # only the XZ plane contributes, with no longitude-dependent stretch.
        lon = ((x+0.5)/W - 0.5) * (2*np.pi)
        radius = W/(2*np.pi)
        a, b, c = np.cos(lat)*np.cos(lon), np.sin(lat), np.cos(lat)*np.sin(lon)
        u, v, t = radius*a, radius*b, radius*c
        wa, wb, wc = a*a, b*b, c*c
        norm = 1 / np.sqrt(wa*wa+wb*wb+wc*wc)
        # The two polar projections otherwise share the same XZ addresses
        # and produce mirror twins. Blend the offset across the equator
        # where the polar weight already vanishes.
        polar_offset = 721 + 673*np.tanh(4*b)
        side_offset = 521*np.tanh(4*a)
        front_offset = 937 + 817*np.tanh(4*c)

        def globe(scale, px, py, pz):
            return norm * (wa*noise(scale, pz+side_offset, py) + wb*noise(scale, px+polar_offset, pz)
                           + wc*noise(scale, px, py-front_offset))

        grids = lower
        bend = globe(512, u, v, t)
        pu = u + 76*bend
        pv = v + 48*globe(256, u, v, t)
        pt = t + 40*globe(128, u, v, t)
        marine = 0.095*np.cos(lat * 7)
        if prior is not None:
            marine = sample(prior, (x+0.5)*(3600/W)-0.5, (y+0.5)*(1800/H)-0.5)
        # Generate weather down to four atlas samples before tracing paths.
        cloud = (0.54 + marine + 0.19*globe(512, pu+3000, pv*1.6, pt)
                 + 0.13*globe(128, pu, pv, pt) + 0.092*globe(32, pu, pv, pt)
                 + 0.055*globe(16, pu, pv, pt) + 0.036*globe(8, u, v, t)
                 + 0.024*globe(4, u, v, t))
        # Store ice coverage only. Wave structure is evaluated in flight.
        # Broad zonal shear in the subtropical and polar jet belts.
        # Rotate about the spin axis so no longitude seam enters the flow.
        jet = (np.exp(-((abs(lat)-0.52)/0.20)**2)
               + 1.3*np.exp(-((abs(lat)-0.84)/0.23)**2))
        shear = 0.105*jet + 0.045*np.sin(0.002*u+0.001*t)
        east = u*np.cos(shear) - t*np.sin(shear)
        north = t*np.cos(shear) + u*np.sin(shear)
        # Ice has its own random field and no low-cloud or land bias. Broad
        # patches feed the wave mask. Isolated tufts are only 8-32 texels.
        grids = upper
        lift = 0.095*globe(256, east, v, north) + 0.125*globe(128, east, v, north)
        tuft = (globe(32, east, v*1.4, north) + 0.68*globe(16, east, v, north)
                + 0.36*globe(8, u, v, t))
        sheets = 0.34 + lift + 0.26*np.clip(tuft-0.42,0,1.5) + 0.036*tuft
        polar = np.clip(np.cos(lat)*450, 0, 1)
        for dst, field in ((low, cloud), (ice, sheets)):
            field = 0.48 + polar*(field-0.48)
            dst[start:start+256] = np.clip(field*255, 0, 255).astype('uint8')
    # Balance regional means without stamping tile boundaries into the field.
    # Average on an equal-area sin(latitude) grid. A smooth correction keeps
    # the small patches and coherent decks within each region intact.
    latitude = np.pi*(0.5-(np.arange(H)+0.5)/H)
    bands = (1-np.sin(latitude))*4
    def means():
        rows = ice.reshape(H,16,W//16).mean(axis=2)
        return np.array([np.average(rows[bands.astype(int)==i], axis=0,
                         weights=np.cos(latitude[bands.astype(int)==i])) for i in range(8)])
    for _ in range(2):
        delta = np.pad((98-means()).astype('f'), ((1,1),(0,0)), mode="edge")
        for y in range(0,H,256):
            xmap = np.broadcast_to(((np.arange(W)+0.5)/1024-0.5).astype('f'), (256,W))
            ymap = np.broadcast_to((bands[y:y+256,None]+0.5).astype('f'), (256,W))
            correction = cv2.remap(delta,xmap,ymap,cv2.INTER_CUBIC,borderMode=cv2.BORDER_WRAP)
            ice[y:y+256] = np.clip(ice[y:y+256] + correction + 0.5, 0, 255)
    regions = means()/255
    print("128 ice region means", regions.min(), regions.max(), flush=True)
    return low, ice


def paths(field, threshold):
    mask = cv2.compare(field, threshold, cv2.CMP_GE)
    contours, _ = cv2.findContours(mask, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
    for c in contours:
        if len(c) < 4 or cv2.contourArea(c) < 10:
            continue
        poly = cv2.approxPolyDP(c, 1.12, True).reshape(-1, 2).tolist()
        if len(poly) >= 3:
            yield [(x + (x == W-1), y + (y == H-1)) for x, y in poly]


def write(name, fields):
    levels = ((38, 73, 105, 135, 161, 189, 218, 246), (65, 109, 147, 177, 208, 242))
    vertices = crossings = 0
    OUT.mkdir(parents=True, exist_ok=True)
    with gzip.GzipFile(str(OUT / (name+".rav")), "wb", compresslevel=6, mtime=0) as out:
        out.write(struct.pack("<4sHB", b"RAV2", W, sum(map(len, levels))))
        for channel, values in enumerate(levels):
            previous = 0
            for value in values:
                payload = bytearray()
                count = 0
                for poly in paths(fields[channel], (value+previous)//2):
                    px, py = poly[0]
                    payload.extend(struct.pack("<IHH", len(poly), px, py))
                    crossings += abs(py - poly[-1][1])
                    for x, y in poly[1:]:
                        dx, dy = x-px, y-py
                        crossings += abs(dy)
                        if -7 <= dx <= 7 and -7 <= dy <= 7:
                            payload.append((dx+7)*15+dy+7)
                        else:
                            payload.extend(struct.pack("<BHH", 255, x, y))
                        px, py = x, y
                    vertices += len(poly)
                    count += 1
                if vertices > 24000000 or crossings > 46000000 or count > 500000:
                    raise ValueError("Runtime vector budget exceeded")
                out.write(struct.pack("<BBI", channel, value, count))
                out.write(payload)
                previous = value
                print(name, channel, value, count, vertices, crossings, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("modis", type=Path)
    args = parser.parse_args()
    write("Earth", fields(climate(args.modis)))
    write("Stock", fields(None))
