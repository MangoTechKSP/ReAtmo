using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    /// <summary>Earth's repeating synthetic weather year. Time is UT in seconds;
    /// directions and velocities are in the rotating body frame. Main thread only.</summary>
    public static class EarthWeather
    {
        const double Days = 365.2422;
        public const double Year = Days * 86400.0;
        const int Width = 128, Height = 64, Intervals = 1460;
        public const int MaxCyclones = 6;

        // One bilinear lookup gives two successive ~6 h forecasts. Keep the same
        // texels on CPU for flight physics; no readback or GPU needed to sample.
        static Vector4[] wind;
        static readonly Vector4[] waves = new Vector4[Width];
        static Texture2D map;
        static int interval = -1, uploaded = -1;
        static readonly Vector4[] centers = new Vector4[MaxCyclones];
        static readonly Vector4[] details = new Vector4[MaxCyclones];
        static double stormTime = double.NaN;
        static int count;

        static double Phase(double time)
        {
            double phase = time % Year / Year;
            return phase < 0 ? phase + 1 : phase;
        }

        // Day zero is Jan 1. Positive at northern summer solstice.
        static float Summer(double phase)
        {
            return (float)Math.Cos(2 * Math.PI * (phase - 172.0 / Days));
        }

        static float Belt(float x) { return Mathf.Exp(-x * x); }

        static void Forecast(int index, bool next)
        {
            double phase = (double)index / Intervals;
            float summer = Summer(phase);
            double turn = 2 * Math.PI * phase;
            // Integer annual harmonics keep both travelling waves and the
            // seasonal circulation continuous across midnight on Dec 31.
            for (int x = 0; x < Width; x++)
            {
                double lon = ((x + 0.5) / Width - 0.5) * (2 * Math.PI);
                float asia = Mathf.Max(0, (float)Math.Cos(lon - 1.48));
                waves[x] = new Vector4((float)Math.Sin(5 * lon - 37 * turn),
                    (float)Math.Cos(8 * lon - 73 * turn), (float)Math.Sin(4 * lon + 24 * turn),
                    asia * asia * asia * summer);
            }
            for (int y = 0; y < Height; y++)
            {
                float lat = (y + 0.5f) * (180f / Height) - 90;
                float relative = lat - 3 - 7 * summer;
                float jet = Belt((Mathf.Abs(lat - 4 * summer) - 47) / 15);
                float trade = Belt((Mathf.Abs(relative) - 15) / 13);
                float monsoon = Belt((lat - 12) / 15);
                float east = (11 - 2 * Mathf.Sign(lat) * summer) * jet - 7.5f * trade
                           - 5 * Belt((Mathf.Abs(lat) - 73) / 11);
                float north = -0.26f * relative * Belt(relative / 21);
                float polar = Mathf.Clamp01((88 - Mathf.Abs(lat)) / 15);
                for (int x = 0; x < Width; x++)
                {
                    Vector4 w = waves[x];
                    float u = polar * (east + jet * (3 * w.x + 2 * w.y)
                              + 1.7f * trade * w.z + 10 * monsoon * w.w);
                    float v = polar * (north + jet * (4 * w.y - 2 * w.x)
                              + 1.4f * trade * w.z + 4 * monsoon * w.w);
                    int i = y * Width + x;
                    if (next) { wind[i].z = u; wind[i].w = v; }
                    else { wind[i].x = u; wind[i].y = v; }
                }
            }
        }

        static float PrepareWind(double phase)
        {
            double position = phase * Intervals;
            int index = Math.Min((int)position, Intervals - 1);
            if (index != interval)
            {
                if (wind == null) wind = new Vector4[Width * Height];
                Forecast(index, false);
                Forecast((index + 1) % Intervals, true);
                interval = index;
            }
            return (float)(position - index);
        }

        // Genesis longitude +/- spread, signed latitude, westward travel,
        // poleward travel and late recurvature (degrees), then peak days.
        // Explicit seasonal windows also bound the simultaneous shader slots.
        sealed class Basin
        {
            public readonly float Lon, Spread, Lat, West, Pole, Turn;
            public readonly int[] Peaks;

            public Basin(float lon, float spread, float lat, float west, float pole, float turn, params int[] peaks)
            {
                Lon = lon; Spread = spread; Lat = lat; West = west; Pole = pole; Turn = turn;
                Peaks = peaks;
            }
        }

        static readonly Basin[] basins =
        {
            // Northwest Pacific, eastern Pacific, Atlantic.
            new Basin(148, 13, 10, 38, 22, 26, 22, 63, 101, 129, 148, 161, 176, 184, 195,
                202, 212, 219, 225, 234, 242, 249, 255, 263, 270, 278, 287, 298, 311, 325, 346),
            new Basin(-107, 9, 11, 31, 12, 10, 144, 162, 173, 191, 201, 210, 221, 230, 244,
                253, 266, 281, 295, 309),
            new Basin(-44, 19, 11, 48, 21, 29, 166, 193, 215, 229, 238, 246, 252, 259,
                266, 274, 284, 299, 312),
            // North Indian Ocean: pre- and post-monsoon seasons.
            new Basin(91, 3, 8, 10, 15, 8, 112, 139, 291, 310, 334),
            new Basin(69, 3, 10, 14, 13, 5, 152, 301),
            // Southwest Indian, Australian, South Pacific (crosses the dateline).
            new Basin(79, 14, -10, 34, 18, 16, 0, 13, 29, 42, 56, 67, 82, 102, 327, 348),
            new Basin(124, 9, -11, 23, 13, 9, 8, 19, 34, 49, 63, 77, 96, 320, 340, 357),
            new Basin(177, 13, -12, 16, 17, 32, 4, 24, 39, 54, 72, 89, 317, 344, 359)
        };

        static float Random01(ref uint state)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return (state >> 8) * (1f / 16777216f);
        }

        static void PrepareCyclones(double phase)
        {
            if (stormTime == phase) return;
            stormTime = phase;
            count = 0;
            for (int b = 0; b < basins.Length; b++)
            {
                Basin basin = basins[b];
                foreach (int peak in basin.Peaks)
                {
                    double delta = phase * Days - peak;
                    if (delta < -Days * 0.5) delta += Days;
                    if (delta > Days * 0.5) delta -= Days;
                    if (Math.Abs(delta) >= 5.5) continue;
                    uint state = (uint)(7919 * (b + 1) + 137 * peak);
                    float age = 0.5f + (float)delta / (7 + 4 * Random01(ref state));
                    if (age <= 0 || age >= 1) continue;

                    float sign = Mathf.Sign(basin.Lat);
                    float seed = Random01(ref state);
                    float bend = Mathf.Max(0, (age - 0.4f) / 0.6f);
                    float lon = basin.Lon + basin.Spread * (2 * seed - 1)
                              - basin.West * age * (0.8f + 0.4f * Random01(ref state))
                              + basin.Turn * bend * bend * (0.25f + Random01(ref state));
                    float lat = basin.Lat + sign * (5 * Random01(ref state) - 2
                              + basin.Pole * age * (0.45f + age * 0.55f) * (0.7f + 0.6f * Random01(ref state)));
                    lon *= Mathf.Deg2Rad;
                    lat *= Mathf.Deg2Rad;
                    float life = Mathf.SmoothStep(0, 1, 1 - Mathf.Abs(2 * age - 1));
                    float speed = life * (23 + 43 * Random01(ref state));
                    float radius = (31 + 37 * Random01(ref state) + 24 * (1 - life)) / 6371f;
                    float cosLat = Mathf.Cos(lat);
                    centers[count] = new Vector4(Mathf.Cos(lon) * cosLat, Mathf.Sin(lat), Mathf.Sin(lon) * cosLat, speed);
                    details[count] = new Vector4(radius, age, seed, sign);
                    if (++count == MaxCyclones) return;
                }
            }
            Array.Clear(centers, count, MaxCyclones - count);
            Array.Clear(details, count, MaxCyclones - count);
        }

        public static int CycloneCount(double time)
        {
            PrepareCyclones(Phase(time));
            return count;
        }

        /// <summary>Returns (unit center xyz, tangential m/s). Data is (radius
        /// of maximum wind / Earth radius, lifetime fraction, seed, hemisphere).</summary>
        public static Vector4 Cyclone(double time, int index, out Vector4 data)
        {
            PrepareCyclones(Phase(time));
            if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
            data = details[index];
            return centers[index];
        }

        static Vector2 Background(Vector3 p, float blend)
        {
            float x = (Mathf.Atan2(p.z, p.x) / (2 * Mathf.PI) + 0.5f) * Width - 0.5f;
            float y = Mathf.Clamp((Mathf.Asin(Mathf.Clamp(p.y, -1, 1)) / Mathf.PI + 0.5f) * Height - 0.5f, 0, Height - 1);
            int ix = Mathf.FloorToInt(x), iy = (int)y;
            int l = (ix + Width) % Width, r = (l + 1) % Width;
            int lo = iy * Width, hi = Math.Min(iy + 1, Height - 1) * Width;
            Vector4 a = Vector4.LerpUnclamped(wind[lo + l], wind[lo + r], x - ix);
            Vector4 b = Vector4.LerpUnclamped(wind[hi + l], wind[hi + r], x - ix);
            Vector4 pair = Vector4.LerpUnclamped(a, b, y - iy);
            return new Vector2(Mathf.Lerp(pair.x, pair.z, blend), Mathf.Lerp(pair.y, pair.w, blend));
        }

        /// <summary>Horizontal wind in body-local m/s, including cyclone inflow.</summary>
        public static Vector3 Sample(Vector3 bodyDirection, double time)
        {
            if (!WindField.Enabled) return Vector3.zero;
            Vector3 p = bodyDirection.normalized;
            Vector3 east = Vector3.Cross(p, Vector3.up).normalized;
            if (east.sqrMagnitude == 0) return Vector3.zero;
            double phase = Phase(time);
            Vector2 en = Background(p, PrepareWind(phase));
            Vector3 velocity = en.x * east + en.y * Vector3.Cross(east, p);
            PrepareCyclones(phase);
            for (int i = 0; i < count; i++)
            {
                Vector3 c = centers[i];
                float d2 = (p - c).sqrMagnitude;
                if (d2 >= 0.0256f) continue;
                float r = details[i].x;
                float fade = 1 - Mathf.SmoothStep(0, 1, (d2 - 0.0064f) / 0.0192f);
                Vector3 inward = c - p * Vector3.Dot(p, c);
                velocity += (Vector3.Cross(p, c) * details[i].w + 0.2f * inward)
                          * (2 * r * centers[i].w / (d2 + r * r) * fade);
            }
            return velocity;
        }

        public static void Bind(MaterialPropertyBlock block, double time)
        {
            double phase = Phase(time);
            float blend = PrepareWind(phase);
            PrepareCyclones(phase);
            if (map == null)
            {
                map = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true)
                {
                    name = "ReAtmo Earth wind", hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear, wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp
                };
                uploaded = -1;
            }
            if (uploaded != interval)
            {
                // Unity 2019: upload packed RGBA floats without a staging byte[].
                var pin = GCHandle.Alloc(wind, GCHandleType.Pinned);
                try { map.LoadRawTextureData(pin.AddrOfPinnedObject(), wind.Length * 4 * sizeof(float)); }
                finally { pin.Free(); }
                map.Apply(false, false);
                uploaded = interval;
            }
            // lerp(RG, BA, season.z) is east/north m/s; add the analytic
            // cyclone velocity as in Sample, then multiply by season.w.
            block.SetTexture("_RW_Wind", map);
            block.SetVector("_RW_Season", new Vector4((float)phase, Summer(phase), blend, WindField.Enabled ? 1 : 0));
            block.SetFloat("_RW_CycloneCount", count);
            block.SetVectorArray("_RW_Cyclones", centers);
            block.SetVectorArray("_RW_CycloneData", details);
        }

        public static void Release()
        {
            if (map != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(map);
                else UnityEngine.Object.DestroyImmediate(map);
            }
            map = null;
            wind = null;
            interval = uploaded = -1;
            stormTime = double.NaN;
        }
    }
}
