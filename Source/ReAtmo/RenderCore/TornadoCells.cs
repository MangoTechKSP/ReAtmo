using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Deterministic opportunities for a visible funnel. The caller must also
    // verify the weather and ground at the candidate, not at the camera.
    internal struct TornadoCells
    {
        const double CellKm = 24;
        readonly double time, longitude, sunLongitude, slot;
        readonly int rows, centreRow, spin;
        readonly uint seed;
        int index;

        internal TornadoCells(string name, double radiusKm, double period, double time,
            double latitude, double longitude, double sunLongitude)
        {
            this.time = time;
            this.longitude = longitude;
            this.sunLongitude = sunLongitude;
            // Stagger opportunities across the local day, without scaling
            // physical lifetimes or travel distance with the rotation period.
            slot = Math.Max(1800, Math.Min(7200, Math.Abs(period)/8));
            spin = period < 0 ? -1 : 1;
            rows = Math.Max(1, (int)Math.Round(Math.PI * radiusKm / CellKm));
            centreRow = Math.Min(rows-1, (int)Math.Floor((latitude+90)*rows/180));
            seed = 2166136261u;
            foreach (char c in name) seed = unchecked((seed ^ c) * 16777619u);
            index = 0;
        }

        static uint Mix(uint x)
        {
            unchecked
            {
                x = (x ^ (x >> 16)) * 0x7feb352du;
                x = (x ^ (x >> 15)) * 0x846ca68bu;
                return x ^ (x >> 16);
            }
        }

        static double Unit(uint x) => (x >> 8) / 16777216.0;
        static double Wrap(double x) => x - 360*Math.Floor((x+180)/360);

        internal bool Next(out Vector4 candidate)
        {
            while (index < 25)
            {
                int row = centreRow + index/5 - 2, dx = index%5 - 2;
                index++;
                if (row < 0 || row >= rows) continue;
                double lat = (row+0.5)*180/rows - 90;
                int columns = Math.Max(1, (int)Math.Round(2*rows*Math.Cos(lat*Math.PI/180)));
                if (dx+2 >= columns) continue;
                int x = (int)Math.Floor((Wrap(longitude)+180)*columns/360) + dx;
                x = (x + 2*columns) % columns;
                double lon = (x+0.5)*360/columns - 180;
                uint cell = Mix(seed ^ unchecked((uint)row*198491317u ^ (uint)x*6542989u));
                double cycle = Math.Floor(time/slot);
                uint eventId = Mix(cell ^ unchecked((uint)(long)cycle));
                // Rare even before testing the chart. Keep the rate per hour
                // comparable across short and long planetary days.
                double draw = Unit(eventId) * 3600 / (0.012*slot);
                if (draw >= 1) continue;
                double length = Unit(Mix(eventId+1));
                double seconds = 120 + 480*length*length;
                double start = cycle*slot + Unit(Mix(eventId+2))*(slot-seconds);
                double age = (time-start)/seconds;
                if (!(age > 0 && age < 1)) continue;

                // Use the observed subsolar meridian instead of assuming
                // longitude zero faces the sun at the epoch.
                double angle = spin*Wrap(lon-sunLongitude);
                double weight = double.IsNaN(angle) ? 0.4 :
                    0.16 + 0.84*Math.Max(0, Math.Cos((angle-60)*Math.PI/180));
                if (draw >= weight) continue;
                float strength = Mathf.SmoothStep(0,1,(float)(Math.Min(age,1-age)*5)) *
                    Mathf.SmoothStep(0,1,(float)((weight-draw)*6));
                double drift = (age-0.5)*seconds*(0.006+0.009*Unit(Mix(eventId+3)))/CellKm;
                lon = Wrap(lon + drift*360/columns);
                lat += drift*(Unit(Mix(eventId+4))-0.5)*180/rows;
                candidate = new Vector4((float)lat, (float)lon, strength, 0);
                return true;
            }
            candidate = Vector4.zero;
            return false;
        }

        // BakeStorm's typed rain sheets cannot exceed 0.46. R includes
        // frozen precipitation, and A measures depth, not rotation or shear.
        internal static bool Convective(Vector4 column) => column.x > 0.55f && column.w > 0.42f;

        // The game's precipitation partition is fully liquid at 275 K.
        internal static float Strength(Vector4 column, double kelvin)
        {
            if (!(kelvin >= 275) || !Convective(column)) return 0;
            return Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.55f,0.8f,column.x)) *
                Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.42f,0.65f,column.w));
        }

        // Untyped rain and optical depth cannot identify convection. Match
        // BakeStorm's thickness cap (only ~0.58 on Laythe), retaining an
        // absolute precipitation floor even for unusually thin layers.
        internal static float ProxyCore(Vector4 column, float thicknessKm)
        {
            if (!(column.x > 0.45f && column.w > 0.52f)) return 0;
            float cap = Mathf.SmoothStep(0,1,Mathf.InverseLerp(1.15f,3.3f,thicknessKm));
            if (!(cap > 0)) return 0;
            return Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.85f,0.98f,column.x/cap)) *
                Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.52f,0.65f,column.w));
        }

        internal static float ProxyGain(float contrast, float speedDifference)
        {
            if (!(contrast > 0.06f && speedDifference > 5f)) return 0;
            return Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.06f,0.16f,contrast)) *
                Mathf.SmoothStep(0,1,Mathf.InverseLerp(5,8,speedDifference));
        }

        internal static float Height(float bottomKm, float thicknessKm, double terrainMetres)
        {
            if (!(terrainMetres > 4 && terrainMetres < 2600)) return 0;
            float height = bottomKm + Mathf.Min(0.45f, thicknessKm*0.08f) - (float)terrainMetres*0.001f;
            return height > 0.4f && height < 3.5f ? height : 0;
        }
    }
}
