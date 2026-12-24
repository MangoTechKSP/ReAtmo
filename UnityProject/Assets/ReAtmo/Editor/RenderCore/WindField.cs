using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    /// <summary>Metres and seconds. The horizontal field is the derivative
    /// of the same bounded rotations used to advect the cloud shell.</summary>
    public static class WindField
    {
        public static bool Enabled = true;

        // The page, history, cloud pass and shadow mask request the same drift.
        // Cache only the wind rotation. Each camera still supplies its own body frame.
        struct RotationCache
        {
            public double Time;
            public float Radius, Mean;
            public Matrix4x4 Matrix;
        }
        [ThreadStatic] static RotationCache last;

        public static Matrix4x4 Rotation(double t, float radius, float mean)
        {
            if (!Enabled || mean == 0) return Matrix4x4.identity;
            if (last.Time == t && last.Radius == radius && last.Mean == mean) return last.Matrix;
            double zonal = mean * (t + 25 * Math.Sin(t * 0.008));
            double cross = mean * 17 * Math.Sin(t * 0.012);
            double deg = 180.0 / (Math.PI * radius);
            var east = Quaternion.AngleAxis((float)(-zonal * deg % 360), Vector3.up);
            var north = Quaternion.AngleAxis((float)(-cross * deg), Vector3.forward);
            last.Matrix = Matrix4x4.Rotate(east * north);
            last.Time = t;
            last.Radius = radius;
            last.Mean = mean;
            return last.Matrix;
        }

        // Neutral boundary layer, referenced to a 10 metre forecast. The
        // logarithmic part levels out as the surface influence ends.
        public static float SurfaceShear(float aglMetres, bool overWater)
        {
            float roughness = overWater ? 0.001f : 0.14f;
            float height = Mathf.Max(0, aglMetres);
            height = 240f * height / (230f + height);
            return Mathf.Log(1f + height / roughness) / Mathf.Log(1f + 10f / roughness);
        }

        public static Vector3 Sample(Vector3 pole, Vector3 transverse, Vector3 up,
            double seconds, float mean, float referenceHeight, float altitude, float aboveGround, bool overWater = false)
        {
            if (!Enabled || mean == 0f) return Vector3.zero;
            float boundary = Mathf.Clamp01(SurfaceShear(aboveGround, overWater) / 1.46f);
            float shear = Mathf.Clamp(Mathf.Pow(Mathf.Max(10, altitude) / Mathf.Max(referenceHeight, 10), 0.14f), 0.32f, 1.6f);
            float gust = (float)(0.06 * Math.Sin(seconds * 0.47 + 21 * Vector3.Dot(up, transverse))
                + 0.035 * Math.Sin(seconds * 1.17 + 53 * Vector3.Dot(up, pole)));
            var rotation = pole * (1f + 0.2f * (float)Math.Cos(seconds * 0.008) + gust)
                         + transverse * (0.204f * (float)Math.Cos(seconds * 0.012));
            return Vector3.Cross(rotation, up) * (mean * shear * boundary);
        }
    }
}
