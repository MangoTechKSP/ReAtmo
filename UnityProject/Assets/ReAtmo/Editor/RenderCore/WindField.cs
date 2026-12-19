using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    /// <summary>Metres and seconds. The horizontal field is the derivative
    /// of the same bounded rotations used to advect the cloud shell.</summary>
    public static class WindField
    {
        public static bool Enabled = true;

        public static Matrix4x4 Rotation(double t, float radius, float mean)
        {
            if (!Enabled || mean == 0) return Matrix4x4.identity;
            double zonal = mean * (t + 25 * Math.Sin(t * 0.008));
            double cross = mean * 17 * Math.Sin(t * 0.012);
            double deg = 180.0 / (Math.PI * radius);
            var east = Quaternion.AngleAxis((float)(-zonal * deg % 360), Vector3.up);
            var north = Quaternion.AngleAxis((float)(-cross * deg), Vector3.forward);
            return Matrix4x4.Rotate(east * north);
        }

        public static Vector3 Sample(Vector3 pole, Vector3 transverse, Vector3 up,
            double seconds, float mean, float referenceHeight, float altitude, float aboveGround)
        {
            if (!Enabled || mean == 0f) return Vector3.zero;
            float boundary = Mathf.Clamp01(Mathf.Log(1f + 5f * Mathf.Max(0, aboveGround)) / 7f);
            float shear = Mathf.Clamp(Mathf.Pow(Mathf.Max(10, altitude) / Mathf.Max(referenceHeight, 10), 0.14f), 0.32f, 1.6f);
            float gust = (float)(0.06 * Math.Sin(seconds * 0.47 + 21 * Vector3.Dot(up, transverse))
                + 0.035 * Math.Sin(seconds * 1.17 + 53 * Vector3.Dot(up, pole)));
            var rotation = pole * (1f + 0.2f * (float)Math.Cos(seconds * 0.008) + gust)
                         + transverse * (0.204f * (float)Math.Cos(seconds * 0.012));
            return Vector3.Cross(rotation, up) * (mean * shear * Mathf.Lerp(0.16f, 1f, boundary));
        }
    }
}
