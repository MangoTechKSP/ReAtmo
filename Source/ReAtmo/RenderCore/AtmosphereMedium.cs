using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Everything in RenderCore depends on Unity only, never on the game. That keeps the rendering code
    // testable outside the game (the Unity project renders test images with exactly these classes).
    // The Unity 2019 editor compiles this folder too, so it stays within C# 7.3.

    /// <summary>Physical description of one body's atmosphere. Lengths in kilometres, coefficients per kilometre.</summary>
    public sealed class AtmosphereMedium
    {
        public float GroundRadius;
        public float Height;

        public Vector3 RayleighScattering;
        public float RayleighScaleHeight = 1f;

        public Vector3 MieScattering;
        public Vector3 MieExtinction;
        public float MieScaleHeight = 1f;
        public float MieAnisotropy = 0.8f;
        public float LimbHaze;
        public float SkyGain = 1f, HdrSkyGain = 1f;
        public float HdrDaylightGain = 1f;
        public float OceanDaylight;
        public float HighSurfaceGain = 1f;

        // Calibrate dark terrain in flight, across the local/scaled camera
        // handoff. A fraction of radius keeps the same framing on resized RSS.
        public float SurfaceLift(float eyeRadius)
        {
            if (GroundRadius<=0 || HighSurfaceGain<=1f) return 0;
            float height = (eyeRadius-GroundRadius)/GroundRadius;
            float climb = Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.00085f,0.0036f,height));
            float orbit = Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.018f,0.055f,height));
            return (HighSurfaceGain-1f)*climb*(1-orbit);
        }

        // Calibrate in-scattered daylight and cloud emission together, upstream
        // of external post-processing. The ground and vessel keep their exposure.
        public float DaylightGain(Vector3 eye, Vector3 sun)
        {
            if (HdrDaylightGain==1f || GroundRadius<=0) return 1f;
            float radius=eye.magnitude;
            if (!(radius>0)) return 1f;
            float solar=Vector3.Dot(eye,sun)/radius;
            float day=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0f,0.24f,solar));
            float height=(radius-GroundRadius)/GroundRadius;
            float local=1f-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.003f,0.012f,height));
            return 1f+(HdrDaylightGain-1f)*day*local;
        }

        /// <summary>Absorbing layer (ozone on Earth): peak absorption, centre altitude and half width of a tent profile.</summary>
        public Vector3 Absorption;
        public float AbsorptionCenter;
        public float AbsorptionHalfWidth = 1f;

        public Vector3 GroundAlbedo = new Vector3(0.3f, 0.3f, 0.3f);

        /// <summary>True for a body without air; only the geometry (radius) is meaningful then.</summary>
        public bool IsVacuum;

        public float TopRadius { get { return GroundRadius + Height; } }

        public static AtmosphereMedium Vacuum(float radiusKm)
        {
            return new AtmosphereMedium { GroundRadius = radiusKm, Height = radiusKm * 0.01f, IsVacuum = true };
        }

        public void Apply(MaterialPropertyBlock block, float unitsToKm)
        {
            block.SetVector(ShaderIds.Radii, new Vector4(GroundRadius, TopRadius, Height, unitsToKm));
            block.SetVector(ShaderIds.Rayleigh, Pack(RayleighScattering, 1f / Mathf.Max(RayleighScaleHeight, 1e-4f)));
            block.SetVector(ShaderIds.MieScat, Pack(MieScattering, 1f / Mathf.Max(MieScaleHeight, 1e-4f)));
            block.SetVector(ShaderIds.MieExt, Pack(MieExtinction, MieAnisotropy));
            block.SetVector(ShaderIds.Absorb, Pack(Absorption, 0f));
            block.SetVector(ShaderIds.AbsorbShape, new Vector4(AbsorptionCenter, 1f / Mathf.Max(AbsorptionHalfWidth, 1e-4f), 0f, 0f));
            block.SetVector(ShaderIds.Ground, Pack(GroundAlbedo, LimbHaze));
        }

        private static Vector4 Pack(Vector3 v, float w) { return new Vector4(v.x, v.y, v.z, w); }
    }

    /// <summary>Shader property ids shared by the passes.</summary>
    public static class ShaderIds
    {
        public static readonly int Radii = Shader.PropertyToID("_RA_Radii");
        public static readonly int Rayleigh = Shader.PropertyToID("_RA_Rayleigh");
        public static readonly int MieScat = Shader.PropertyToID("_RA_MieScat");
        public static readonly int MieExt = Shader.PropertyToID("_RA_MieExt");
        public static readonly int Absorb = Shader.PropertyToID("_RA_Absorb");
        public static readonly int AbsorbShape = Shader.PropertyToID("_RA_AbsorbShape");
        public static readonly int Ground = Shader.PropertyToID("_RA_Ground");
        public static readonly int LutSize = Shader.PropertyToID("_RA_LutSize");
        public static readonly int TransLut = Shader.PropertyToID("_RA_TransLut");
        public static readonly int MsLut = Shader.PropertyToID("_RA_MsLut");

        public static readonly int InvProj = Shader.PropertyToID("_RA_InvProj");
        public static readonly int CamToWorld = Shader.PropertyToID("_RA_CamToWorld");
        public static readonly int Flip = Shader.PropertyToID("_RA_Flip");
        public static readonly int IcePillars = Shader.PropertyToID("_RA_IcePillars");
        public static readonly int CamPos = Shader.PropertyToID("_RA_CamPos");
        public static readonly int SunDir = Shader.PropertyToID("_RA_SunDir");
        public static readonly int Sun = Shader.PropertyToID("_RA_Sun");
        public static readonly int Flags = Shader.PropertyToID("_RA_Flags");
        public static readonly int March = Shader.PropertyToID("_RA_March");
        internal static readonly int MaskCount = Shader.PropertyToID("_RA_MaskCount");
        internal static readonly int AtmosphereFrame = Shader.PropertyToID("_RA_AtmosphereFrame");
        internal static readonly int SkyExposure = Shader.PropertyToID("_RA_SkyExposure");
        internal static readonly int IceHalo = Shader.PropertyToID("_RA_IceHalo");
        internal static readonly int DropletOptics = Shader.PropertyToID("_RA_DropletOptics");
        public static readonly int SceneCopy = Shader.PropertyToID("_RA_SceneCopy");

        public static readonly int CloudShell = Shader.PropertyToID("_RC_Shell");
        public static readonly int CloudNoise = Shader.PropertyToID("_RC_Noise");
        public static readonly int CloudShape = Shader.PropertyToID("_RC_Shape");
        public static readonly int CloudColor = Shader.PropertyToID("_RC_Color");
        public static readonly int CloudMap = Shader.PropertyToID("_RC_Map");
        public static readonly int CloudMapChannel = Shader.PropertyToID("_RC_MapChannel");
        public static readonly int CloudWorldToLayer = Shader.PropertyToID("_RC_WorldToLayer");
        public static readonly int CloudCoverageMap = Shader.PropertyToID("_RC_CoverageMap");
        internal static readonly int CloudJets = Shader.PropertyToID("_RC_Jets");
        internal static readonly int CloudEarthLayerHeight = Shader.PropertyToID("_RC_EarthLayerHeight");
        internal static readonly int CloudClimate = Shader.PropertyToID("_RC_Climate");
        internal static readonly int CloudWeatherSize = Shader.PropertyToID("_RC_WeatherSize");
        internal static readonly int CloudWeight = Shader.PropertyToID("_RC_Weight");

        public static readonly int VolShell = Shader.PropertyToID("_RV_Shell");
        public static readonly int VolNoise = Shader.PropertyToID("_RV_Noise");
        public static readonly int VolMarch = Shader.PropertyToID("_RV_March");
        public static readonly int VolLight = Shader.PropertyToID("_RV_Light");
        public static readonly int VolOffset = Shader.PropertyToID("_RV_Offset");
        public static readonly int VolTint = Shader.PropertyToID("_RV_Tint");
        public static readonly int VolCovSize = Shader.PropertyToID("_RV_CovSize");
        public static readonly int VolWorldToLayer = Shader.PropertyToID("_RV_WorldToLayer");
        public static readonly int VolCoverageMap = Shader.PropertyToID("_RV_CoverageMap");
        public static readonly int VolShapeTex = Shader.PropertyToID("_RV_ShapeTex");
        public static readonly int VolDetailTex = Shader.PropertyToID("_RV_DetailTex");
        public static readonly int VolBuffer0 = Shader.PropertyToID("_RV_Buffer0");
        public static readonly int VolBuffer1 = Shader.PropertyToID("_RV_Buffer1");
        public static readonly int VolEnable = Shader.PropertyToID("_RV_Enable");
        public static readonly int VolSlice = Shader.PropertyToID("_RV_Slice");

        public static readonly int StarDir = Shader.PropertyToID("_RS_Dir");
        public static readonly int StarScreen = Shader.PropertyToID("_RS_Screen");
        public static readonly int StarNdc = Shader.PropertyToID("_RS_Ndc");
        public static readonly int StarColor = Shader.PropertyToID("_RS_Color");
        public static readonly int StarGlow = Shader.PropertyToID("_RS_Glow");
        public static readonly int StarSpikes = Shader.PropertyToID("_RS_Spikes");
        public static readonly int StarGhosts = Shader.PropertyToID("_RS_Ghosts");
        public static readonly int StarExtra = Shader.PropertyToID("_RS_Extra");
        public static readonly int StarAtmo = Shader.PropertyToID("_RS_Atmo");
        public static readonly int StarCloudVis = Shader.PropertyToID("_RS_CloudVis");
    }
}
