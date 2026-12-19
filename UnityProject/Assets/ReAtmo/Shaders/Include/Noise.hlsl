#ifndef REATMO_NOISE_INCLUDED
#define REATMO_NOISE_INCLUDED

// Procedural 3D noise evaluated directly in the shader (no textures): gradient noise, cellular noise and
// fractal sums of both. Integer hashing keeps the patterns identical on every graphics API.

uint3 Pcg3d(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return v;
}

// Three independent values in [0, 1) for an integer lattice cell.
float3 Hash33(float3 cell)
{
    uint3 h = Pcg3d((uint3)(int3)cell);
    return float3(h) * (1.0 / 4294967296.0);
}

float GradientDot(float3 cell, float3 offset)
{
    return dot(Hash33(cell) * 2.0 - 1.0, offset);
}

// Gradient noise, roughly in [-1, 1].
float Perlin3(float3 x)
{
    float3 c = floor(x);
    float3 f = x - c;
    float3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float n000 = GradientDot(c, f);
    float n100 = GradientDot(c + float3(1.0, 0.0, 0.0), f - float3(1.0, 0.0, 0.0));
    float n010 = GradientDot(c + float3(0.0, 1.0, 0.0), f - float3(0.0, 1.0, 0.0));
    float n110 = GradientDot(c + float3(1.0, 1.0, 0.0), f - float3(1.0, 1.0, 0.0));
    float n001 = GradientDot(c + float3(0.0, 0.0, 1.0), f - float3(0.0, 0.0, 1.0));
    float n101 = GradientDot(c + float3(1.0, 0.0, 1.0), f - float3(1.0, 0.0, 1.0));
    float n011 = GradientDot(c + float3(0.0, 1.0, 1.0), f - float3(0.0, 1.0, 1.0));
    float n111 = GradientDot(c + float3(1.0, 1.0, 1.0), f - float3(1.0, 1.0, 1.0));

    float x00 = lerp(n000, n100, u.x);
    float x10 = lerp(n010, n110, u.x);
    float x01 = lerp(n001, n101, u.x);
    float x11 = lerp(n011, n111, u.x);
    return lerp(lerp(x00, x10, u.y), lerp(x01, x11, u.y), u.z);
}

// Cellular noise: 1 at feature points, falling to 0 one cell away. Gives rounded, billowing shapes.
float Worley3(float3 x)
{
    float3 c = floor(x);
    float3 f = x - c;
    float best = 1.0;
    for (int dz = -1; dz <= 1; dz++)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                float3 g = float3(dx, dy, dz);
                float3 r = g + Hash33(c + g) - f;
                best = min(best, dot(r, r));
            }
        }
    }
    return 1.0 - saturate(sqrt(best));
}

// Fractal sum of gradient noise. "footprint" is the size of one pixel in the units of x; octaves finer
// than the pixel fade out and are then skipped, so the pattern neither shimmers nor costs anything
// when seen from far away.
float PerlinFbm(float3 x, float footprint, int octaves)
{
    float sum = 0.0;
    float amp = 0.5;
    float freq = 1.0;
    UNITY_LOOP for (int o = 0; o < octaves; o++)
    {
        float visible = saturate(1.5 - 2.0 * footprint * freq);
        if (visible <= 0.0) break;
        sum += amp * visible * Perlin3(x * freq + o * 19.7);
        amp *= 0.5;
        freq *= 2.03;
    }
    return sum;
}

// Fractal sum of cellular noise in 0..1, same footprint handling. Octaves that are too fine to see
// contribute their average value, so the overall amount does not change with distance.
float WorleyFbm(float3 x, float footprint, int octaves)
{
    const float mean = 0.45;
    float sum = 0.0;
    float norm = 0.0;
    float amp = 1.0;
    float freq = 1.0;
    UNITY_LOOP for (int o = 0; o < octaves; o++)
    {
        float visible = saturate(1.5 - 3.0 * footprint * freq);
        float w = mean;
        if (visible > 0.0) w = lerp(mean, Worley3(x * freq + o * 7.31), visible);
        sum += amp * w;
        norm += amp;
        amp *= 0.55;
        freq *= 2.63;
    }
    return sum / norm;
}

// ---- Tiling variants, for baking noise into repeating 3D textures. "period" is the number of lattice
// cells after which the pattern repeats; x is in lattice cells.

float3 WrapCell(float3 cell, float period)
{
    return cell - period * floor(cell / period);
}

float PerlinTile(float3 x, float period)
{
    float3 c = floor(x);
    float3 f = x - c;
    float3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float n000 = GradientDot(WrapCell(c, period), f);
    float n100 = GradientDot(WrapCell(c + float3(1.0, 0.0, 0.0), period), f - float3(1.0, 0.0, 0.0));
    float n010 = GradientDot(WrapCell(c + float3(0.0, 1.0, 0.0), period), f - float3(0.0, 1.0, 0.0));
    float n110 = GradientDot(WrapCell(c + float3(1.0, 1.0, 0.0), period), f - float3(1.0, 1.0, 0.0));
    float n001 = GradientDot(WrapCell(c + float3(0.0, 0.0, 1.0), period), f - float3(0.0, 0.0, 1.0));
    float n101 = GradientDot(WrapCell(c + float3(1.0, 0.0, 1.0), period), f - float3(1.0, 0.0, 1.0));
    float n011 = GradientDot(WrapCell(c + float3(0.0, 1.0, 1.0), period), f - float3(0.0, 1.0, 1.0));
    float n111 = GradientDot(WrapCell(c + float3(1.0, 1.0, 1.0), period), f - float3(1.0, 1.0, 1.0));

    float x00 = lerp(n000, n100, u.x);
    float x10 = lerp(n010, n110, u.x);
    float x01 = lerp(n001, n101, u.x);
    float x11 = lerp(n011, n111, u.x);
    return lerp(lerp(x00, x10, u.y), lerp(x01, x11, u.y), u.z);
}

float WorleyTile(float3 x, float period)
{
    float3 c = floor(x);
    float3 f = x - c;
    float best = 1.0;
    for (int dz = -1; dz <= 1; dz++)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                float3 g = float3(dx, dy, dz);
                float3 r = g + Hash33(WrapCell(c + g, period) + 101.0) - f;
                best = min(best, dot(r, r));
            }
        }
    }
    return 1.0 - saturate(sqrt(best));
}

// uvw in 0..1 across one repeat of the texture; "cells" lattice cells per repeat for the first octave.
float PerlinFbmTile(float3 uvw, float cells, int octaves)
{
    float sum = 0.0;
    float amp = 0.5;
    for (int o = 0; o < octaves; o++)
    {
        sum += amp * PerlinTile(uvw * cells + o * 3.7, cells);
        amp *= 0.5;
        cells *= 2.0;
    }
    return sum;
}

// Three octaves of cellular noise, 0..1.
float WorleyFbmTile(float3 uvw, float cells)
{
    return WorleyTile(uvw * cells, cells) * 0.625
        + WorleyTile(uvw * cells * 2.0, cells * 2.0) * 0.25
        + WorleyTile(uvw * cells * 4.0, cells * 4.0) * 0.125;
}

float Remap(float x, float a, float b, float c, float d)
{
    return c + (x - a) / (b - a) * (d - c);
}
#endif
