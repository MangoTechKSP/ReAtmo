using System.Collections.Generic;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Only borrowed references. Mirage owns both textures and can rebind the
    // indirection directory or evict pages independently of the cloud pass.
    public struct CityLighting
    {
        public Texture Pages, Atlas, Districts;
        public Vector4 Grid, Tint;
        public Vector3 East, North;
        public float DistrictGain;
        public const int Pixels = 128;
        public const float WidthKm = 32f;

        public bool SetMirage(Material mat)
        {
            if (mat == null || !mat.HasProperty(ShaderIds.HasEmissiveVT) ||
                !mat.HasProperty(ShaderIds.EmissiveLightMode) || !mat.HasProperty(ShaderIds.EmissiveColor) ||
                !mat.HasProperty(ShaderIds.VTPageTable) || !mat.HasProperty(ShaderIds.EmissiveTileAtlas) ||
                mat.GetFloat(ShaderIds.HasEmissiveVT) < 0.5f || mat.GetFloat(ShaderIds.EmissiveLightMode) >= 0) return false;
            var pages = mat.GetTexture(ShaderIds.VTPageTable) as Texture2D;
            var atlas = mat.GetTexture(ShaderIds.EmissiveTileAtlas);
            if (pages == null || atlas == null || pages.format != TextureFormat.RGBA32 ||
                atlas.width != atlas.height || atlas.width < 64) return false;
            int side = pages.width / 6;
            if (side < 1 || side > 128 || (side & (side-1)) != 0 ||
                pages.width != 6*side || pages.height != 2*side-1) return false;
            float tile = mat.GetFloat(ShaderIds.VTTileSize), border = mat.GetFloat(ShaderIds.VTTileBorder);
            if (!(tile >= 16 && border >= 0 && tile + 2 * border <= atlas.width)) return false;
            float level = Mathf.Clamp(mat.GetFloat(ShaderIds.EmissiveMaxLevel),0,Mathf.Round(Mathf.Log(side,2)));
            Color color = mat.GetColor(ShaderIds.EmissiveColor);
            if (color.maxColorComponent <= 0) return false;
            Pages = pages;
            Atlas = atlas;
            Grid = new Vector4(tile,border,1f/atlas.width,side);
            Tint = new Vector4(color.r,color.g,color.b,level);
            return true;
        }

        internal void Bind(MaterialPropertyBlock block, Matrix4x4 worldToBody)
        {
            bool vt = Pages != null && Atlas != null;
            float gain = Districts != null ? DistrictGain : 0;
            if (!vt && gain <= 0) return; // FillCommon clears the property block.
            block.SetMatrix(ShaderIds.CityBody,worldToBody);
            block.SetVector(ShaderIds.CityMode,new Vector4(vt ? 1 : 0,gain,1/WidthKm,Pixels/WidthKm));
            if (vt)
            {
                block.SetTexture(ShaderIds.CityPages,Pages);
                block.SetTexture(ShaderIds.CityAtlas,Atlas);
                block.SetVector(ShaderIds.CityGrid,Grid);
                block.SetVector(ShaderIds.CityColor,Tint);
            }
            if (gain > 0)
            {
                block.SetTexture(ShaderIds.CityDistricts,Districts);
                block.SetVector(ShaderIds.CityEast,East);
                block.SetVector(ShaderIds.CityNorth,North);
            }
        }

        // Energy per area rather than raw counts. Keep road lamps and lit
        // buildings separate so each can follow its own switch and colour.
        public static bool AddDistrict(Color32[] pixels, float xKm, float yKm, float sizeKm,
            int lamps, int buildings)
        {
            if (sizeKm <= 0 || (lamps <= 0 && buildings <= 0)) return false;
            float scale = Pixels/WidthKm;
            float sigma = Mathf.Sqrt(0.36f + 0.28f*sizeKm*sizeKm);
            float x = (Pixels-1)*0.5f + xKm*scale, y = (Pixels-1)*0.5f + yKm*scale;
            float range = 3*sigma*scale;
            int x0 = Mathf.Max(0,Mathf.CeilToInt(x-range)), x1 = Mathf.Min(Pixels-1,Mathf.FloorToInt(x+range));
            int y0 = Mathf.Max(0,Mathf.CeilToInt(y-range)), y1 = Mathf.Min(Pixels-1,Mathf.FloorToInt(y+range));
            if (x0>x1 || y0>y1) return false;
            float k = 0.5f/(sigma*sigma*scale*scale);
            float norm = 255f/(2*Mathf.PI*sigma*sigma);
            float road = Mathf.Max(0,lamps)*norm/120f;
            float windows = Mathf.Max(0,buildings)*norm/320f;
            for (int j=y0;j<=y1;j++)
            for (int i=x0;i<=x1;i++)
            {
                float falloff = Mathf.Exp(-k*((j-y)*(j-y)+(i-x)*(i-x)));
                int index = j*Pixels+i;
                Color32 c = pixels[index];
                c.r = (byte)Mathf.Min(255,c.r+Mathf.RoundToInt(road*falloff));
                c.g = (byte)Mathf.Min(255,c.g+Mathf.RoundToInt(windows*falloff));
                pixels[index]=c;
            }
            return true;
        }
    }

    // Values shared by the live effect, the on-ground preview and offline tests.
    // Heights and dimensions remain in the same units as the rest of PlanetView.
    public sealed class EntryLook
    {
        public bool Enabled=true, Glow=true, Bow=true, Plasma=true, Fill=true, Sparks=true, Geometry=true, Wings=true;
        public bool LongTrail=true, KeepStock=false;
        public int Quality=1, Palette=0;
        public float Threshold=680f, Heat=0.84f, Intensity=1f, Trail=90f, Near=1f;
        public float Bulb=1.35f, Taper=1f, Width=1f, Spread=1f, Speed=1f, Breakup=0.4f;
        public float SparkThresholdK=1250f;
        public float FillLight=0.68f, SparkRate=1f, SparkSpeed=1f, Gap=1f, Curve=1f;
        public float Rim=1f, Drift=1f, Wrap=1f, FarGlow=1f;
        public EntryLook Copy() => (EntryLook)MemberwiseClone();
    }

    // Keep the current transform, including any hinge or sweep animation.
    public struct EntrySurface
    {
        public MeshFilter Filter;
        public MeshRenderer Renderer;
        public int Submesh;
        public bool Wing;
        public EntrySurface(MeshFilter filter, int submesh, bool wing)
        {
            Filter = filter;
            Renderer = filter.GetComponent<MeshRenderer>();
            Submesh = submesh;
            Wing = wing;
        }
    }

    public struct BlastView
    {
        public const int Capacity = 6;
        // Camera-relative kilometres, seconds, unit vectors, relative gravity,
        // radius in km, air density ratio, fuel fraction, noise seed and age fraction.
        public Vector4 Center, Axis, Up, Parameters, Motion;
    }

    /// <summary>A cloud shell centred at one altitude, including the finite native ice deck.</summary>
    public sealed class FlatCloudLayer
    {
        public string Name;
        public float AltitudeKm = 5f;
        public float ThicknessKm = 1f;

        // Match the ice interval in VisibleShell. Other proxies only intersect
        // their centre sphere, even when thickness is used for shading.
        internal float ShellHalfDepthKm => NativeAtlas && Cirrus ? 0.5f * Mathf.Max(ThicknessKm, 0.01f) : 0f;
        internal float OuterRadiusKm(float groundRadiusKm) => groundRadiusKm + AltitudeKm + ShellHalfDepthKm;

        /// <summary>Fraction of the sky that has cloud, 0..1.</summary>
        public float Coverage = 0.5f;
        public float Opacity = 1f;
        public Color Tint = Color.white;

        /// <summary>Size of the large weather patterns and of the small billows, as cycles per planet radius.</summary>
        public float BaseFrequency = 3.2f;
        public float DetailFrequency = 42f;
        public float Warp = 0.7f;
        public float Seed;
        public float Bands = 1f;
        public float Jets;
        public float Erosion = 0.55f;

        public float ShadowStrength = 0.6f;

        /// <summary>Eastward drift in metres per second, and how fast the pattern itself changes (1 = default).</summary>
        public float WindSpeed = 8f;
        public float Evolution = 1f;

        /// <summary>Optional coverage map (equirectangular). Null means the coverage is generated.</summary>
        public Texture CoverageMap;
        // Borrowed from the scaled renderer. A missing or unloaded map must
        // exclude this layer from both the colour and shadow lists.
        public bool RequiresScaledMap;
        public bool HasCoverage => !RequiresScaledMap || CoverageMap != null;
        public Matrix4x4 ScaledMapFrame = Matrix4x4.identity;
        internal RenderTexture BakedWeather;
        internal double BakedWeatherTime;
        internal WeatherInterval Forecast;
        public Vector4 MapChannel = new Vector4(1f, 0f, 0f, 0f);
        public float MapLongitudeOffset;
        public float MapGain = 1f;

        // Weather maps store coverage and convective development separately.
        public bool WeatherTypes, Cirrus, AnnualWeather, SurfaceClimate;
        // Native RG atlases carry the low and ice decks together. Imported
        // weather charts retain their coverage/development convention.
        public bool NativeAtlas;
        public double YearSeconds = EarthWeather.Year;
        public double YearPhase(double time)
        {
            double phase = time % YearSeconds / YearSeconds;
            return phase < 0 ? phase + 1 : phase;
        }
        public double ForecastTime(double time) => NativeAtlas ? YearPhase(time) * EarthWeather.Year : time;

        // The stock layer already rotates. Earth's high banks travel
        // independently of its fixed geographic wind and weather textures.
        internal Vector4 BankRotation(double time)
        {
            if (!AnnualWeather || !WindField.Enabled || ShellRadiusM<=0)
                return new Vector4(1,0,0,0);
            double turns = System.Math.Round(YearSeconds*WindSpeed/(2*System.Math.PI*ShellRadiusM));
            double angle = -2*System.Math.PI*((turns*YearPhase(time))%1);
            return new Vector4((float)System.Math.Cos(angle),(float)System.Math.Sin(angle),0,0);
        }

        public Matrix4x4 Drift(double time)
        {
            if (AnnualWeather) return Matrix4x4.identity;
            if (!NativeAtlas) return WindField.Rotation(time, ShellRadiusM, WindSpeed);
            if (!WindField.Enabled || WindSpeed == 0) return Matrix4x4.identity;
            // Close the trajectory at the orbital seam. Round to a whole
            // number of turns, keeping the wind close to its configured speed.
            double turns = System.Math.Round(YearSeconds * WindSpeed / (2 * System.Math.PI * ShellRadiusM));
            double phase = YearPhase(time);
            double angle = turns * phase + 0.006 * System.Math.Sin(phase * 26 * System.Math.PI);
            return Matrix4x4.Rotate(Quaternion.AngleAxis((float)(-360 * (angle % 1)), Vector3.up));
        }
        public bool VolumeProxy;
        public float ShellRadiusM;
        public Texture SurfaceColor;
        // (longitude scale, offset, latitude scale, offset), angles in turns.
        public Vector4 SurfaceUV = new Vector4(1, 0.5f, 1, 0.5f);
    }

    /// <summary>
    /// One planet as seen by one camera in one frame, in the form the passes need: everything relative to the
    /// planet centre, in kilometres, whatever units and scale the camera itself works in.
    /// </summary>
    public sealed class PlanetView
    {
        public string Name;

        /// <summary>Camera position relative to the planet centre, kilometres, world orientation.</summary>
        public Vector3 CameraPosKm;
        public int JetCount;
        public const int HeatCapacity = 8;
        public int JetHeatCount;
        public Vector4 JetHeatBounds;
        public readonly Vector4[] JetHeatPoint = new Vector4[HeatCapacity], JetHeatState = new Vector4[HeatCapacity];

        public void AddJetHeat(Vector3 center, float radius, float heat, float steam)
        {
            if (JetHeatCount >= HeatCapacity) return;
            // Test one conservative sphere before looping over impacts per pixel.
            if (JetHeatCount == 0) JetHeatBounds = new Vector4(center.x, center.y, center.z, radius*radius);
            else
            {
                float span = (center - (Vector3)JetHeatBounds).magnitude + radius;
                JetHeatBounds.w = Mathf.Max(JetHeatBounds.w, span*span);
            }
            JetHeatPoint[JetHeatCount] = new Vector4(center.x, center.y, center.z, radius);
            JetHeatState[JetHeatCount++] = new Vector4(heat, 0, 0, 0);
            if (steam < 0.015f || center.sqrMagnitude > 240*240) return;
            // Reuse the matching dust emitter when enabled. Negative w marks
            // steam; x allows dry ground to retain that emitter's original dust.
            int index = WashCount;
            for (int i = 0; i < WashCount; i++)
                if (WashCenter[i].w > 0 && SprayVelocity[i].w == 0 &&
                    ((Vector3)WashCenter[i] - center).sqrMagnitude < radius*radius*0.25f)
                { index = i; break; }
            if (index >= WashCenter.Length) return;
            bool dust = index < WashCount;
            if (!dust) WashCenter[WashCount++] = new Vector4(center.x, center.y, center.z, steam);
            SprayVelocity[index] = new Vector4(dust ? 1 : 0, steam, 0, -radius);
        }

        public int WashCount;
        public readonly Vector4[] WashCenter=new Vector4[4];
        public readonly Vector4[] SprayVelocity=new Vector4[4];
        // Paired bow sheets, or the two outer ridges of an aircraft pressure
        // footprint. Centres are camera relative in metres, not planet space.
        public void AddSpray(Vector3 centre, Vector3 forward, Vector3 up, float radius, float strength, bool ship, float gravity)
        {
            if (centre.sqrMagnitude>180*180 || strength<0.14f || WashCount>WashCenter.Length-2) return;
            Vector3 lateral=Vector3.Cross(up,forward).normalized;
            for(int side=-1;side<=1;side+=2)
            {
                Vector3 p=centre+lateral*(side*radius*(ship?0.59f:0.81f));
                Vector3 v=(side*lateral*(ship?5f:8f)-forward*(ship?6f:2f))*strength;
                SprayVelocity[WashCount]=new Vector4(v.x,v.y,v.z,Mathf.Max(0.1f,gravity));
                WashCenter[WashCount++]=new Vector4(p.x,p.y,p.z,-strength*(ship?1f:0.67f));
            }
        }
        public readonly Vector4[] JetStart=new Vector4[4], JetVector=new Vector4[4];
        /// <summary>Unit vector from the planet towards its sun, world orientation.</summary>
        public Vector3 SunDir = Vector3.up;
        public Color SunColor = Color.white;
        public float SunDiscRadius = 0.00465f;
        internal float GloryFallbackDiscRadius = 0f;
        public Vector4 ReflectorDirection, ReflectedLight;

        public float RadiusKm;
        /// <summary>Kilometres per world unit of the camera; converts depth-buffer distances.</summary>
        public float UnitsToKm = 0.001f;

        /// <summary>Rotation from world orientation to the planet's own frame (y = spin axis).</summary>
        public CityLighting Cities;
        public Matrix4x4 WorldToBody = Matrix4x4.identity;
        // Maps a non-spherical backdrop mesh into the physical planet frame.
        public Matrix4x4 AtmosphereFrame = Matrix4x4.identity;

        /// <summary>Read the camera depth texture to find scene geometry.</summary>
        public bool UseDepth;
        /// <summary>The scaled terrain shader writes the displaced surface to the depth buffer.</summary>
        public bool UseMeshSurface;
        /// <summary>Only accept scaled terrain in front of the sea-level sphere.</summary>
        public bool UseScaledTerrainDepth;
        public bool RestoreMenuDaylight;
        /// <summary>Map or tracking station. A scaled camera can also serve ordinary flight.</summary>
        public bool MapView;
        public bool FlightView;

        // Use planet-relative altitude on both flight cameras. Earth's ramp
        // exactly complements DaylightGain's falloff, including resized RSS.
        // Kerbin has a much deeper atmosphere relative to its radius.
        public float OrbitalLightWeight()
        {
            if (!FlightView || MapView || RestoreMenuDaylight || RadiusKm<=0) return 0;
            float height=(CameraPosKm.magnitude-RadiusKm)/RadiusKm;
            if (Name=="Earth") return Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.003f,0.012f,height));
            if (Name=="Kerbin") return Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.04f,0.115f,height));
            return 0;
        }

        // These cameras composite air and flat shells into an HDR target even
        // when no flight post-processing is active. Keep the ground, UI and
        // unrelated effects at their original scene exposure.
        internal const float MapRadianceGain = 5.6f;
        // ScaledSpace often provides no usable depth for opaque bodies.
        public readonly Vector4[] Foreground = new Vector4[8];
        public int ForegroundCount;
        public void AddOccluder(Vector3 toBody, float radius)
        {
            float distance = toBody.magnitude, target = CameraPosKm.magnitude;
            if (distance <= radius || distance >= target) return;
            float outer = OuterRadiusKm;
            if (target <= outer) return;
            AddOccluder(toBody / distance, Mathf.Clamp01(radius / distance),
                -CameraPosKm / target, Mathf.Clamp01(outer / target));
        }

        internal void AddOccluder(Vector3 dir, float r, Vector3 targetDirection, float t)
        {
            if (Vector3.Dot(dir,targetDirection) < Mathf.Sqrt((1-r*r)*(1-t*t))-r*t-1e-6f) return;
            int slot=ForegroundCount;
            if(slot==Foreground.Length)
            {
                slot=0;
                for(int i=1;i<Foreground.Length;i++) if(Foreground[i].w<Foreground[slot].w) slot=i;
                if(r*r<=Foreground[slot].w) return;
            }
            else ForegroundCount++;
            Foreground[slot]=new Vector4(dir.x,dir.y,dir.z,r*r);
        }
        /// <summary>Also treat pixels with no geometry (sky, scaled planet). False only on the near camera of a split pair.</summary>
        public bool ApplyBackground = true;

        /// <summary>Seconds; drives cloud drift so clouds follow game time.</summary>
        public double Time;

        public AtmosphereMedium Medium;
        private AtmosphereMedium vacuum;
        internal AtmosphereMedium RenderMedium
        {
            get
            {
                if (Medium != null) return Medium;
                if (vacuum == null || vacuum.GroundRadius != RadiusKm)
                    vacuum = AtmosphereMedium.Vacuum(RadiusKm);
                return vacuum;
            }
        }
        public AtmosphereLuts Luts;
        public Aurora Aurora;
        /// <summary>Layers drawn as thin shells this frame.</summary>
        public readonly List<FlatCloudLayer> Clouds = new List<FlatCloudLayer>();
        /// <summary>Layers drawn as volumes this frame.</summary>
        public readonly List<VolumeCloudLayer> Volumes = new List<VolumeCloudLayer>();
        /// <summary>Every layer drawn this frame in its shell form: what may stand between the camera and a star.</summary>
        public readonly List<FlatCloudLayer> SunOccluders = new List<FlatCloudLayer>();

        /// <summary>Set by the volumetric cloud pass: the cloud buffers hold this planet's clouds for the current camera.</summary>
        public bool CloudBuffer, PersistentCloudBuffer;
        public TrailSegments FlightTrails;
        public float TrailNearClipKm, TrailFarClipKm;
        public float VolumeWeight = 1f;
        public bool FadeVolumeProxies;
        internal Material ForegroundCloudMaterial;
        internal FlatCloudLayer ForegroundIce;
        internal bool FlatShadows, FlatDetail;
        /// <summary>The volumetric layer whose shadow the atmosphere pass draws on the ground, if any.</summary>
        public VolumeCloudLayer ShadowLayer;
        public VolumeSettings ShadowSettings;
        public float ShaftStrength;
        public Texture Terrain, FogTerrain;
        public bool TerrainShadows=true, CloudClearance=true, TerrainLift, MountainClouds;
        public Vector4 TerrainEast, TerrainNorth;
        // Height span, floor, highest basin and fog switch. Zero span denotes legacy maps.
        public Vector4 TerrainRelief;
        public const int WakeCapacity=12;
        // Tapered capsules in camera-relative world kilometres. The last
        // component of each endpoint is its radius in the same units.
        public const int AircraftShadowCapacity=5;
        public readonly Vector4[] AircraftShadowA=new Vector4[AircraftShadowCapacity];
        public readonly Vector4[] AircraftShadowB=new Vector4[AircraftShadowCapacity];
        public Vector4 AircraftShadowBounds;
        public int AircraftShadowCount;
        public readonly Vector4[] WakeNodes=new Vector4[WakeCapacity];
        public readonly Vector4[] WakeMotion=new Vector4[WakeCapacity]; // span axis and age in seconds
        public Vector4 WakeBounds;
        public int WakeCount;
        public void SetWakeBounds(int count)
        {
            WakeCount=count;
            if(count<2) return;
            Vector3 min=WakeNodes[0],max=min;
            for(int i=1;i<count;i++)
            {
                min=Vector3.Min(min,WakeNodes[i]);max=Vector3.Max(max,WakeNodes[i]);
            }
            Vector3 center=(min+max)*0.5f;
            float extent=0;
            for(int i=0;i<count;i++)
                extent=Mathf.Max(extent,Vector3.Distance(center,WakeNodes[i])+1.68f*WakeNodes[i].w);
            WakeBounds=new Vector4(center.x,center.y,center.z,extent);
        }
        public float SeaGravity = 9.81f;
        public Vector4 TornadoOrigin, TornadoMotion;
        public bool CloudLightning;
        public Vector4 CloudStroke; // unit vector in the body frame and optical power
        public Vector4 Weather, Surface, WaterOrigin, WaterAxis, WaterEast,Strike,SurfaceAnchor,SeaState,WaveOffset;
        public Texture InlandMask;
        public Vector4 InlandEast, InlandNorth, InlandState;
        // Body-space camera velocity (m/s). Used only for streak direction;
        // SurfaceAnchor.xyz keeps drops on the planet lattice. Its w is
        // the precipitation near limit in metres, zero for an exterior view.
        public Vector4 CamMotion, SurfaceFlow, Lens;
        // xy wrapped tangent position (m), z true signed altitude (m),
        // w near ocean, with stock water removed from this camera.
        public Vector4 OceanOrigin;
        internal float PatchAtEye, TrailAtEye;
        internal Color32[] PatchSamples, TrailSamples;
        internal float? EyeClearance;
        internal void CacheClearance() => EyeClearance = ComputeClearance();

        // Only queried for visible lamps/nozzles near sea level. Sample the
        // same short-range height buffers, without touching a GPU texture.
        internal bool SubmergedSource(Vector3 offsetM, double altitudeM)
        {
            if (Surface.x <= 0 || OceanOrigin.w <= 0 || altitudeM > 12 || altitudeM < -12 ||
                offsetM.sqrMagnitude >= 190*190) return altitudeM < 0;
            Vector3 east = WaterEast, north = Vector3.Cross(CameraPosKm.normalized, east);
            float water = WindSwell.Height(Swell, new Vector2(Vector3.Dot(offsetM,east), Vector3.Dot(offsetM,north)));
            Vector4 shift = offsetM * 0.001f;
            if (PatchSamples != null && WaterOrigin.w > 0)
                water += WindSwell.LocalHeight(PatchSamples, Ripples.width, WaterOrigin-shift, east, north, false);
            if (TrailSamples != null && TrailOrigin.w > 0)
                water += WindSwell.LocalHeight(TrailSamples, WaterTrail.width, TrailOrigin-shift, TrailEast, TrailNorth, true);
            float fade = Mathf.InverseLerp(140,190,offsetM.magnitude);
            return altitudeM < water * (1 - Mathf.SmoothStep(0,1,fade));
        }
        // Retain the mean-sphere altitude for intersections. Deep cameras
        // still need the actual water column for absorption and caustics.
        public float WaterClearance => EyeClearance ?? ComputeClearance();
        private float ComputeClearance() => OceanOrigin.z>12 || Surface.x<=0 || OceanOrigin.w<=0
            ? OceanOrigin.z : OceanOrigin.z-WindSwell.Height(Swell,Vector2.zero)-PatchAtEye-TrailAtEye;
        public bool BelowWater => Surface.x>0 && OceanOrigin.w>0 && (OceanOrigin.z< -12 || WaterClearance<0);
        public StormField Storm;
        public VolumeCloudLayer StormLayer;
        public Texture RainMap;
        public Vector4 RainEast, RainNorth, AirOptics, AirOpticsClimate;
        public float FreezeFraction, Moisture, RadiationFog, GroundKelvin, FogBow;
        public Vector4 WeatherEvents, Suspension, WeatherAdvection;
        public bool MoonBow;
        // x = sine of the subsolar latitude, y = 1 when snowfall follows the season.
        public Vector4 Season;
        public Vector4 SnowSurface, SnowExclusion;
        // A mountain can be inside the precipitating cloud. Keep a short
        // visible fall above that ground, but never above the source layer.
        public float PrecipitationCeilingKm => StormLayer == null ? 1.7f :
            Mathf.Clamp(SnowSurface.w + 0.32f, StormLayer.BottomKm, StormLayer.BottomKm + StormLayer.ThicknessKm);
        public EntryLook Entry;
        public bool PlasmaPreview;
        public int PlasmaProfileCount, PlasmaSparkCount;
        public List<EntrySurface> PlasmaSurfaces;
        public float PlasmaLength;
        public float PlasmaSkinK, PlasmaActualHeat, PlasmaArea, PlasmaBluntness;
        public readonly Vector4[] PlasmaProfile=new Vector4[16];
        public Vector4 PlasmaCenter, PlasmaWind, PlasmaBounds;
        public Matrix4x4 PlasmaFrame;
        public int BlastCount;
        public readonly BlastView[] Blasts = new BlastView[BlastView.Capacity];
        // Camera-relative apex in km and optical strength. Flow points upstream.
        public Vector4 BowShock, BowFlow; // BowFlow.w is the projected hull radius in km.
        public float BowSlope;
        public bool CloudShocks,BlastRefraction;
        // Cloud compression can remain visible after the refracting rim leaves the camera.
        public Vector4 RefractionFront;
        public float RefractionGain;
        public Vector4 PressureFront;
        public float PressureGain;
        public readonly Vector4[] Swell=new Vector4[WindSwell.Count];
        public Texture Ripples;
        public Texture WaterTrail;
        public Vector4 TrailOrigin;
        public Vector3 TrailEast, TrailNorth;

        public bool HasAtmosphere { get { return Medium != null && !Medium.IsVacuum && Luts != null && Luts.IsValid; } }

        /// <summary>Radius of the outermost thing this planet draws.</summary>
        public float OuterRadiusKm
        {
            get
            {
                float r = RadiusKm + Aurora.Top;
                if (Medium != null && !Medium.IsVacuum) r = Mathf.Max(r, Medium.TopRadius);
                for (int i = 0; i < Clouds.Count; i++) r = Mathf.Max(r, Clouds[i].OuterRadiusKm(RadiusKm));
                for (int i = 0; i < Volumes.Count; i++) r = Mathf.Max(r, RadiusKm + Volumes[i].BottomKm + Volumes[i].ThicknessKm + VolumeCloudPass.CrownKm(Volumes,Volumes[i]));
                return r;
            }
        }
    }

    // A scaled camera sees many bodies but only a few visible targets. Prepare
    // each target once, then distribute each foreground disc in registry order.
    internal sealed class ScaledOcclusion
    {
        private struct Target
        {
            public PlanetView View;
            public int Index;
            public Vector3 Direction;
            public float Distance, RadiusRatio;
        }

        private readonly List<Target> targets = new List<Target>();
        private float farthest;
        internal bool HasTargets => targets.Count != 0;

        internal void Clear()
        {
            targets.Clear();
            farthest = 0;
        }

        internal void AddTarget(int index, PlanetView view)
        {
            float distance = view.CameraPosKm.magnitude;
            float outer = view.OuterRadiusKm;
            if (distance <= outer) return;
            farthest = Mathf.Max(farthest, distance);
            targets.Add(new Target
            {
                View = view, Index = index, Distance = distance,
                Direction = -view.CameraPosKm / distance,
                RadiusRatio = Mathf.Clamp01(outer / distance)
            });
        }

        internal void AddBlocker(int index, Vector3 toBody, float radius)
        {
            float distance = toBody.magnitude;
            if (distance <= radius || distance >= farthest) return;
            Vector3 direction = toBody / distance;
            float ratio = Mathf.Clamp01(radius / distance);
            foreach (var target in targets)
            {
                if (index == target.Index || distance >= target.Distance) continue;
                target.View.AddOccluder(direction, ratio, target.Direction, target.RadiusRatio);
            }
        }
    }
}
