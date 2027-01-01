using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    public static class TrailMoisture
    {
        // Schmidt–Appleman tangent temperature for a kerosene turbine.
        // Pressure is Pa, temperature K and ambient humidity relative to ice.
        public static bool CanCondense(float kelvin, float pressure, float iceHumidity)
        {
            if (pressure < 900 || pressure > 69000 || kelvin > 246 || kelvin < 120) return false;
            float slope = 1004 * pressure * 1.25f / (0.622f * 43e6f * 0.7f);
            if (slope <= 0.056f) return false;
            float ln = Mathf.Log(slope - 0.053f);
            float tangent = 226.69f + 9.43f * ln + 0.72f * ln * ln;
            if (kelvin > tangent) return false;
            float ambient = IcePressure(kelvin) * Mathf.Clamp(iceHumidity, 0, 1.5f);
            float mixed = ambient + slope * (tangent - kelvin);
            return mixed >= WaterPressure(tangent);
        }

        private static float IcePressure(float t) => 611.15f * Mathf.Exp(22.452f * (t - 273.15f) / (t - 0.55f));
        private static float WaterPressure(float t) => 611.21f * Mathf.Exp(17.502f * (t - 273.15f) / (t - 32.19f));
    }

    public sealed class TrailSegments
    {
        public const int WingReserve = 32;
        public const int Capacity = 96 + WingReserve;
        public const int VentReserve = 16;
        public readonly Vector4[] Start = new Vector4[Capacity], End = new Vector4[Capacity], Look = new Vector4[Capacity];
        private readonly float[] distance = new float[Capacity];
        public int Count { get; private set; }
        public Vector3 WingNormal;

        // EngineWind snapshot indices for this view only. Mark a solid
        // port only after its replacement smoke was actually submitted.
        public ulong BoosterPorts;
        public void Clear() { Count = 0; BoosterPorts = 0; }

        public void Add(Vector3 a, Vector3 b, float ra, float rb, float extinction, bool ice, float age, float seed)
            => Insert(a, b, ra, rb, extinction, ice ? 1 : 0, age, seed);

        // Aircraft droplets share depth sorting and occlusion with engine trails.
        // Sheet normals are common to the active aircraft's two lifting surfaces.
        public void AddVapour(Vector3 a, Vector3 b, float ra, float rb, float extinction, bool sheet, float age, float seed)
            => Insert(a, b, ra, rb, extinction, sheet ? 3 : 2, age, seed);

        // Six flattened volumes follow the two leading edges and the roots.
        // Locations are camera-relative kilometres, basis vectors are unit length.
        public void WingSheets(Vector3 center, Vector3 nose, Vector3 right, float halfSpan, float strength)
        {
            if (strength <= 0.002f || halfSpan <= 0) return;
            WingNormal = Vector3.Cross(nose, right).normalized;
            Vector3 up = WingNormal * halfSpan;
            Vector3 along = nose * halfSpan;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector3 outboard = right * (halfSpan * sign);
                Vector3 lead = center + outboard*0.10f + along*0.52f + up*0.11f;
                AddVapour(lead, center + outboard*0.35f - along*0.26f + up*0.20f,
                    0.068f*halfSpan,0.31f*halfSpan,strength*0.95f,true,0,sign*4.1f);
                AddVapour(center + outboard*0.34f + along*0.18f + up*0.065f,
                    center + outboard*0.78f - along*0.34f + up*0.104f,
                    0.18f*halfSpan,0.071f*halfSpan,strength*0.63f,true,0,sign*2.2f);
                AddVapour(lead + along*0.18f, center + outboard*0.17f - along*0.72f + up*0.27f,
                    0.049f*halfSpan,0.20f*halfSpan,strength*0.68f,true,0,sign*1.6f);
            }
        }

        private void Insert(Vector3 a, Vector3 b, float ra, float rb, float extinction, int kind, float age, float seed)
        {
            if (Count >= Capacity || extinction <= 0.001f || ra <= 0 || rb <= 0) return;
            int index = Count++;
            float depth = ((a + b) * 0.5f).sqrMagnitude;
            // Ordered premultiplied composition. Reordering the entire history
            // is unnecessary, only the visible spans are inserted here.
            while (index > 0 && distance[index - 1] < depth)
            {
                distance[index] = distance[index - 1];
                Start[index] = Start[index - 1];
                End[index] = End[index - 1];
                Look[index] = Look[index - 1];
                index--;
            }
            distance[index] = depth;
            Start[index] = new Vector4(a.x, a.y, a.z, ra);
            End[index] = new Vector4(b.x, b.y, b.z, rb);
            Look[index] = new Vector4(extinction, kind, age, seed);
        }
    }

    public static class FlightTrailPass
    {
        public const string ShaderName = "ReAtmo/Environment/FlightTrails";

        public static void Draw(CommandBuffer commands, Material material, PlanetView view, Camera camera, PassSettings settings)
        {
            var segments = view.FlightTrails;
            if (segments == null || segments.Count == 0 || material == null || view.BelowWater) return;
            PlanetPasses.FillCommon(view, camera, settings);
            var block = PlanetPasses.block;
            Matrix4x4 viewRotation = camera.worldToCameraMatrix;
            viewRotation.m03 = viewRotation.m13 = viewRotation.m23 = 0;
            block.SetMatrix(ShaderIds.RT_View, viewRotation);
            block.SetMatrix(ShaderIds.RT_Projection, camera.projectionMatrix);
            block.SetVectorArray(ShaderIds.RT_Start, segments.Start);
            block.SetVectorArray(ShaderIds.RT_End, segments.End);
            block.SetVectorArray(ShaderIds.RT_Look, segments.Look);
            block.SetVector(ShaderIds.RT_WingNormal, segments.WingNormal);
            var sun = view.SunDir.normalized;
            block.SetVector(ShaderIds.RT_Light, sun);
            block.SetVector(ShaderIds.RT_Params, new Vector4(view.CloudBuffer ? 1 : 0,
                view.VolumeWeight, view.UseDepth ? view.UnitsToKm : 0, settings.WorkScale));
            block.SetVector(ShaderIds.RT_Clip, new Vector4(view.TrailNearClipKm,view.TrailFarClipKm,0,0));
            block.SetFloat(ShaderIds.RT_Time, (float)(view.Time % 512));
            commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, segments.Count * 6, 1, block);
        }
    }
}
