using ReAtmo.Rendering;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>
    /// Per-camera, per-frame data shared by all features.
    /// Positions are computed in double precision relative to the camera and only then narrowed to float,
    /// so real-scale planets do not lose precision.
    /// </summary>
    public sealed class FrameContext
    {
        public Camera Camera;
        public CameraKind Kind;
        public int FrameIndex;
        public double UniversalTime;

        public Matrix4x4 View;
        public Matrix4x4 Projection;
        /// <summary>Projection as the GPU sees it (reversed depth and render-target flip applied).</summary>
        public Matrix4x4 GpuProjection;
        public Matrix4x4 InverseViewProjection;

        /// <summary>Metres per world unit of this camera: 1 for local cameras, the scaled-space factor for the scaled camera.</summary>
        public double UnitsToMeters;

        /// <summary>The body the camera is closest to (by altitude). May be null.</summary>
        public CelestialBody MainBody;
        public BodyBinding MainBinding;
        /// <summary>Centre of <see cref="MainBody"/> relative to the camera, in metres, in this camera's world orientation.</summary>
        public Vector3d MainBodyCenter;
        /// <summary>Camera height above the main body's sea level, in metres.</summary>
        public double CameraAltitude;

        /// <summary>Unit vector from the camera towards the primary star.</summary>
        public Vector3 SunDirection;
        public bool HasSun;

        public void Update(Camera cam, CameraKind kind)
        {
            Camera = cam;
            Kind = kind;
            FrameIndex = Time.frameCount;
            UniversalTime = Planetarium.fetch != null ? Planetarium.GetUniversalTime() : 0.0;

            View = cam.worldToCameraMatrix;
            Projection = cam.projectionMatrix;
            GpuProjection = GL.GetGPUProjectionMatrix(Projection, true);
            InverseViewProjection = (Projection * View).inverse;

            // Scaled space does not exist in every scene (the main menu builds its own backdrop).
            bool scaled = kind == CameraKind.Scaled && ScaledSpace.Instance != null;
            UnitsToMeters = scaled ? ScaledSpace.ScaleFactor : 1.0;

            // Camera position in local (unscaled) world space, double precision.
            Vector3d camLocal = scaled
                ? ScaledSpace.ScaledToLocalSpace(cam.transform.position)
                : (Vector3d)cam.transform.position;

            MainBody = null;
            MainBinding = null;
            MainBodyCenter = Vector3d.zero;
            CameraAltitude = 0.0;

            var bodies = FlightGlobals.fetch != null ? FlightGlobals.Bodies : null;
            if (bodies != null)
            {
                double best = double.MaxValue;
                for (int i = 0; i < bodies.Count; i++)
                {
                    CelestialBody b = bodies[i];
                    if (b == null) continue;
                    Vector3d rel = b.position - camLocal;
                    double alt = rel.magnitude - b.Radius;
                    if (alt < best)
                    {
                        best = alt;
                        MainBody = b;
                        MainBodyCenter = rel;
                        CameraAltitude = alt;
                    }
                }
                MainBinding = BodyRegistry.Get(MainBody);
            }

            HasSun = false;
            SunDirection = Vector3.up;
            Sun sun = Sun.Instance;
            if (sun != null && sun.sun != null)
            {
                Vector3d toSun = sun.sun.position - camLocal;
                if (toSun.sqrMagnitude > 0.0)
                {
                    SunDirection = (Vector3)toSun.normalized;
                    HasSun = true;
                }
            }
        }
    }
}
