using System;
using System.Collections.Generic;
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
        // Inward velocity relative to the tangential circulation at cloud inflow.
        internal const float Inflow = 0.23f;
        const float Outflow = 0.27f;

        // One bilinear lookup gives two successive ~6 h forecasts. Keep the same
        // texels on CPU for flight physics; no readback or GPU needed to sample.
        static Vector4[] wind;
        static readonly Vector4[] waves = new Vector4[Width];
        static Texture2D map;
        static int interval = -1, uploaded = -1;
        static readonly Vector4[] centers = new Vector4[MaxCyclones];
        static readonly Vector4[] details = new Vector4[MaxCyclones];
        static double stormTime = double.NaN;
        static int count, pacificCount;

        static double Phase(double time)
        {
            double phase = time % Year / Year;
            return phase < 0 ? phase + 1 : phase;
        }

        // Day zero is Jan 1. Positive at northern summer solstice.
        internal static float Summer(double phase)
        {
            return (float)Math.Cos(2 * Math.PI * (phase - 172.0 / Days));
        }

        static float Belt(float x) { return Mathf.Exp(-x * x); }

        static void Forecast(int index, bool next, bool shift = false)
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
                    ref Vector4 w = ref waves[x];
                    float u = polar * (east + jet * (3 * w.x + 2 * w.y)
                              + 1.7f * trade * w.z + 10 * monsoon * w.w);
                    float v = polar * (north + jet * (4 * w.y - 2 * w.x)
                              + 1.4f * trade * w.z + 4 * monsoon * w.w);
                    ref Vector4 cell = ref wind[y * Width + x];
                    if (next)
                    {
                        if (shift) { cell.x = cell.z; cell.y = cell.w; }
                        cell.z = u; cell.w = v;
                    }
                    else
                    {
                        if (shift) { cell.z = cell.x; cell.w = cell.y; }
                        cell.x = u; cell.y = v;
                    }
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
                // Adjacent forecasts share one endpoint, including the year seam.
                // Move that pair in-place while writing the newly exposed endpoint.
                int next = (index + 1) % Intervals;
                if (interval >= 0 && index == (interval + 1) % Intervals)
                    Forecast(next, true, true);
                else if (interval == next)
                    Forecast(index, false, true);
                else
                {
                    Forecast(index, false);
                    Forecast(next, true);
                }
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
            new Basin(148, 13, 10, 38, 22, 26, 12, 22, 101, 129, 148, 176, 184, 195, 202, 212,
                225, 234, 242, 249, 263, 270, 278, 287, 311, 325),
            new Basin(-107, 9, 11, 31, 12, 10, 144, 152, 162, 173, 182, 191, 201, 210, 221, 230,
                239, 244, 253, 266, 281, 295, 309),
            new Basin(-44, 19, 11, 48, 21, 29, 166, 179, 193, 205, 215, 229, 238, 246, 252, 259,
                266, 274, 284, 299, 312, 324),
            // North Indian Ocean: pre- and post-monsoon seasons.
            new Basin(91, 3, 8, 10, 15, 8, 112, 129, 139, 291, 310, 334),
            new Basin(69, 3, 10, 14, 13, 5, 69, 152, 301),
            // Southwest Indian, Australian, South Pacific (crosses the dateline).
            new Basin(79, 14, -10, 34, 18, 16, 0, 13, 29, 42, 56, 67, 82, 92, 102, 316, 327, 348),
            new Basin(124, 9, -11, 23, 13, 9, 8, 19, 34, 49, 63, 77, 89, 96, 320, 340, 350, 357),
            new Basin(177, 13, -12, 16, 17, 32, 4, 24, 39, 54, 72, 89, 110, 317, 333, 344, 359)
        };

        static float Random01(ref uint state)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return (state >> 8) * (1f / 16777216f);
        }

        static double PeakOffset(double day, int peak)
        {
            double delta = day - peak;
            if (delta < -Days * 0.5) delta += Days;
            if (delta > Days * 0.5) delta -= Days;
            return delta;
        }

        // Coast crossings are compiled offline from Natural Earth 1:50m land.
        // Coordinates are quarter degrees east and thousandths of storm life.
        // Integrate the same intervals on any seek, without per-frame terrain queries.
        readonly struct Coast
        {
            public readonly float Offset;
            readonly ushort[] crossings;

            public Coast(int shift, params ushort[] edges)
            {
                Offset = shift * .25f;
                crossings = edges;
            }

            public float Retention(float age, float days)
            {
                if (crossings == null || crossings.Length == 0 || age * 1000 <= crossings[0]) return 1;
                float deficit = 0;
                float cursor = 0;
                float hours = days * .024f;
                float now = age * 1000;
                for (int i = 0; i < crossings.Length && crossings[i] < now; i += 2)
                {
                    float entry = crossings[i];
                    float exit = Mathf.Min(now, crossings[i + 1]);
                    // Gradual recovery over water, faster decay inland.
                    deficit *= Mathf.Exp(-(entry - cursor) * hours / 30);
                    deficit = 1 - (1 - deficit) * Mathf.Exp(-(exit - entry) * hours / 13);
                    cursor = exit;
                }
                return 1 - .86f * deficit * Mathf.Exp(-(now - cursor) * hours / 30);
            }
        }

        // Regenerate with build/storm-coasts.py after changing the track formula or calendar.
        static Coast Coastline(int basin, int day)
        {
            switch (basin * 1000 + day)
            {
                // Begin generated coastlines
                case 12: return new Coast(1, 813, 841);
                case 184: return new Coast(3, 510, 669, 701, 707);
                case 195: return new Coast(1);
                case 202: return new Coast(0, 653, 658, 830, 837);
                case 225: return new Coast(0, 846, 851, 859, 973);
                case 234: return new Coast(0, 991, 1000);
                case 242: return new Coast(0, 941, 1000);
                case 263: return new Coast(0, 955, 973);
                case 278: return new Coast(24, 543, 691, 886, 935);
                case 287: return new Coast(0, 871, 878, 897, 998);
                case 311: return new Coast(8, 533, 550);
                case 325: return new Coast(12, 956, 987, 995, 1000);
                case 2179: return new Coast(1, 584, 598, 643, 661);
                case 2193: return new Coast(-13, 619, 670, 874, 880);
                case 2205: return new Coast(-1);
                case 2246: return new Coast(0, 938, 1000);
                case 2252: return new Coast(0, 913, 920, 927, 943, 945, 951, 952, 964, 966, 974, 977, 988, 989, 1000);
                case 2259: return new Coast(-7, 516, 576, 631, 744, 931, 938);
                case 2266: return new Coast(1, 762, 768, 776, 781, 782, 788, 852, 967);
                case 2284: return new Coast(5, 921, 987, 989, 1000);
                case 2312: return new Coast(10, 758, 821);
                case 2324: return new Coast(25);
                case 3112: return new Coast(0, 611, 1000);
                case 3129: return new Coast(0, 802, 1000);
                case 3139: return new Coast(0, 626, 1000);
                case 3334: return new Coast(0, 789, 803, 805, 1000);
                case 4069: return new Coast(0, 879, 1000);
                case 4152: return new Coast(0, 885, 935);
                case 4301: return new Coast(0, 944, 1000);
                case 5067: return new Coast(0, 690, 696);
                case 7004: return new Coast(1);
                case 7072: return new Coast(0, 546, 561);
                // End generated coastlines
                default: return default;
            }
        }

        // Cache raw draws only. Storing the scaled expressions here would
        // introduce additional rounding on Mono.
        struct Storm
        {
            public readonly Basin Basin;
            public readonly int Peak;
            public readonly Coast Coast;
            public readonly float Size, Steering;
            public readonly float Duration, Seed, Drift, Curve, Latitude, Travel, Speed, Radius;

            public Storm(int b, int peak)
            {
                Basin = basins[b];
                Peak = peak;
                uint state = (uint)(7919 * (b + 1) + 137 * peak);
                Duration = Random01(ref state);
                Seed = Random01(ref state);
                Drift = Random01(ref state);
                Curve = Random01(ref state);
                Latitude = Random01(ref state);
                Travel = Random01(ref state);
                Speed = Random01(ref state);
                Radius = Random01(ref state);
                // Neither the outer cloud extent nor the wind radius is a longitude.
                Size = Random01(ref state);
                Steering = Random01(ref state);
                Coast = Coastline(b, peak);
            }
        }

        // Lazy, immutable year. The first 367 entries are offsets (including
        // the end sentinel), followed by storm indices in authored order.
        static class StormCalendar
        {
            public static readonly Storm[] Storms;
            public static readonly ushort[] Entries;

            static StormCalendar()
            {
                int total = 0;
                foreach (Basin basin in basins) total += basin.Peaks.Length;
                Storms = new Storm[total];
                int index = 0;
                for (int b = 0; b < basins.Length; b++)
                    foreach (int peak in basins[b].Peaks)
                        Storms[index++] = new Storm(b, peak);

                int header = (int)Days + 2;
                var entries = new List<ushort>(header + 14 * total);
                for (int i = 0; i < header; i++) entries.Add(0);
                entries[0] = (ushort)entries.Count;
                for (int day = 0; day <= (int)Days; day++)
                {
                    // A peak's circular distance changes by at most one day.
                    for (int i = 0; i < Storms.Length; i++)
                        if (Math.Abs(PeakOffset(day, Storms[i].Peak)) < 6.5)
                            entries.Add(checked((ushort)i));
                    entries[day + 1] = checked((ushort)entries.Count);
                }
                Entries = entries.ToArray();
            }
        }

        static void PrepareCyclones(double phase)
        {
            if (stormTime == phase) return;
            stormTime = phase;
            UpdateCyclones(phase * Days);
        }

        static void UpdateCyclones(double day)
        {
            count = pacificCount = 0;
            Storm[] storms = StormCalendar.Storms;
            ushort[] entries = StormCalendar.Entries;
            int first = 0, end = 0;
            if (day >= 0 && day <= Days)
            {
                first = entries[(int)day];
                end = entries[(int)day + 1];
            }
            for (int i = first; i < end; i++)
            {
                Storm storm = storms[entries[i]];
                double delta = PeakOffset(day, storm.Peak);
                if (Math.Abs(delta) >= 5.5) continue;
                float days = 7 + 4 * storm.Duration;
                float age = 0.5f + (float)delta / days;
                if (age <= 0 || age >= 1) continue;

                Basin basin = storm.Basin;
                float sign = Mathf.Sign(basin.Lat);
                float seed = storm.Seed;
                float bend = Mathf.Max(0, (age - 0.4f) / 0.6f);
                float lon = basin.Lon + basin.Spread * (2 * seed - 1)
                          - basin.West * age * (0.8f + 0.4f * storm.Drift)
                          + basin.Turn * bend * bend * (0.25f + storm.Curve);
                float lat = basin.Lat + sign * (5 * storm.Latitude - 2
                          + basin.Pole * age * (0.45f + age * 0.55f) * (0.7f + 0.6f * storm.Travel));
                // Vary steering smoothly within the basin. South Pacific
                // systems can also track southeast across the date line.
                float wave = Mathf.Sin(Mathf.PI * age);
                float phase = 2 * Mathf.PI * (age + storm.Steering);
                lon += storm.Coast.Offset + 1.65f * wave * Mathf.Sin(phase);
                lat += sign * .85f * wave * Mathf.Cos(phase);
                if (basin == basins[7]) lon += 33 * age * Mathf.Max(0, 2 * storm.Curve - 1);
                lon *= Mathf.Deg2Rad;
                lat *= Mathf.Deg2Rad;
                float life = Mathf.SmoothStep(0, 1, 1 - Mathf.Abs(2 * age - 1));
                // The first basin contains exactly twenty typhoon peaks.
                // Keep a discernible mature phase even for the weakest tracks.
                bool pacific = basin == basins[0];
                if (pacific) pacificCount++;
                float peakWind = 23 + 43 * storm.Speed;
                if (pacific) peakWind = Mathf.Max(peakWind, 39 + 4 * storm.Speed);
                float speed = life * peakWind * storm.Coast.Retention(age, days);
                // The eyewall contracts towards maturity. Broad rainbands
                // can surround a compact eye and vice versa. All consumers
                // share this physical radius, including the flight wind field.
                float radius = (22 + 56 * storm.Radius + 20 * (1 - life)) / 6371f;
                float cosLat = Mathf.Cos(lat);
                centers[count] = new Vector4(Mathf.Cos(lon) * cosLat, Mathf.Sin(lat), Mathf.Sin(lon) * cosLat, speed);
                details[count] = new Vector4(radius, age, storm.Size, sign);
                if (++count == MaxCyclones) return;
            }
            Array.Clear(centers, count, MaxCyclones - count);
            Array.Clear(details, count, MaxCyclones - count);
        }

        // The calendar is ordered by basin. At a Pacific peak its centre
        // always comes first because those peaks are at least six days apart.
        public static double NextTyphoon(double time, out Vector4 center)
        {
            double day = Phase(time) * Days;
            double wait = Days;
            foreach (int peak in basins[0].Peaks)
            {
                double delta = peak - day;
                if (delta < -1e-8) delta += Days;
                wait = Math.Min(wait, Math.Max(0, delta));
            }
            center = Cyclone(time + wait * 86400, 0, out _);
            return wait * 86400;
        }

        internal static int PacificCount(double time)
        {
            PrepareCyclones(Phase(time));
            return pacificCount;
        }

        // Local flashes near a mature eyewall are much less common than
        // in continental thunderstorms. Work in angular distance like the GPU.
        internal static bool InCycloneCore(double time, Vector3 unitPosition)
        {
            PrepareCyclones(Phase(time));
            for (int i = 0; i < count; i++)
            {
                float edge = 2.5f * details[i].x;
                if (centers[i].w >= 33 && (unitPosition - (Vector3)centers[i]).sqrMagnitude < edge * edge)
                    return true;
            }
            return false;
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

        // Each region describes a seasonal severe-weather corridor. Slots are
        // deterministic across saves and time warp. The caller checks actual
        // terrain and the local column before drawing a funnel.
        static readonly Vector4[] tornadoRegions =
        {
            new Vector4(35, 46, -104, -91),  // US Great Plains and Canadian prairies
            new Vector4(29, 37, -93, -81),   // Southeastern US
            new Vector4(-37, -23, -65, -50), // La Plata basin
            new Vector4(21, 29, 85, 93),    // Bengal and adjoining plains
            new Vector4(43, 53, 1, 24),     // Temperate European lowlands
            new Vector4(-34, -23, 144, 152),// Eastern Australian interior
            new Vector4(-32, -23, 23, 31)   // South African Highveld
        };

        public static bool TryTornado(double time, float latitude, float longitude, out Vector4 re)
        {
            re = Vector4.zero;
            int y = Mathf.FloorToInt(latitude * 4f);
            int x = Mathf.FloorToInt(longitude * 4f);
            float solarDay = (float)Phase(time);
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int cellX = x + dx, cellY = y + dy;
                float lat = (cellY + 0.5f) * 0.25f;
                float lon = (cellX + 0.5f) * 0.25f;
                foreach (var region in tornadoRegions)
                {
                    if (lat < region.x || lat > region.y || lon < region.z || lon > region.w) continue;
                    float localSeason = Mathf.Cos(2f * Mathf.PI * (solarDay - (lat < 0 ? 0.94f : 0.425f)));
                    if (localSeason < 0.28f) break;
                    double day = Math.Floor((time + lon * 240d) / 86400.0);
                    uint state = unchecked((uint)(cellX * 198491317 ^ cellY * 6542989 ^ (int)day * 357239));
                    state ^= state >> 16;
                    if (Random01(ref state) > 0.032f * localSeason) break;
                    float localHour = 13.25f + 5.6f * Random01(ref state);
                    float duration = 560f + 1410f * Random01(ref state);
                    double start = day * 86400 + localHour * 3600 - lon * 240;
                    float age = (float)(time - start) / duration;
                    if (age <= 0f || age >= 1f) break;
                    float strength = Mathf.SmoothStep(0f, 1f, Mathf.Min(age, 1f - age) * 4f);
                    re = new Vector4(lat + (age - 0.5f) * 0.07f, lon + (age - 0.5f) * 0.22f,
                        strength, Random01(ref state));
                    return true;
                }
            }
            return false;
        }

        static Vector2 Background(Vector3 p, float blend, float latitude)
        {
            float x = (Mathf.Atan2(p.z, p.x) / (2 * Mathf.PI) + 0.5f) * Width - 0.5f;
            float y = Mathf.Clamp((latitude / Mathf.PI + 0.5f) * Height - 0.5f, 0, Height - 1);
            int ix = Mathf.FloorToInt(x), iy = (int)y;
            int l = (ix + Width) % Width, r = (l + 1) % Width;
            int lo = iy * Width, hi = Math.Min(iy + 1, Height - 1) * Width;
            Vector4 a = Vector4.LerpUnclamped(wind[lo + l], wind[lo + r], x - ix);
            Vector4 b = Vector4.LerpUnclamped(wind[hi + l], wind[hi + r], x - ix);
            Vector4 pair = Vector4.LerpUnclamped(a, b, y - iy);
            return new Vector2(Mathf.Lerp(pair.x, pair.z, blend), Mathf.Lerp(pair.y, pair.w, blend));
        }

        // Upper winds depend on latitude, height and season. Keep the
        // same parameters in EarthFlow so the cirrus drifts with the jet.
        public static float UpperJet(float latitude, float heightKm, float summer)
        {
            float north = Mathf.Sign(latitude);
            float magnitude = Mathf.Abs(latitude);
            float polar = Belt((magnitude - (48f + 6f*north*summer)) / 12f) *
                Belt((heightKm - (9.8f + 1.3f*north*summer))/3.0f);
            float subtropical = Belt((magnitude - (28f + 3.5f*north*summer)) / 9.5f) *
                Belt((heightKm - 12.6f)/3.1f);
            float season = 1f - 0.22f*north*summer;
            return season * (34f*polar + 24f*subtropical) * Mathf.SmoothStep(0,1,Mathf.InverseLerp(3f,7f,heightKm));
        }

        /// <summary>Wind in body-local metres per second, referenced to 10 m.</summary>
        public static Vector3 Sample(Vector3 bodyDirection, double time) => Sample(bodyDirection,time,10f,10f,false);

        public static Vector3 Sample(Vector3 bodyDirection, double time, float altitude, float agl, bool overWater)
        {
            if (!WindField.Enabled) return Vector3.zero;
            Vector3 p = bodyDirection.normalized;
            Vector3 east = Vector3.Cross(p, Vector3.up).normalized;
            if (east.sqrMagnitude == 0) return Vector3.zero;
            double phase = Phase(time);
            float latitude = Mathf.Asin(Mathf.Clamp(p.y, -1, 1));
            Vector2 en = Background(p, PrepareWind(phase), latitude);
            Vector3 north = Vector3.Cross(east, p);
            float lat = latitude * Mathf.Rad2Deg;
            float heightKm = Mathf.Max(0, altitude) * 0.001f;
            float surface = WindField.SurfaceShear(agl, overWater);
            float lowLevel = 1f - 0.47f*Mathf.SmoothStep(0,1,Mathf.InverseLerp(2.1f,8.5f,heightKm));
            Vector3 velocity = (en.x * east + en.y * north) * (surface * lowLevel);
            // Gradual veer above the friction layer, with opposite rotation
            // in the southern hemisphere. No instability is added at sea level.
            float turn = Mathf.Sign(lat) * 0.19f * Mathf.SmoothStep(0,1,Mathf.InverseLerp(10f,850f,agl));
            velocity = velocity * Mathf.Cos(turn) + Vector3.Cross(p,velocity) * Mathf.Sin(turn);
            // The jet profile has zero weight through 3 km.
            velocity += east * (heightKm <= 3f ? 0f : UpperJet(lat,heightKm,Summer(phase)));
            PrepareCyclones(phase);
            for (int i = 0; i < count; i++)
            {
                Vector3 c = centers[i];
                float d2 = (p - c).sqrMagnitude;
                if (d2 >= 0.0256f) continue;
                float r = details[i].x;
                float fade = 1 - Mathf.SmoothStep(0, 1, (d2 - 0.0064f) / 0.0192f);
                Vector3 inward = c - p * Vector3.Dot(p, c);
                float rotor = 2 * r * centers[i].w / (d2 + r * r) * fade;
                float decay = Mathf.Exp(-0.16f * Mathf.Max(0,heightKm-0.8f));
                float inflow = Inflow * (1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.15f,3.2f,heightKm)));
                float outflow = Outflow * Belt((heightKm - 10.9f) / 2.6f);
                velocity += ((Vector3.Cross(p, c) * details[i].w + inflow * inward) * (surface * decay)
                    - outflow * inward) * rotor;
            }
            return velocity;
        }

        // Choose a different neighbourhood of the native climate field at
        // each forecast boundary. Random access makes time warp, reverts and
        // negative UT deterministic. Interval zero is the original chart.
        static Vector4 AirMass(int index)
        {
            if (index == 0) return Vector4.zero;
            uint state = unchecked((uint)index * 2654435761u);
            return new Vector4((Random01(ref state) - 0.5f) * 0.22f,
                (Random01(ref state) - 0.5f) * 0.43f,
                (Random01(ref state) - 0.5f) * 0.22f, 0);
        }

        // Use about six hours per system at full size. The interval scales
        // with radius so the same wind in m/s covers the same angular arc.
        // Rounding the number of systems, not the time, closes the orbit.
        public static void AirMasses(double phase, double year, double radius,
            out Vector4 current, out Vector4 next)
        {
            if (!WindField.Enabled)
            {
                current = next = Vector4.zero;
                return;
            }
            radius = Math.Max(1, radius);
            int periods = (int)Math.Min(65536, Math.Max(2,
                Math.Round(year * 6371000.0 / (21600.0 * radius))));
            double position = (phase - Math.Floor(phase)) * periods;
            int slot = Math.Min(periods - 1, (int)position);
            current = AirMass(slot);
            next = AirMass((slot + 1) % periods);
            current.w = (float)(position - slot);
            next.w = (float)(year / periods / radius);
        }

        internal static void BindCycloneCenters(MaterialPropertyBlock block, FlatCloudLayer ice, double time)
        {
            if (ice.AnnualWeather)
            {
                PrepareCyclones(Phase(ice.ForecastTime(time)));
                block.SetVectorArray(ShaderIds.RW_Cyclones, centers);
            }
            block.SetFloat(ShaderIds.RW_CycloneCount, ice.AnnualWeather ? count : 0);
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
            block.SetTexture(ShaderIds.RW_Wind, map);
            block.SetVector(ShaderIds.RW_Season, new Vector4((float)phase, Summer(phase), blend, WindField.Enabled ? 1 : 0));
            // The ice shield follows divergence near the outflow maximum.
            float tangential = Mathf.Exp(-0.16f * (10.9f - 0.8f));
            block.SetVector(ShaderIds.RW_Flow, new Vector4(Inflow, -Outflow / tangential, tangential, 0));
            block.SetFloat(ShaderIds.RW_CycloneCount, count);
            block.SetVectorArray(ShaderIds.RW_Cyclones, centers);
            block.SetVectorArray(ShaderIds.RW_CycloneData, details);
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
