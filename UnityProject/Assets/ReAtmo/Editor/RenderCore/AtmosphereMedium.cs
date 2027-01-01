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
        internal static readonly int RW_ChartMix = Shader.PropertyToID("_RW_ChartMix");
        internal static readonly int RV_UpperMix = Shader.PropertyToID("_RV_UpperMix");
        internal static readonly int RV_PageEye = Shader.PropertyToID("_RV_PageEye");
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

        // Resolve Unity property names once, outside the per-camera and per-layer loops.
        internal static readonly int AA_Eye = Shader.PropertyToID("_AA_Eye");
        internal static readonly int AA_Params = Shader.PropertyToID("_AA_Params");
        internal static readonly int AU_Control = Shader.PropertyToID("_AU_Control");
        internal static readonly int AU_Frame = Shader.PropertyToID("_AU_Frame");
        internal static readonly int AU_Phase = Shader.PropertyToID("_AU_Phase");
        internal static readonly int AU_Shell = Shader.PropertyToID("_AU_Shell");
        internal static readonly int Channel = Shader.PropertyToID("_Channel");
        internal static readonly int CityAtlas = Shader.PropertyToID("_CityAtlas");
        internal static readonly int CityBody = Shader.PropertyToID("_CityBody");
        internal static readonly int CityColor = Shader.PropertyToID("_CityColor");
        internal static readonly int CityDistricts = Shader.PropertyToID("_CityDistricts");
        internal static readonly int CityEast = Shader.PropertyToID("_CityEast");
        internal static readonly int CityGrid = Shader.PropertyToID("_CityGrid");
        internal static readonly int CityMode = Shader.PropertyToID("_CityMode");
        internal static readonly int CityNorth = Shader.PropertyToID("_CityNorth");
        internal static readonly int CityPages = Shader.PropertyToID("_CityPages");
        internal static readonly int EmissiveColor = Shader.PropertyToID("_EmissiveColor");
        internal static readonly int EmissiveLightMode = Shader.PropertyToID("_EmissiveLightMode");
        internal static readonly int EmissiveMaxLevel = Shader.PropertyToID("_EmissiveMaxLevel");
        internal static readonly int EmissiveTileAtlas = Shader.PropertyToID("_EmissiveTileAtlas");
        internal static readonly int Face = Shader.PropertyToID("_Face");
        internal static readonly int HasEmissiveVT = Shader.PropertyToID("_HasEmissiveVT");
        internal static readonly int InputMap = Shader.PropertyToID("_InputMap");
        internal static readonly int RA_BlueSky = Shader.PropertyToID("_RA_BlueSky");
        internal static readonly int RA_Masks = Shader.PropertyToID("_RA_Masks");
        internal static readonly int RA_OrbitalDay = Shader.PropertyToID("_RA_OrbitalDay");
        internal static readonly int RA_Reflected = Shader.PropertyToID("_RA_Reflected");
        internal static readonly int RA_Reflector = Shader.PropertyToID("_RA_Reflector");
        internal static readonly int RA_SurfaceLift = Shader.PropertyToID("_RA_SurfaceLift");
        internal static readonly int RB_Axis = Shader.PropertyToID("_RB_Axis");
        internal static readonly int RB_Center = Shader.PropertyToID("_RB_Center");
        internal static readonly int RB_Clip = Shader.PropertyToID("_RB_Clip");
        internal static readonly int RB_Crop = Shader.PropertyToID("_RB_Crop");
        internal static readonly int RB_HasNoise = Shader.PropertyToID("_RB_HasNoise");
        internal static readonly int RB_Heat = Shader.PropertyToID("_RB_Heat");
        internal static readonly int RB_Motion = Shader.PropertyToID("_RB_Motion");
        internal static readonly int RB_Noise = Shader.PropertyToID("_RB_Noise");
        internal static readonly int RB_Params = Shader.PropertyToID("_RB_Params");
        internal static readonly int RB_Pixel = Shader.PropertyToID("_RB_Pixel");
        internal static readonly int RB_Projection = Shader.PropertyToID("_RB_Projection");
        internal static readonly int RB_Tip = Shader.PropertyToID("_RB_Tip");
        internal static readonly int RB_Up = Shader.PropertyToID("_RB_Up");
        internal static readonly int RB_View = Shader.PropertyToID("_RB_View");
        internal static readonly int RB_Work = Shader.PropertyToID("_RB_Work");
        internal static readonly int RC_BankRotation = Shader.PropertyToID("_RC_BankRotation");
        internal static readonly int RC_Foreground = Shader.PropertyToID("_RC_Foreground");
        internal static readonly int RC_IceCells = Shader.PropertyToID("_RC_IceCells");
        internal static readonly int RC_IceClock = Shader.PropertyToID("_RC_IceClock");
        internal static readonly int RC_SurfaceUV = Shader.PropertyToID("_RC_SurfaceUV");
        internal static readonly int RC_ToBody = Shader.PropertyToID("_RC_ToBody");
        internal static readonly int RC_WeatherCache = Shader.PropertyToID("_RC_WeatherCache");
        internal static readonly int RE_Air = Shader.PropertyToID("_RE_Air");
        internal static readonly int RE_Anchor = Shader.PropertyToID("_RE_Anchor");
        internal static readonly int RE_Body = Shader.PropertyToID("_RE_Body");
        internal static readonly int RE_CamMotion = Shader.PropertyToID("_RE_CamMotion");
        internal static readonly int RE_Climate = Shader.PropertyToID("_RE_Climate");
        internal static readonly int RE_Clip = Shader.PropertyToID("_RE_Clip");
        internal static readonly int RE_Drift = Shader.PropertyToID("_RE_Drift");
        internal static readonly int RE_East = Shader.PropertyToID("_RE_East");
        internal static readonly int RE_FogBow = Shader.PropertyToID("_RE_FogBow");
        internal static readonly int RE_HeatBounds = Shader.PropertyToID("_RE_HeatBounds");
        internal static readonly int RE_HeatCount = Shader.PropertyToID("_RE_HeatCount");
        internal static readonly int RE_HeatPoint = Shader.PropertyToID("_RE_HeatPoint");
        internal static readonly int RE_HeatState = Shader.PropertyToID("_RE_HeatState");
        internal static readonly int RE_Ice = Shader.PropertyToID("_RE_Ice");
        internal static readonly int RE_IceFrame = Shader.PropertyToID("_RE_IceFrame");
        internal static readonly int RE_IceMap = Shader.PropertyToID("_RE_IceMap");
        internal static readonly int RE_IceShadows = Shader.PropertyToID("_RE_IceShadows");
        internal static readonly int RE_InlandEast = Shader.PropertyToID("_RE_InlandEast");
        internal static readonly int RE_InlandMask = Shader.PropertyToID("_RE_InlandMask");
        internal static readonly int RE_InlandNorth = Shader.PropertyToID("_RE_InlandNorth");
        internal static readonly int RE_InlandState = Shader.PropertyToID("_RE_InlandState");
        internal static readonly int RE_JetCount = Shader.PropertyToID("_RE_JetCount");
        internal static readonly int RE_JetStart = Shader.PropertyToID("_RE_JetStart");
        internal static readonly int RE_JetVector = Shader.PropertyToID("_RE_JetVector");
        internal static readonly int RE_Lens = Shader.PropertyToID("_RE_Lens");
        internal static readonly int RE_Mirror = Shader.PropertyToID("_RE_Mirror");
        internal static readonly int RE_MoonBow = Shader.PropertyToID("_RE_MoonBow");
        internal static readonly int RE_OceanDaylight = Shader.PropertyToID("_RE_OceanDaylight");
        internal static readonly int RE_OceanSpectrum = Shader.PropertyToID("_RE_OceanSpectrum");
        internal static readonly int RE_Origin = Shader.PropertyToID("_RE_Origin");
        internal static readonly int RE_Patch = Shader.PropertyToID("_RE_Patch");
        internal static readonly int RE_RadiationFog = Shader.PropertyToID("_RE_RadiationFog");
        internal static readonly int RE_Ripples = Shader.PropertyToID("_RE_Ripples");
        internal static readonly int RE_SceneReflection = Shader.PropertyToID("_RE_SceneReflection");
        internal static readonly int RE_Sea = Shader.PropertyToID("_RE_Sea");
        internal static readonly int RE_Season = Shader.PropertyToID("_RE_Season");
        internal static readonly int RE_Snow = Shader.PropertyToID("_RE_Snow");
        internal static readonly int RE_SnowExclusion = Shader.PropertyToID("_RE_SnowExclusion");
        internal static readonly int RE_SnowMap = Shader.PropertyToID("_RE_SnowMap");
        internal static readonly int RE_SpectralOcean = Shader.PropertyToID("_RE_SpectralOcean");
        internal static readonly int RE_SprayVelocity = Shader.PropertyToID("_RE_SprayVelocity");
        internal static readonly int RE_Strike = Shader.PropertyToID("_RE_Strike");
        internal static readonly int RE_Surface = Shader.PropertyToID("_RE_Surface");
        internal static readonly int RE_SurfaceFlow = Shader.PropertyToID("_RE_SurfaceFlow");
        internal static readonly int RE_Swell = Shader.PropertyToID("_RE_Swell");
        internal static readonly int RE_Tornado = Shader.PropertyToID("_RE_Tornado");
        internal static readonly int RE_TornadoMotion = Shader.PropertyToID("_RE_TornadoMotion");
        internal static readonly int RE_TornadoTime = Shader.PropertyToID("_RE_TornadoTime");
        internal static readonly int RE_TrailEast = Shader.PropertyToID("_RE_TrailEast");
        internal static readonly int RE_TrailNorth = Shader.PropertyToID("_RE_TrailNorth");
        internal static readonly int RE_TrailOrigin = Shader.PropertyToID("_RE_TrailOrigin");
        internal static readonly int RE_Wash = Shader.PropertyToID("_RE_Wash");
        internal static readonly int RE_WashTime = Shader.PropertyToID("_RE_WashTime");
        internal static readonly int RE_WaterClearance = Shader.PropertyToID("_RE_WaterClearance");
        internal static readonly int RE_WaterTrail = Shader.PropertyToID("_RE_WaterTrail");
        internal static readonly int RE_Waves = Shader.PropertyToID("_RE_Waves");
        internal static readonly int RE_Weather = Shader.PropertyToID("_RE_Weather");
        internal static readonly int RE_Wind = Shader.PropertyToID("_RE_Wind");
        internal static readonly int RL_Cells = Shader.PropertyToID("_RL_Cells");
        internal static readonly int RL_Curves = Shader.PropertyToID("_RL_Curves");
        internal static readonly int RL_Diffraction = Shader.PropertyToID("_RL_Diffraction");
        internal static readonly int RL_Disc = Shader.PropertyToID("_RL_Disc");
        internal static readonly int RL_DiscInverse = Shader.PropertyToID("_RL_DiscInverse");
        internal static readonly int RL_DiscMap = Shader.PropertyToID("_RL_DiscMap");
        internal static readonly int RL_DistanceKm = Shader.PropertyToID("_RL_DistanceKm");
        internal static readonly int RL_Emission = Shader.PropertyToID("_RL_Emission");
        internal static readonly int RL_FarMask = Shader.PropertyToID("_RL_FarMask");
        internal static readonly int RL_FarTile = Shader.PropertyToID("_RL_FarTile");
        internal static readonly int RL_Fronts = Shader.PropertyToID("_RL_Fronts");
        internal static readonly int RL_Image = Shader.PropertyToID("_RL_Image");
        internal static readonly int RL_Internal = Shader.PropertyToID("_RL_Internal");
        internal static readonly int RL_Lens = Shader.PropertyToID("_RL_Lens");
        internal static readonly int RL_Limbs = Shader.PropertyToID("_RL_Limbs");
        internal static readonly int RL_Perspective = Shader.PropertyToID("_RL_Perspective");
        internal static readonly int RL_Ray = Shader.PropertyToID("_RL_Ray");
        internal static readonly int RL_SensorBloom = Shader.PropertyToID("_RL_SensorBloom");
        internal static readonly int RL_Shaped = Shader.PropertyToID("_RL_Shaped");
        internal static readonly int RL_Source = Shader.PropertyToID("_RL_Source");
        internal static readonly int RL_Stroke = Shader.PropertyToID("_RL_Stroke");
        internal static readonly int RL_Tint = Shader.PropertyToID("_RL_Tint");
        internal static readonly int RL_Transmission = Shader.PropertyToID("_RL_Transmission");
        internal static readonly int RP_Air = Shader.PropertyToID("_RP_Air");
        internal static readonly int RP_Centre = Shader.PropertyToID("_RP_Centre");
        internal static readonly int RP_Edge = Shader.PropertyToID("_RP_Edge");
        internal static readonly int RP_Envelope = Shader.PropertyToID("_RP_Envelope");
        internal static readonly int RP_Fitted = Shader.PropertyToID("_RP_Fitted");
        internal static readonly int RP_Flow = Shader.PropertyToID("_RP_Flow");
        internal static readonly int RP_Frame = Shader.PropertyToID("_RP_Frame");
        internal static readonly int RP_Grid = Shader.PropertyToID("_RP_Grid");
        internal static readonly int RP_Layers = Shader.PropertyToID("_RP_Layers");
        internal static readonly int RP_Lift = Shader.PropertyToID("_RP_Lift");
        internal static readonly int RP_Motion = Shader.PropertyToID("_RP_Motion");
        internal static readonly int RP_Outline = Shader.PropertyToID("_RP_Outline");
        internal static readonly int RP_Radii = Shader.PropertyToID("_RP_Radii");
        internal static readonly int RP_Shape = Shader.PropertyToID("_RP_Shape");
        internal static readonly int RP_Span = Shader.PropertyToID("_RP_Span");
        internal static readonly int RP_Thermal = Shader.PropertyToID("_RP_Thermal");
        internal static readonly int RP_Time = Shader.PropertyToID("_RP_Time");
        internal static readonly int RP_Tone = Shader.PropertyToID("_RP_Tone");
        internal static readonly int RP_Unit = Shader.PropertyToID("_RP_Unit");
        internal static readonly int RP_Wind = Shader.PropertyToID("_RP_Wind");
        internal static readonly int RS_RangeKm = Shader.PropertyToID("_RS_RangeKm");
        internal static readonly int RT_Clip = Shader.PropertyToID("_RT_Clip");
        internal static readonly int RT_End = Shader.PropertyToID("_RT_End");
        internal static readonly int RT_Light = Shader.PropertyToID("_RT_Light");
        internal static readonly int RT_Look = Shader.PropertyToID("_RT_Look");
        internal static readonly int RT_Params = Shader.PropertyToID("_RT_Params");
        internal static readonly int RT_Projection = Shader.PropertyToID("_RT_Projection");
        internal static readonly int RT_Start = Shader.PropertyToID("_RT_Start");
        internal static readonly int RT_Time = Shader.PropertyToID("_RT_Time");
        internal static readonly int RT_View = Shader.PropertyToID("_RT_View");
        internal static readonly int RT_WingNormal = Shader.PropertyToID("_RT_WingNormal");
        internal static readonly int RV_AircraftA = Shader.PropertyToID("_RV_AircraftA");
        internal static readonly int RV_AircraftB = Shader.PropertyToID("_RV_AircraftB");
        internal static readonly int RV_AircraftBounds = Shader.PropertyToID("_RV_AircraftBounds");
        internal static readonly int RV_AircraftCount = Shader.PropertyToID("_RV_AircraftCount");
        internal static readonly int RV_BowFlow = Shader.PropertyToID("_RV_BowFlow");
        internal static readonly int RV_BowTip = Shader.PropertyToID("_RV_BowTip");
        internal static readonly int RV_CameraDelta = Shader.PropertyToID("_RV_CameraDelta");
        internal static readonly int RV_CloudBufferSize = Shader.PropertyToID("_RV_CloudBufferSize");
        internal static readonly int RV_Crown = Shader.PropertyToID("_RV_Crown");
        internal static readonly int RV_East = Shader.PropertyToID("_RV_East");
        internal static readonly int RV_Front = Shader.PropertyToID("_RV_Front");
        internal static readonly int RV_Grid = Shader.PropertyToID("_RV_Grid");
        internal static readonly int RV_LastLight = Shader.PropertyToID("_RV_LastLight");
        internal static readonly int RV_LastMoments = Shader.PropertyToID("_RV_LastMoments");
        internal static readonly int RV_LayerSide = Shader.PropertyToID("_RV_LayerSide");
        internal static readonly int RV_Morphology = Shader.PropertyToID("_RV_Morphology");
        internal static readonly int RV_MountainClouds = Shader.PropertyToID("_RV_MountainClouds");
        internal static readonly int RV_NativeDeck = Shader.PropertyToID("_RV_NativeDeck");
        internal static readonly int RV_NativeSize = Shader.PropertyToID("_RV_NativeSize");
        internal static readonly int RV_North = Shader.PropertyToID("_RV_North");
        internal static readonly int RV_Page = Shader.PropertyToID("_RV_Page");
        internal static readonly int RV_ParcelRotation = Shader.PropertyToID("_RV_ParcelRotation");
        internal static readonly int RV_Previous = Shader.PropertyToID("_RV_Previous");
        internal static readonly int RV_Regime = Shader.PropertyToID("_RV_Regime");
        internal static readonly int RV_Relief = Shader.PropertyToID("_RV_Relief");
        internal static readonly int RV_ShaftResolution = Shader.PropertyToID("_RV_ShaftResolution");
        internal static readonly int RV_Shocks = Shader.PropertyToID("_RV_Shocks");
        internal static readonly int RV_SkyFrame = Shader.PropertyToID("_RV_SkyFrame");
        internal static readonly int RV_PolarIce = Shader.PropertyToID("_RV_PolarIce");
        internal static readonly int RV_SkyIce = Shader.PropertyToID("_RV_SkyIce");
        internal static readonly int RV_Adaptive = Shader.PropertyToID("_RV_Adaptive");
        internal static readonly int RV_Step = Shader.PropertyToID("_RV_Step");
        internal static readonly int RV_Storm = Shader.PropertyToID("_RV_Storm");
        internal static readonly int RV_Stream = Shader.PropertyToID("_RV_Stream");
        internal static readonly int RV_Temporal = Shader.PropertyToID("_RV_Temporal");
        internal static readonly int RV_Terrain = Shader.PropertyToID("_RV_Terrain");
        internal static readonly int RV_TerrainLift = Shader.PropertyToID("_RV_TerrainLift");
        internal static readonly int RV_TerrainShadows = Shader.PropertyToID("_RV_TerrainShadows");
        internal static readonly int RV_Tile = Shader.PropertyToID("_RV_Tile");
        internal static readonly int RV_TileActive = Shader.PropertyToID("_RV_TileActive");
        internal static readonly int RV_TileFrame = Shader.PropertyToID("_RV_TileFrame");
        internal static readonly int RV_Upper = Shader.PropertyToID("_RV_Upper");
        internal static readonly int RV_UpperCoverage = Shader.PropertyToID("_RV_UpperCoverage");
        internal static readonly int RV_UpperFrame = Shader.PropertyToID("_RV_UpperFrame");
        internal static readonly int RV_WakeBounds = Shader.PropertyToID("_RV_WakeBounds");
        internal static readonly int RV_WakeCount = Shader.PropertyToID("_RV_WakeCount");
        internal static readonly int RV_WakeMotion = Shader.PropertyToID("_RV_WakeMotion");
        internal static readonly int RV_WakeNodes = Shader.PropertyToID("_RV_WakeNodes");
        internal static readonly int RV_WallData = Shader.PropertyToID("_RV_WallData");
        internal static readonly int RV_Walls = Shader.PropertyToID("_RV_Walls");
        internal static readonly int RV_Weight = Shader.PropertyToID("_RV_Weight");
        internal static readonly int RW_Advection = Shader.PropertyToID("_RW_Advection");
        internal static readonly int RW_AirA = Shader.PropertyToID("_RW_AirA");
        internal static readonly int RW_AirB = Shader.PropertyToID("_RW_AirB");
        internal static readonly int RW_Bake = Shader.PropertyToID("_RW_Bake");
        internal static readonly int RW_BakeEast = Shader.PropertyToID("_RW_BakeEast");
        internal static readonly int RW_BakeNorth = Shader.PropertyToID("_RW_BakeNorth");
        internal static readonly int RW_Centre = Shader.PropertyToID("_RW_Centre");
        internal static readonly int RW_CycloneCount = Shader.PropertyToID("_RW_CycloneCount");
        internal static readonly int RW_CycloneData = Shader.PropertyToID("_RW_CycloneData");
        internal static readonly int RW_Cyclones = Shader.PropertyToID("_RW_Cyclones");
        internal static readonly int RW_East = Shader.PropertyToID("_RW_East");
        internal static readonly int RW_Events = Shader.PropertyToID("_RW_Events");
        internal static readonly int RW_Flow = Shader.PropertyToID("_RW_Flow");
        internal static readonly int RW_HasSettled = Shader.PropertyToID("_RW_HasSettled");
        internal static readonly int RW_HeightX = Shader.PropertyToID("_RW_HeightX");
        internal static readonly int RW_HeightY = Shader.PropertyToID("_RW_HeightY");
        internal static readonly int RW_Map = Shader.PropertyToID("_RW_Map");
        internal static readonly int RW_North = Shader.PropertyToID("_RW_North");
        internal static readonly int RW_Parameters = Shader.PropertyToID("_RW_Parameters");
        internal static readonly int RW_Previous = Shader.PropertyToID("_RW_Previous");
        internal static readonly int RW_PreviousEast = Shader.PropertyToID("_RW_PreviousEast");
        internal static readonly int RW_PreviousNorth = Shader.PropertyToID("_RW_PreviousNorth");
        internal static readonly int RW_Season = Shader.PropertyToID("_RW_Season");
        internal static readonly int RW_Settled = Shader.PropertyToID("_RW_Settled");
        internal static readonly int RW_SnowGlobe = Shader.PropertyToID("_RW_SnowGlobe");
        internal static readonly int RW_Suspension = Shader.PropertyToID("_RW_Suspension");
        internal static readonly int RW_Thermal = Shader.PropertyToID("_RW_Thermal");
        internal static readonly int RW_ToLayer = Shader.PropertyToID("_RW_ToLayer");
        internal static readonly int RW_Wind = Shader.PropertyToID("_RW_Wind");
        internal static readonly int RY_Anchor = Shader.PropertyToID("_RY_Anchor");
        internal static readonly int RY_Axis = Shader.PropertyToID("_RY_Axis");
        internal static readonly int RY_Field = Shader.PropertyToID("_RY_Field");
        internal static readonly int RY_Sun = Shader.PropertyToID("_RY_Sun");
        internal static readonly int RY_Up = Shader.PropertyToID("_RY_Up");
        internal static readonly int RY_Wind = Shader.PropertyToID("_RY_Wind");
        internal static readonly int VTPageTable = Shader.PropertyToID("_VTPageTable");
        internal static readonly int VTTileBorder = Shader.PropertyToID("_VTTileBorder");
        internal static readonly int VTTileSize = Shader.PropertyToID("_VTTileSize");
    }
}
