using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    /// <summary>Two adjacent weather samples, with the shared endpoint kept in place.</summary>
    public readonly struct WeatherInterval
    {
        public readonly double Start, Step;
        public readonly bool Reversed;

        public WeatherInterval(double time, double radiusM)
        {
            // Limit angular travel between samples on rescaled worlds.
            Step = System.Math.Min(90.0, System.Math.Max(4.0, 90.0 * radiusM / 6371000.0));
            double index = System.Math.Floor(time / Step);
            Start = index * Step;
            Reversed = index - 2 * System.Math.Floor(index * 0.5) >= 1;
        }

        public float Mix(double now)
        {
            if (Step <= 0) return 0;
            float t = (float)System.Math.Max(0, System.Math.Min(1, (now - Start) / Step));
            return Reversed ? 1 - t : t;
        }

        public bool Continues(WeatherInterval previous)
        {
            return Step > 0 && Step == previous.Step && Reversed != previous.Reversed &&
                System.Math.Abs(Start - previous.Start - Step) < 1e-5;
        }
    }

    /// <summary>A volumetric cloud layer: everything between two altitudes, filled with generated cloud.</summary>
    public sealed class VolumeCloudLayer
    {
        public string Name;

        /// <summary>
        /// The same layer as a thin shell. It supplies the large-scale coverage field, wind and tint, and is
        /// what gets drawn where marching is pointless or unavailable (main menu, other planets, from far away).
        /// </summary>
        public FlatCloudLayer Flat;
        public Vector4 Regime;

        public float BottomKm = 1.5f;
        public float ThicknessKm = 3.5f;

        /// <summary>Extinction per kilometre where the cloud is fully dense.</summary>
        public float Density = 9f;
        // Extra room above the nominal top for convective heads. The density
        // field still controls each column, including the lower sheet clouds.
        public float AtlasCrownKm;

        // Default lengths are authored in metres, embedded profiles in H or R.
        // Keep angular extent and integrated extinction fixed under rescaling.
        public FlatCloudLayer ApplyAtlas(string body, Texture atlas, double radius, double height,
            double year, bool embedded)
        {
            bool earth = body == "Earth", moon = body == "Laythe";
            double reference = earth ? 6371000 : moon ? 500000 : 600000;
            float scale = (float)(radius / reference);
            float vertical = embedded ? (float)(radius / reference * (earth ? 140000 : moon ? 50000 : 70000)
                / System.Math.Max(1, height)) : scale;
            BottomKm *= vertical;
            ThicknessKm *= vertical;
            Density /= scale;
            ShapeSizeKm *= embedded && earth ? vertical : scale;
            DetailSizeKm *= embedded && earth ? vertical : scale;
            AtlasCrownKm=earth ? Mathf.Min(1.8f*scale,0.22f*ThicknessKm) : 0;
            Flat.ThicknessKm = ThicknessKm;
            Flat.AltitudeKm = BottomKm + ThicknessKm * 0.5f;
            Flat.ShellRadiusM = (float)radius + 1000 * Flat.AltitudeKm;
            Flat.BaseFrequency = earth ? 6 : moon ? 5.95f : 3.3f;
            Flat.DetailFrequency = earth ? 345 : moon ? 74 : 65;
            Flat.AnnualWeather = earth;
            Flat.SurfaceClimate = !earth;
            Flat.WeatherTypes = Flat.NativeAtlas = true;
            Flat.CoverageMap = atlas;
            Flat.MapLongitudeOffset = moon ? 0.317f : 0;
            Flat.YearSeconds = year > 0 && !double.IsInfinity(year) ? year :
                earth ? EarthWeather.Year : moon ? 104661432 : 9203545;
            float iceKm = Mathf.Max((earth ? 11.8f : moon ? 8.6f : 10.8f) * scale,
                BottomKm + ThicknessKm + Mathf.Max(1.2f * scale, AtlasCrownKm + 0.65f * scale));
            return new FlatCloudLayer
            {
                Name = body + "Cirrus", NativeAtlas = true, CoverageMap = atlas,
                AnnualWeather = earth, Cirrus = true, WeatherTypes = true,
                YearSeconds = Flat.YearSeconds, MapLongitudeOffset = Flat.MapLongitudeOffset,
                AltitudeKm = iceKm, ShellRadiusM = (float)radius + iceKm * 1000,
                ThicknessKm = 0.85f * scale, Coverage = 0.90f, Opacity = 0.57f,
                Tint = new Color(0.97f, 0.985f, 1), ShadowStrength = 0.08f,
                DetailFrequency = earth ? 790 : 116, Seed = moon ? 4.73f : 8.42f,
                WindSpeed = 29, Erosion = 0.31f, Warp = 0.85f
            };
        }
        /// <summary>Distance after which the large billows and the fine edge detail repeat, kilometres.</summary>
        public float ShapeSizeKm = 9f;
        public float DetailSizeKm = 1.8f;
        public float Erosion = 0.35f;
        /// <summary>How high the shallowest clouds reach, as a fraction of the layer; the heaviest reach the top.</summary>
        public float MinTop = 0.35f;

        public float Shafts = 0.8f;
        public float Wisps = 0.68f;
        public float Waves = 0f;
        public float Brightness = 1f;
        public float Ambient = 1f;
        public float ShadowStrength = 0.7f;

        internal RenderTexture Coverage, LocalTile;
        internal Matrix4x4 TileFrame;
        internal Vector4 WeatherPage;
        internal Vector3 PageCenter;
        internal double TilePhase=double.NaN, TileTime=double.NaN;
        internal void DropTile()
        {
            CloudNoise.DestroyTexture(LocalTile);
            LocalTile=null; TilePhase=TileTime=double.NaN;
        }
        internal double BakedPhase = double.NaN;
        internal double BakedTime;
        internal int CoverageRevision;
        internal bool BakedWind;
        internal float BakedAt = -1000f;

        public bool CoverageReady { get { return Coverage != null && Coverage.IsCreated() && !double.IsNaN(BakedPhase); } }

        public void Release()
        {
            DropTile();
            if (Flat != null) Flat.BakedWeather = null;
            CloudNoise.DestroyTexture(Coverage);
            Coverage = null;
            BakedPhase = double.NaN;
        }
    }

    /// <summary>Per-frame options of the volumetric cloud pass.</summary>
    public struct VolumeSettings
    {
        public bool DisableShafts;
        internal bool LowCost, PersistentShaft, FullCapture;
        public Vector4 Adaptive;
        // Optional native pixel refresh period. Zero always marches the full grid.
        public int NativeCycle;
        /// <summary>The clouds are rendered at 1 / Downscale of the screen resolution.</summary>
        public CloudHistory History;
        public float Downscale;
        public int Steps;
        internal int UnscaledSteps;
        internal float ShadowWork;
        internal int GroundTaps => ShadowWork > 0 ? Mathf.RoundToInt(8f * ShadowWork) : 8;
        internal int ShaftResolution
        {
            get
            {
                if (LowCost || Downscale >= 3 || Mathf.Max(Steps, UnscaledSteps) < 52) return 256;
                // Limit temporary pool churn while dragging the workload slider.
                return Steps >= 52 ? 512 : 32 * Mathf.Clamp(Mathf.RoundToInt(Steps * (16f / 52f)), 8, 16);
            }
        }
        /// <summary>Near-camera march step, metres. Farther samples lengthen from this value.</summary>
        public float StepLength;
        public int LightSteps;
        public bool Detail;
        /// <summary>Hair-scale density filaments once the camera is close to the deck.</summary>
        public bool NearDetail;
        public bool GroundShadow;
        /// <summary>Side of the square coverage map in texels.</summary>
        public int CoverageSize;
        // Longitude resolution for typed weather; 1, 2 or 4 sectors of 16K.
        public int WeatherSize;
    }

    /// <summary>The two repeating 3D noise textures all volumetric layers share.</summary>
    public static class CloudNoise
    {
        public const string ShaderName = "ReAtmo/Clouds/NoiseBake";
        public const int ShapeSize = 128;
        public const int DetailSize = 64;

        public static RenderTexture Shape { get; private set; }
        public static RenderTexture Detail { get; private set; }
        public static RenderTexture Ice { get; private set; }

        // Flat ice also runs at the menu and with volume clouds switched off.
        // Its tiny noise volume has the lifetime of the flat renderer.
        public static void EnsureIce(Material bake)
        {
            if (bake == null || bake.passCount < 3 || (Ice != null && Ice.IsCreated())) return;
            if (Ice == null) Ice = Create(64, "ReAtmo ice cells", true);
            if (!Ice.IsCreated() && !Ice.Create()) return;
            var previous = RenderTexture.active;
            using (var cb = new CommandBuffer { name = "ReAtmo ice cells" })
            {
                try
                {
                    Fill(cb, bake, new MaterialPropertyBlock(), Ice, Ice.width, 2);
                    cb.GenerateMips(Ice);
                    Graphics.ExecuteCommandBuffer(cb);
                }
                finally { RenderTexture.active = previous; }
            }
        }

        public static void ReleaseIce()
        {
            DestroyTexture(Ice);
            Ice = null;
        }

        public static bool IsValid
        {
            get { return Shape != null && Shape.IsCreated() && Detail != null && Detail.IsCreated(); }
        }

        /// <summary>Renders both textures, slice by slice. Takes a few tens of milliseconds, once.</summary>
        public static void Build(Material bake)
        {
            if (bake == null) return;
            if (Shape == null) Shape = Create(ShapeSize, "ReAtmo cloud shape noise");
            if (Detail == null) Detail = Create(DetailSize, "ReAtmo cloud detail noise", true);
            if (!Shape.IsCreated()) Shape.Create();
            if (!Detail.IsCreated()) Detail.Create();

            RenderTexture previous = RenderTexture.active;
            var cb = new CommandBuffer { name = "ReAtmo cloud noise" };
            try
            {
                var block = new MaterialPropertyBlock();
                Fill(cb, bake, block, Shape, ShapeSize, 0);
                Fill(cb, bake, block, Detail, DetailSize, 1);
                cb.GenerateMips(Shape);
                cb.GenerateMips(Detail);
                Graphics.ExecuteCommandBuffer(cb);
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
            }
        }

        private static void Fill(CommandBuffer cb, Material bake, MaterialPropertyBlock block, RenderTexture target, int size, int pass)
        {
            for (int z = 0; z < size; z++)
            {
                block.SetVector(ShaderIds.VolSlice, new Vector4((z + 0.5f) / size, 0f, 0f, 0f));
                cb.SetRenderTarget(target, 0, CubemapFace.Unknown, z);
                cb.DrawProcedural(Matrix4x4.identity, bake, pass, MeshTopology.Triangles, 3, 1, block);
            }
        }

        private static RenderTexture Create(int size, string name, bool packed = false)
        {
            // R8 stores only 256 levels. A steep density edge turns those
            // levels into contour terraces across the lit face. Half float
            // keeps the same lookup cost class without the stacked sheets.
            var precision = packed ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.RHalf;
            var format = SystemInfo.SupportsRenderTextureFormat(precision) ? precision : RenderTextureFormat.ARGB32;
            var rt = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name,
                dimension = TextureDimension.Tex3D,
                volumeDepth = size,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                useMipMap = true,
                autoGenerateMips = false,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        public static void Release()
        {
            CloudGloryLookup.Release();
            DestroyTexture(Shape);
            DestroyTexture(Detail);
            Shape = null;
            Detail = null;
        }

        internal static void DestroyTexture(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            if (Application.isPlaying) Object.Destroy(rt);
            else Object.DestroyImmediate(rt);
        }
    }

    /// <summary>Bakes coverage maps and appends the volumetric cloud passes to a command buffer.</summary>
    public static class VolumeCloudPass
    {
        // The second target stores only distance and weight. SrcAlpha is
        // supplied by the shader output, not by a destination alpha channel.
        internal static RenderTextureFormat MomentFormat(bool supportsRGHalf) =>
            supportsRGHalf ? RenderTextureFormat.RGHalf : RenderTextureFormat.ARGBHalf;

        // At orbital ranges half-precision distance / opacity can put a low
        // cloud behind the ground, and giant-planet distances can exceed 65504 km.
        internal static bool WideMoments(PlanetView view) =>
            view != null && view.CameraPosKm.magnitude - view.RadiusKm >= 512f &&
            SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGFloat) &&
            SystemInfo.SupportsBlendingOnRenderTextureFormat(RenderTextureFormat.RGFloat);

        internal static bool WakeInRange(List<VolumeCloudLayer> layers, float altitudeKm, float distanceSquaredKm)
        {
            if (!(distanceSquaredKm < 225f)) return false;
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (altitudeKm >= layer.BottomKm - 0.65f &&
                    altitudeKm <= layer.BottomKm + Mathf.Max(0.05f, layer.ThicknessKm) + CrownKm(layers, layer) + 0.65f) return true;
            }
            return false;
        }

        public const string ShaderName = "ReAtmo/Clouds/Volume";

        /// <summary>How far the layer's pattern may evolve before its coverage map is redrawn.</summary>
        private const double PhaseTolerance = 0.0018;
        /// <summary>At most this often, in real seconds, so fast time warp does not redraw the map every frame.</summary>
        private const float MinBakeInterval = 2f;

        private static readonly MaterialPropertyBlock bakeBlock = new MaterialPropertyBlock();
        private static readonly List<VolumeCloudLayer> scratch = new List<VolumeCloudLayer>();
        private static float sortAltitude;

        private static readonly System.Comparison<VolumeCloudLayer> FarToNear = (a, b) =>
        {
            bool aAbove = a.BottomKm > sortAltitude, bAbove = b.BottomKm > sortAltitude;
            if (aAbove != bAbove) return aAbove ? -1 : 1;
            return aAbove ? b.BottomKm.CompareTo(a.BottomKm) : a.BottomKm.CompareTo(b.BottomKm);
        };
        private static readonly System.Comparison<VolumeCloudLayer> ByBase =
            (a, b) => a.BottomKm.CompareTo(b.BottomKm);

        public static double Phase(FlatCloudLayer layer, double time)
        {
            if (layer.AnnualWeather || layer.NativeAtlas)
                return 2.0 * System.Math.Sin(layer.YearPhase(time) * (2 * System.Math.PI * 37));
            return (time * layer.Evolution * 2e-5) % 4096.0;
        }

        static bool AnimateChart(FlatCloudLayer flat)
        {
            return flat.NativeAtlas && flat.AnnualWeather && flat.WeatherTypes && !flat.Cirrus;
        }

        static RenderTextureFormat WeatherFormat(FlatCloudLayer layer)
        {
            if (AnimateChart(layer)) return RenderTextureFormat.ARGB32;
            var format = layer.WeatherTypes ? RenderTextureFormat.RG16 : RenderTextureFormat.R8;
            return SystemInfo.SupportsRenderTextureFormat(format) ? format : RenderTextureFormat.ARGB32;
        }

        /// <summary>
        /// Roll the two channel pairs in place. A seek or a new projection needs both samples.
        /// </summary>
        static void BakeCharts(CommandBuffer cb, Material material, VolumeCloudLayer layer,
            WeatherInterval interval, double time, double phase, int size, bool tile, bool advance)
        {
            var target = tile ? layer.LocalTile : layer.Coverage;
            cb.SetRenderTarget(target, advance ? RenderBufferLoadAction.Load : RenderBufferLoadAction.DontCare,
                RenderBufferStoreAction.Store);
            int last = interval.Step > 0 ? 1 : 0;
            for (int i = advance ? 1 : 0; i <= last; ++i)
            {
                double stamp = time + i * interval.Step;
                bakeBlock.Clear();
                PlanetPasses.FillField(bakeBlock, layer.Flat, i == 0 ? phase : Phase(layer.Flat, stamp), stamp);
                if (tile)
                {
                    bakeBlock.SetMatrix(ShaderIds.RV_TileFrame, layer.TileFrame);
                    bakeBlock.SetVector(ShaderIds.RV_Page, layer.WeatherPage);
                }
                bakeBlock.SetVector(ShaderIds.VolCovSize, new Vector4(size, 4, 0, tile ? 1 : 0));
                bool writeBA = i == 0 ? interval.Reversed : !interval.Reversed;
                int pass = writeBA ? 6 : 0;
                cb.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, bakeBlock);
            }
        }

        /// <summary>
        /// Draws the layer's coverage map if it does not exist yet or the pattern has moved on. Runs
        /// immediately; call it outside camera rendering.
        /// </summary>
        public static void EnsureCoverage(Material material, VolumeCloudLayer layer, double time, int size)
        {
            if (material == null || layer.Flat == null) return;
            size = Mathf.Clamp(Mathf.ClosestPowerOfTwo(size), 256, Mathf.Min(8192, SystemInfo.maxTextureSize));
            bool pair = AnimateChart(layer.Flat) && material.passCount > 6;
            var interval = pair ? new WeatherInterval(time, layer.Flat.ShellRadiusM - layer.Flat.AltitudeKm * 1000.0)
                : default(WeatherInterval);
            double stamp = pair ? interval.Start : time;
            double phase = layer.Flat.CoverageMap != null && !layer.Flat.AnnualWeather && !layer.Flat.NativeAtlas
                ? 0.0 : Phase(layer.Flat, stamp);

            bool exists = layer.Coverage != null && layer.Coverage.IsCreated() && layer.Coverage.width == size;
            if (exists && !double.IsNaN(layer.BakedPhase))
            {
                bool geographic = layer.Flat.AnnualWeather || layer.Flat.SurfaceClimate;
                bool fresh = pair ? stamp == layer.BakedTime && interval.Step == layer.Flat.Forecast.Step :
                    layer.Flat.AnnualWeather ? System.Math.Abs(time - layer.BakedTime) < 120 :
                    System.Math.Abs(phase - layer.BakedPhase) < PhaseTolerance &&
                    (!geographic || System.Math.Abs(time - layer.BakedTime) < 150);
                if (fresh && (!geographic || layer.BakedWind == WindField.Enabled)) return;
                if (Application.isPlaying && Time.realtimeSinceStartup - layer.BakedAt < MinBakeInterval &&
                    (!pair || (layer.BakedWind == WindField.Enabled && time >= layer.BakedTime))) return;
            }

            if (!exists)
            {
                CloudNoise.DestroyTexture(layer.Coverage);
                RenderTextureFormat format = WeatherFormat(layer.Flat);
                layer.Coverage = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
                {
                    name = "ReAtmo cloud coverage " + layer.Name,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    useMipMap = true,
                    autoGenerateMips = true,
                    hideFlags = HideFlags.HideAndDontSave
                };
                layer.Coverage.Create();
            }

            RenderTexture previous = RenderTexture.active;
            bool advance = exists && !double.IsNaN(layer.BakedPhase) && layer.BakedWind == WindField.Enabled &&
                interval.Continues(layer.Flat.Forecast);
            var cb = new CommandBuffer { name = "ReAtmo cloud coverage" };
            try
            {
                BakeCharts(cb, material, layer, interval, stamp, phase, size, false, advance);
                Graphics.ExecuteCommandBuffer(cb);
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
            }
            layer.BakedPhase = phase;
            layer.BakedTime = stamp;
            layer.Flat.BakedWeather = layer.Coverage;
            layer.Flat.BakedWeatherTime = stamp;
            layer.Flat.Forecast = interval;
            // A shared endpoint is continuous. Only a discontinuity requires
            // a fresh full-resolution frame and a completely new local page.
            if (!advance)
            {
                ++layer.CoverageRevision;
                layer.TileTime = double.NaN;
            }
            layer.BakedWind = WindField.Enabled;
            layer.TilePhase = double.NaN;
            layer.BakedAt = Time.realtimeSinceStartup;
        }

        // One sliding page of the virtual weather atlas. Legacy layers keep
        // their original tangent projection. No allocation scales with 64K.
        private static void PrepareTile(CommandBuffer cb,Material mat,PlanetView pv,VolumeCloudLayer layer,int requested)
        {
            if(requested<16384 || pv.CameraPosKm.magnitude>pv.RadiusKm*1.5f ||
               !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8))
            {
                if(layer.LocalTile!=null) layer.DropTile();
                return;
            }
            Vector3 center=PlanetPasses.LayerMatrix(pv,layer.Flat).MultiplyVector(pv.CameraPosKm.normalized);
            const int n=2048;
            bool weather = layer.Flat.WeatherTypes;
            float pages = weather ? requested / (float)n : 0;
            float travel = weather ? Mathf.Min(.023f, .35f / pages) : .034f;
            bool stable = layer.LocalTile != null && layer.LocalTile.IsCreated() && layer.WeatherPage.z == pages &&
                Vector3.Dot(layer.PageCenter, center) > 1 - .5f * travel * travel;
            if (stable && layer.TilePhase == layer.BakedPhase && layer.TileTime == layer.BakedTime) return;
            if(layer.LocalTile==null)
                layer.LocalTile=new RenderTexture(n,n,0,WeatherFormat(layer.Flat),RenderTextureReadWrite.Linear)
                {name="ReAtmo local coverage page",useMipMap=true,autoGenerateMips=true,
                 wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear,hideFlags=HideFlags.HideAndDontSave};
            if(!layer.LocalTile.IsCreated() && !layer.LocalTile.Create()) { layer.DropTile();return; }
            if (!stable)
            {
                layer.PageCenter = center;
                if (weather)
                {
                    // Rotate the chart near a pole. The weather itself remains in
                    // body space. A page may overlap two sectors or the dateline.
                    layer.TileFrame = Mathf.Abs(center.y) > 0.76f ?
                        Matrix4x4.Rotate(Quaternion.AngleAxis(90, Vector3.forward)) : Matrix4x4.identity;
                    Vector3 q = layer.TileFrame.MultiplyVector(center);
                    float pitch = requested / (2 * Mathf.PI);
                    float longitude = Mathf.Repeat(Mathf.Atan2(q.z,q.x) * pitch + requested * 0.5f, requested);
                    // Align the first five mip levels across page replacements.
                    float column = 16 * Mathf.Round(longitude / 16);
                    float row = 16 * Mathf.Round(Mathf.Asin(Mathf.Clamp(q.y,-1,1)) * pitch / 16);
                    layer.WeatherPage = new Vector4(column / requested, row / requested, pages, pitch);
                }
                else
                {
                    Vector3 right=Vector3.Cross(Mathf.Abs(center.y)<0.98f?Vector3.up:Vector3.right,center).normalized;
                    layer.TileFrame=Matrix4x4.identity;
                    layer.TileFrame.SetRow(0,right); layer.TileFrame.SetRow(1,Vector3.Cross(center,right)); layer.TileFrame.SetRow(2,center);
                }
            }
            var interval = layer.Flat.Forecast;
            bool advance = stable && interval.Step > 0 &&
                System.Math.Abs(layer.BakedTime - layer.TileTime - interval.Step) < 1e-5;
            BakeCharts(cb, mat, layer, interval, layer.BakedTime, layer.BakedPhase, requested, true, advance);
            layer.TilePhase = layer.BakedPhase;
            layer.TileTime = layer.BakedTime;
        }

        // In the local survey G stores a directional shadow and R stores
        // elevation. A static height map is sufficient for cloud clearance.
        // Reserve room for overshooting liquid towers without extending into
        // another deck. The density field decides which columns use this room.
        internal static float CrownKm(IList<VolumeCloudLayer> layers, VolumeCloudLayer layer)
        {
            if (layer.Flat == null || layer.Flat.Cirrus || layer.Flat.Jets >= .5f) return 0;
            float cap = layer.AtlasCrownKm > 0 ? layer.AtlasCrownKm : Mathf.Min(.30f, .08f * Mathf.Max(.05f, layer.ThicknessKm));
            float top = layer.BottomKm + Mathf.Max(.05f, layer.ThicknessKm);
            for (int i = 0; i < layers.Count; i++)
                if (layers[i]!=null && layers[i].BottomKm > layer.BottomKm)
                    cap = Mathf.Min(cap, Mathf.Max(0, layers[i].BottomKm - top - .01f));
            return cap;
        }

        internal static float ClearanceCeiling(PlanetView view, VolumeCloudLayer layer)
        {
            if (!view.CloudClearance || view.Terrain == null || view.TerrainEast.w <= 0) return 0;
            Vector4 relief = view.TerrainRelief;
            float top = relief.x > 0 ? relief.x + relief.y : 16f;
            // A lifted column stays inside its own shell. Skip even the
            // terrain lookup if the entire layer already clears the survey.
            if(view.MountainClouds)
                return top>layer.BottomKm ? view.RadiusKm+layer.BottomKm+Mathf.Max(.05f,layer.ThicknessKm)+CrownKm(view.Volumes, layer)+.001f : 0;
            top += view.TerrainLift && !layer.Flat.Cirrus && relief.x>.25f ? 2.0f : 0.216f + relief.x * (0.5f / 255f);
            return top > layer.BottomKm ? view.RadiusKm + top : 0;
        }

        // Share the same shell test with history invalidation. Supersonic
        // flight above a deck should not force a full march on every frame.
        internal static void ShockOverlap(PlanetView pv, VolumeCloudLayer layer, out float bow, out float pulse)
        {
            bow=0; pulse=0;
            if(pv.CloudShocks && (pv.BowShock.w>0 || pv.PressureGain>0))
            {
                float halfDepth=(layer.ThicknessKm+CrownKm(pv.Volumes,layer))*0.5f;
                float mid=pv.RadiusKm+layer.BottomKm+halfDepth;
                // Match the cloud shader's bounding sphere, including wide transonic bows.
                Vector3 bowMid=(Vector3)pv.BowShock-(Vector3)pv.BowFlow*(4.5f*pv.BowFlow.w);
                if(pv.BowShock.w>0 && Mathf.Abs((pv.CameraPosKm+bowMid).magnitude-mid)
                    <halfDepth+pv.BowFlow.w*Mathf.Sqrt(87+81*pv.BowSlope*pv.BowSlope))
                {
                    bow=pv.BowShock.w;
                }
                if(pv.PressureGain>0 && Mathf.Abs((pv.CameraPosKm+(Vector3)pv.PressureFront).magnitude-mid)
                    <halfDepth+pv.PressureFront.w*1.5f+0.02f)
                {
                    pulse=pv.PressureGain;
                }
            }
        }

        // Store only the storms whose towers can clear the observer's horizon.
        // Reuse these buffers, just as the annual chart reuses its track data.
        static readonly Vector4[] walls = new Vector4[EarthWeather.MaxCyclones];
        static readonly Vector4[] wallData = new Vector4[EarthWeather.MaxCyclones];

        private static float BindWalls(MaterialPropertyBlock block, PlanetView pv, FlatCloudLayer flat,
            Matrix4x4 frame, float top)
        {
            int active = 0;
            float scale = pv.RadiusKm / 6371f;
            if (flat.NativeAtlas && flat.AnnualWeather && !flat.Cirrus)
            {
                double time = flat.ForecastTime(pv.Time);
                Vector3 camera = frame.MultiplyVector(pv.CameraPosKm);
                float horizon = Mathf.Acos(pv.RadiusKm / Mathf.Max(pv.RadiusKm,camera.magnitude));
                // 20 km tower horizon, outer rainbands and a margin for sunlight.
                float limit = Mathf.Cos(horizon + .16f);
                Vector3 up = camera.normalized;
                int n = EarthWeather.CycloneCount(time);
                for (int i = 0; i < n; i++)
                {
                    Vector4 c = EarthWeather.Cyclone(time, i, out Vector4 data);
                    if (c.w <= 18 || Vector3.Dot(up,(Vector3)c) < limit) continue;
                    walls[active] = c;
                    wallData[active++] = data;
                }
            }
            float extension = active == 0 ? 0 : Mathf.Max(0, pv.RadiusKm + 20.3f*scale - top);
            block.SetVector(ShaderIds.RV_Storm, new Vector4(active, extension, scale, EarthWeather.Inflow));
            if (active != 0)
            {
                block.SetVectorArray(ShaderIds.RV_Walls, walls);
                block.SetVectorArray(ShaderIds.RV_WallData, wallData);
            }
            return top + extension;
        }

        // The wake lives in the camera frame. All visible decks share it.
        private static void BindWake(MaterialPropertyBlock block, PlanetView pv)
        {
            block.SetInt(ShaderIds.RV_WakeCount,pv.WakeCount);
            if(pv.WakeCount>=2)
            {
                block.SetVector(ShaderIds.RV_WakeBounds,pv.WakeBounds);
                block.SetVectorArray(ShaderIds.RV_WakeNodes,pv.WakeNodes);
                block.SetVectorArray(ShaderIds.RV_WakeMotion,pv.WakeMotion);
            }
        }

        internal static void FillLayer(MaterialPropertyBlock block, PlanetView pv, VolumeCloudLayer layer, VolumeSettings vs)
        {
            BindWake(block, pv);
            FillMarchLayer(block, pv, layer, vs);
        }

        private static void FillMarchLayer(MaterialPropertyBlock block, PlanetView pv, VolumeCloudLayer layer, VolumeSettings vs)
        {
            var frame = FillDensityLayer(block, pv, layer, vs, true);
            block.SetVector(ShaderIds.VolTint, layer.Flat.Tint);
            PlanetPasses.BindLightning(block, pv, layer.Flat, frame);
        }

        // Shaft, weather, ground-shadow and lens passes sample extinction
        // without evaluating camera-only lighting or vessel motion.
        internal static Matrix4x4 FillDensityLayer(MaterialPropertyBlock block, PlanetView pv, VolumeCloudLayer layer,
            VolumeSettings vs, bool march = false)
        {
            float bottom = pv.RadiusKm + layer.BottomKm;
            float thickness = Mathf.Max(layer.ThicknessKm, 0.05f);
            float crown = CrownKm(pv.Volumes, layer);
            float top = bottom + thickness + crown;
            block.SetFloat(ShaderIds.RV_Crown, crown / thickness);
            if (march)
            {
                // Cull each receiving shell independently. A tangent light
                // ray descends less than a vertical ray over the same span.
                int count = pv.AircraftShadowCount;
                if (count > 0)
                {
                    Vector3 center = pv.CameraPosKm + (Vector3)pv.AircraftShadowBounds;
                    float r = center.magnitude;
                    float reach = 6f * Mathf.Max(0, Vector3.Dot(center.normalized, pv.SunDir));
                    float pad = pv.AircraftShadowBounds.w + 0.002f;
                    if (r < bottom-pad || r > top+reach+pad) count=0;
                }
                block.SetInt(ShaderIds.RV_AircraftCount,count);
                block.SetVector(ShaderIds.RV_AircraftBounds,count>0 ? pv.AircraftShadowBounds : Vector4.zero);
                if (count>0)
                {
                    block.SetVectorArray(ShaderIds.RV_AircraftA,pv.AircraftShadowA);
                    block.SetVectorArray(ShaderIds.RV_AircraftB,pv.AircraftShadowB);
                }
            }
            FlatCloudLayer flat = layer.Flat;
            Matrix4x4 frame = PlanetPasses.LayerMatrix(pv,flat);
            float stormTop = BindWalls(block, pv, flat, frame, top);

            // The fine noise drifts slowly through the pattern so individual clouds keep changing shape.
            // Closed path keeps oblique and non-integer noise scales continuous through the wrap.
            double phase = flat.AnnualWeather || flat.NativeAtlas
                ? flat.YearPhase(pv.Time) * (2 * System.Math.PI * System.Math.Round(flat.Evolution * 502))
                : (pv.Time * flat.Evolution * 0.0001) % (2.0 * System.Math.PI);
            float drift = (float)System.Math.Sin(phase);
            float cross = (float)(1.0 - System.Math.Cos(phase));

            block.SetFloat(ShaderIds.RV_MountainClouds,pv.CloudClearance && pv.MountainClouds ? 1 : 0);
            block.SetFloat(ShaderIds.RV_TerrainLift,pv.TerrainLift && pv.TerrainRelief.x>.25f && !flat.Cirrus && flat.Jets<.5f ? 1 : 0);
            block.SetFloat(ShaderIds.RW_ChartMix, flat.Forecast.Mix(pv.Time));
            float tileWeight = 0;
            if (layer.LocalTile != null && layer.TileTime == layer.BakedTime)
            {
                Vector3 eye = frame.MultiplyVector(pv.CameraPosKm.normalized);
                float cosine = Mathf.Sqrt(Mathf.Max(.38f, 1 - eye.y * eye.y));
                float inverseRadius = layer.WeatherPage.z / (2 * Mathf.PI * .38f * cosine);
                block.SetVector(ShaderIds.RV_PageEye, new Vector4(eye.x, eye.y, eye.z, inverseRadius));
                float fade = Mathf.InverseLerp(1.32f, 1.50f, pv.CameraPosKm.magnitude / pv.RadiusKm);
                tileWeight = 1 - Mathf.SmoothStep(0, 1, fade);
            }
            block.SetFloat(ShaderIds.RV_TileActive, tileWeight);
            block.SetFloat(ShaderIds.RV_Morphology, flat.Cirrus ? 2 : flat.WeatherTypes ? 1 : 0);
            block.SetFloat(ShaderIds.RV_NativeDeck, flat.NativeAtlas && !flat.Cirrus ? 1 : 0);
            // Keep imported and synthetic decks on the same wind field as
            // the main deck, without changing the giant-planet presets.
            bool terrestrial = pv.Name=="Kerbin" || pv.Name=="Earth" || flat.AnnualWeather;
            float flow = WindField.Enabled ? Mathf.Clamp(flat.WindSpeed/14f,-1,1) : 0;
            block.SetVector(ShaderIds.RV_Stream,new Vector4(terrestrial?1:0,flow,flat.AnnualWeather?1:0,flat.Jets));
            block.SetVector(ShaderIds.RV_Regime,layer.Regime);
            // In flight the observer resolves individual updrafts. From
            // orbit keep the chart's integrated mass and its cloud bands.
            // Use atmosphere-relative height so resized planets hand off too.
            Vector4 parcel = flat.NativeAtlas && !flat.Cirrus ? flat.BankRotation(pv.Time) : Vector4.zero;
            float airHeight = Mathf.Max(0.01f,pv.Medium != null ? pv.Medium.Height : pv.OuterRadiusKm-pv.RadiusKm);
            float height = (pv.CameraPosKm.magnitude-pv.RadiusKm)/airHeight;
            parcel.z = flat.NativeAtlas && !flat.Cirrus && layer.Regime.w==0
                ? 1f-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.12f,0.32f,height)) : 0f;
            block.SetVector(ShaderIds.RV_ParcelRotation,parcel);
            if(layer.LocalTile!=null)
            {
                block.SetMatrix(ShaderIds.RV_TileFrame,layer.TileFrame);
                block.SetVector(ShaderIds.RV_Page,layer.WeatherPage);
                block.SetTexture(ShaderIds.RV_Tile,layer.LocalTile);
            }

            block.SetVector(ShaderIds.VolShell, new Vector4(bottom, top, Mathf.Clamp01(flat.Coverage), Mathf.Max(layer.Density, 0.01f)));
            float shapeKm = Mathf.Max(layer.ShapeSizeKm, 0.05f);
            float detailKm = Mathf.Max(layer.DetailSizeKm, 0.02f);
            block.SetVector(ShaderIds.VolNoise, new Vector4(1f / shapeKm, 1f / detailKm,
                Mathf.Clamp01(layer.Erosion), Mathf.Clamp01(layer.MinTop)));
            // Thin ice needs neither the liquid deck's shadow march nor
            // the same vertical sampling density. Keep grazing rays continuous.
            int steps = flat.Cirrus ? Mathf.Min(vs.Steps, 24) : vs.Steps;
            int lights = flat.Cirrus ? 1 : vs.LightSteps;
            if (march) block.SetVector(ShaderIds.RV_Adaptive, vs.Adaptive);
            block.SetVector(ShaderIds.VolMarch, new Vector4(steps, lights, vs.Detail ? 1f : 0f, march ? MaxDistance(pv, stormTop) : 0f));
            float stepM = vs.StepLength >= 0.5f ? vs.StepLength : 12f;
            if (flat.Cirrus) stepM *= 1.6f;
            block.SetVector(ShaderIds.RV_Step, new Vector4(stepM * 0.001f, 2.8f, vs.GroundTaps, vs.ShadowWork > 0 ? vs.ShadowWork : 1f));
            block.SetVector(ShaderIds.VolLight, new Vector4(2.4f * layer.Brightness, layer.Ambient, Mathf.Clamp(vs.Downscale, 1, 8), Mathf.Clamp01(layer.ShadowStrength)));
            block.SetVector(ShaderIds.VolOffset, new Vector4(drift, drift * 0.37f + cross * 0.8f, drift * 0.21f - cross * 0.62f, ClearanceCeiling(pv, layer)));
            block.SetFloat(ShaderIds.RV_Weight, pv.VolumeWeight);
            block.SetVector(ShaderIds.VolCovSize, new Vector4(layer.Coverage.width, 4f, layer.Wisps, layer.Waves));
            block.SetMatrix(ShaderIds.VolWorldToLayer, frame);
            block.SetTexture(ShaderIds.VolCoverageMap, layer.Coverage);
            block.SetTexture(ShaderIds.VolShapeTex, CloudNoise.Shape);
            block.SetTexture(ShaderIds.VolDetailTex, CloudNoise.Detail);
            return frame;
        }

        /// <summary>Nothing of the layer can be seen beyond the point where a ray from the camera leaves it over the horizon.</summary>
        private static float MaxDistance(PlanetView pv, float top)
        {
            float rg = pv.RadiusKm;
            float r = Mathf.Max(pv.CameraPosKm.magnitude, rg);
            float horizon = Mathf.Sqrt(Mathf.Max(r * r - rg * rg, 0f)) + Mathf.Sqrt(Mathf.Max(top * top - rg * rg, 0f));
            return horizon * 1.05f + 1f;
        }

        private static CloudHistoryOptics HistoryOptics(PlanetView planet, FlatCloudLayer layer, PassSettings settings, bool glory)
        {
            if (layer.Cirrus)
            {
                CloudHistoryOptics ice = settings.IceHalo ? CloudHistoryOptics.IceHalo : CloudHistoryOptics.None;
                return settings.DisableIcePillars ? ice : ice | CloudHistoryOptics.IcePillars;
            }
            if (!layer.WeatherTypes || layer.Jets >= 0.5f) return CloudHistoryOptics.None;
            CloudHistoryOptics liquid = settings.CloudCorona && planet.SunDiscRadius > 0
                ? CloudHistoryOptics.Corona : CloudHistoryOptics.None;
            return glory ? liquid | CloudHistoryOptics.Glory : liquid;
        }

        // A perspective frustum is a cone spanned by its four corner rays.
        // If even its most inward ray goes outwards, no positive distance
        // along any ray can reach a sphere entirely below the camera.
        public static bool AboveVisibleDecks(PlanetView view, Vector3 forward, float tanX, float tanY)
        {
            float distance2=view.CameraPosKm.sqrMagnitude;
            float outward=Vector3.Dot(view.CameraPosKm,forward);
            if (!(outward>0)) return false;
            float tangent2=tanX*tanX+tanY*tanY;
            if (!(outward*outward > distance2*(tangent2/(1+tangent2)+0.0001f))) return false;
            for (int i=0;i<view.Volumes.Count;i++)
            {
                var layer=view.Volumes[i];
                float top=layer.BottomKm+Mathf.Max(0.05f,layer.ThicknessKm)+CrownKm(view.Volumes,layer);
                if (layer.Flat.NativeAtlas && layer.Flat.AnnualWeather)
                    top=Mathf.Max(top,20.3f*(view.RadiusKm/6371f));
                float bound=view.RadiusKm+top+0.05f;
                if (!(distance2>bound*bound)) return false;
            }
            return true;
        }

        private static bool LookingAway(PlanetView pv, Camera camera)
        {
            if (camera.orthographic || camera.stereoEnabled || !pv.AtmosphereFrame.Equals(Matrix4x4.identity))
                return false;
            Matrix4x4 p=camera.projectionMatrix;
            if (p.m01!=0 || p.m10!=0 || p.m30!=0 || p.m31!=0 || p.m32!=-1 || p.m33!=0 ||
                p.m03!=0 || p.m13!=0 || p.m00==0 || p.m11==0) return false;
            // Include asymmetric projections and a guard band for subpixel jitter.
            return AboveVisibleDecks(pv,camera.transform.forward,(1.02f+Mathf.Abs(p.m02))/Mathf.Abs(p.m00),
                (1.02f+Mathf.Abs(p.m12))/Mathf.Abs(p.m11));
        }

        // Native history is opt-in and has a separate allocation ceiling.
        public static bool CanInterleave(Camera cam, PlanetView view, Material material)
        {
            int w=cam.pixelWidth, h=cam.pixelHeight;
            return w>=64 && h>=64 && w%8==0 && h%8==0 && material.passCount>5 &&
                (long)w*h*(WideMoments(view) ? 32 : 24)<=128L*1024*1024 &&
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf);
        }

        /// <summary>
        /// Renders every volumetric layer of the planet into the two cloud buffers and leaves the camera
        /// target bound again. Returns false when there was nothing to draw.
        /// </summary>
        public static bool Draw(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s, VolumeSettings vs)
        {
            pv.CloudBuffer = false;
            vs.ShadowWork = s.WorkScale;
            if (material == null || pv.Volumes.Count == 0 || !CloudNoise.IsValid) return false;

            if (LookingAway(pv,cam)) return false;
            scratch.Clear();
            for (int i = 0; i < pv.Volumes.Count; i++)
                if (pv.Volumes[i].CoverageReady) scratch.Add(pv.Volumes[i]);
            if (scratch.Count == 0) return false;
            sortAltitude = pv.CameraPosKm.magnitude - pv.RadiusKm;
            if (scratch.Count>1) scratch.Sort(ByBase);
            bool splitShells = scratch.Count > 1;
            for (int i = 1; i < scratch.Count && splitShells; i++)
                splitShells = scratch[i-1].BottomKm + scratch[i-1].ThicknessKm <= scratch[i].BottomKm;
            if (!splitShells && scratch.Count>1) scratch.Sort(FarToNear);
            foreach(var l in scratch)
                PrepareTile(cb,material,pv,l,l.Flat.WeatherTypes ? vs.WeatherSize : vs.CoverageSize);

            float scale = Mathf.Clamp(vs.Downscale, 1, 8);
            int width = CloudStepPlan.BufferSize(cam.pixelWidth, scale);
            int height = CloudStepPlan.BufferSize(cam.pixelHeight, scale);
            MaterialPropertyBlock block = PlanetPasses.block;
            PlanetPasses.FillCommon(pv, cam, s);
            pv.Cities.Bind(block,pv.WorldToBody);
            // March and reproject on the allocated grid, including truncated fractional divisors.
            float pixelAngle = PlanetPasses.PixelAngle(cam) * (cam.pixelHeight / (float)height);
            bool glory = CloudGloryLookup.Bind(block, pv, s, pixelAngle);
            int cycle = scale==1 && vs.NativeCycle>0 && pv.ApplyBackground &&
                CanInterleave(cam,pv,material) ? vs.NativeCycle : 0;
            pv.PersistentCloudBuffer = vs.History != null && scratch.Count == 1 && (scale > 1 || cycle>0)
                && vs.History.Begin(pv,cam,scratch[0],width,height,block,
                    HistoryOptics(pv, scratch[0].Flat, s, glory) |
                    (pv.UseScaledTerrainDepth ? CloudHistoryOptics.ScaledRelief : CloudHistoryOptics.None) |
                    (pv.CloudShocks ? CloudHistoryOptics.Pressure : CloudHistoryOptics.None) |
                    (pv.CloudLightning ? CloudHistoryOptics.Lightning : CloudHistoryOptics.None) |
                    (pv.MountainClouds ? CloudHistoryOptics.MountainClouds : CloudHistoryOptics.None) |
                    (pv.TerrainLift ? CloudHistoryOptics.TerrainLift : CloudHistoryOptics.None) |
                    (ClearanceCeiling(pv, scratch[0]) > 0 ? CloudHistoryOptics.Clearance : CloudHistoryOptics.None) |
                    (pv.Terrain != null && pv.TerrainShadows ? CloudHistoryOptics.TerrainShadows : CloudHistoryOptics.None),
                    vs.LowCost || vs.Steps <= 52 || scale >= 3 || cycle>0,cycle,vs.FullCapture);
            if (pv.PersistentCloudBuffer)
            {
                targets[0]=vs.History.Light;
                targets[1]=vs.History.Moments;
            }
            else
            {
                if (vs.History != null && vs.History.Bytes > 0) vs.History.Release();
                cb.GetTemporaryRT(ShaderIds.VolBuffer0, width, height, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                cb.GetTemporaryRT(ShaderIds.VolBuffer1, width, height, 0, FilterMode.Bilinear,
                    WideMoments(pv) ? RenderTextureFormat.RGFloat :
                    MomentFormat(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)), RenderTextureReadWrite.Linear);
                targets[0] = ShaderIds.VolBuffer0;
                targets[1] = ShaderIds.VolBuffer1;
            }
            block.SetVector(ShaderIds.RV_NativeSize, new Vector4(width, height, 1f/width, 1f/height));
            bool interleave = cycle>0 && pv.PersistentCloudBuffer && vs.History.Reused;
            if (interleave)
            {
                // Visit one native texel per cell. Distribute the first four
                // visits across quadrants, then fill the remaining subpixels.
                int nx=cycle>=32 ? 8 : 4, ny=cycle>=64 ? 8 : 4;
                if (vs.History.InMotion) ny=4;
                int visit=vs.History.Visit;
                int x=((visit&1)<<1) | ((visit>>2)&1);
                int y=(visit&2) | ((visit>>3)&1);
                if (nx==8) x=2*x+((visit>>4)&1);
                if (ny==8) y=2*y+((visit>>5)&1);
                block.SetVector(ShaderIds.RV_Grid,new Vector4((x+0.5f-0.5f*nx)/width,(y+0.5f-0.5f*ny)/height,nx,ny));
                cb.GetTemporaryRT(PackedLight,width/nx,height/ny,0,FilterMode.Bilinear,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                cb.GetTemporaryRT(PackedDepth,width/nx,height/ny,0,FilterMode.Bilinear,
                    WideMoments(pv) ? RenderTextureFormat.RGFloat : RenderTextureFormat.RGHalf,RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(packed,packed[0]);
            }
            else cb.SetRenderTarget(targets, targets[0]);
            cb.ClearRenderTarget(false, true, new Color(0f, 0f, 0f, 1f));
            // DrawProcedural snapshots the block. Keep camera and planet data for the
            // whole march, including the larger pixel angle of the cloud buffers.
            block.SetVector(ShaderIds.VolEnable, new Vector4(0f, 0f, 0f, vs.NearDetail ? 1f : 0f));
            block.SetVector(ShaderIds.March, new Vector4(s.Steps, Mathf.Clamp01(s.Jitter), pixelAngle, pv.UseMeshSurface ? 1f : 0f));
            BindWake(block, pv);
            VolumeCloudLayer prepared = null;
            int count = scratch.Count;
            for (int i = 0; i < (splitShells ? 2*count : count); i++)
            {
                bool back = i < count;
                var layer = scratch[!splitShells ? i : back ? count-1-i : i-count];
                if (splitShells && !back && sortAltitude < layer.BottomKm) continue;
                // At the turn of the split-shell order only the side changes.
                // TileActive and Upper.z gate optional data left by the previous layer.
                if (layer != prepared)
                {
                    prepared = layer;
                    FillMarchLayer(block, pv, layer, vs);
                    // Restrict extra work to intersecting decks. The same
                    // property block is reused when switching between layers.
                    ShockOverlap(pv,layer,out float bow,out float pulse);
                    if (bow>0)
                    {
                        block.SetVector(ShaderIds.RV_BowTip,pv.BowShock);
                        block.SetVector(ShaderIds.RV_BowFlow,pv.BowFlow);
                    }
                    if (pulse>0) block.SetVector(ShaderIds.RV_Front,pv.PressureFront);
                    block.SetVector(ShaderIds.RV_Shocks,new Vector4(bow,pulse,pv.BowSlope,0));
                    // One lookup through the nearest overlying deck. Independent
                    // of camera sort order (also works above both layers).
                    VolumeCloudLayer upper = null;
                    foreach (var other in scratch)
                        if (other.BottomKm > layer.BottomKm && other.ShadowStrength > 0 &&
                            (upper == null || other.BottomKm < upper.BottomKm)) upper = other;
                    block.SetVector(ShaderIds.RV_Upper, upper == null ? Vector4.zero :
                        new Vector4(pv.RadiusKm + upper.Flat.AltitudeKm, upper.Flat.Coverage,
                        upper.ShadowStrength, upper.Density * upper.ThicknessKm));
                    if (upper != null)
                    {
                        block.SetMatrix(ShaderIds.RV_UpperFrame, PlanetPasses.LayerMatrix(pv, upper.Flat));
                        block.SetFloat(ShaderIds.RV_UpperMix, upper.Flat.Forecast.Mix(pv.Time));
                        block.SetTexture(ShaderIds.RV_UpperCoverage, upper.Coverage);
                    }
                    else if (pv.FlatShadows && layer.Flat.NativeAtlas)
                    {
                        // The independent ice field is not a second liquid
                        // volume. Project its broader patches on the lower deck.
                        foreach (var ice in pv.Clouds)
                        {
                            if (!ice.NativeAtlas || !ice.Cirrus || ice.CoverageMap==null) continue;
                            EarthWeather.BindCycloneCenters(block,ice,pv.Time);
                            block.SetMatrix(ShaderIds.RV_UpperFrame,PlanetPasses.LayerMatrix(pv,ice));
                            block.SetVector(ShaderIds.RC_BankRotation,ice.BankRotation(pv.Time));
                            block.SetTexture(ShaderIds.RV_UpperCoverage,ice.CoverageMap);
                            block.SetVector(ShaderIds.RV_Upper,new Vector4(pv.RadiusKm+ice.AltitudeKm,
                                ice.MapLongitudeOffset,ice.Opacity,-ice.CoverageMap.width));
                            break;
                        }
                    }
                }
                // Below the nominal deck we skip the second pass. March both
                // sides in the first pass so descending rays still see scud.
                bool splitLayer = splitShells && sortAltitude >= layer.BottomKm;
                block.SetFloat(ShaderIds.RV_LayerSide, splitLayer ? (back ? -1f : 1f) : 0f);
                cb.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, block);
            }

            if (interleave)
            {
                cb.SetGlobalTexture(ShaderIds.VolBuffer0,PackedLight);
                cb.SetGlobalTexture(ShaderIds.VolBuffer1,PackedDepth);
                cb.SetRenderTarget(targets,targets[0]);
                cb.DrawProcedural(Matrix4x4.identity,material,5,MeshTopology.Triangles,3,1,block);
                cb.ReleaseTemporaryRT(PackedLight);
                cb.ReleaseTemporaryRT(PackedDepth);
            }

            pv.ShadowLayer = vs.GroundShadow ? HeaviestLayer() : null;
            pv.ShaftStrength = 0f;
            var caster = pv.ShadowLayer;
            if (!vs.DisableShafts && caster != null && caster.Shafts > 0f && pv.HasAtmosphere && pv.ApplyBackground)
            {
                float altitude = pv.CameraPosKm.magnitude - pv.RadiusKm;
                float daylight = Vector3.Dot(pv.CameraPosKm.normalized, pv.SunDir.normalized);
                float ceiling = caster.BottomKm + caster.ThicknessKm + CrownKm(pv.Volumes, caster);
                pv.ShaftStrength = caster.Shafts * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-0.027f, 0.096f, daylight))
                    * Mathf.InverseLerp(ceiling + 12f, ceiling, altitude);
                if (pv.ShaftStrength > 0f)
                {
                    int res = vs.ShaftResolution;
                    var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                        ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
                    bool refresh=true;
                    RenderTexture cached=cycle>0 && pv.PersistentCloudBuffer
                        ? vs.History.SolarMap(res,fmt,vs.ShadowWork,out refresh) : null;
                    vs.PersistentShaft=cached!=null;
                    RenderTargetIdentifier map=ShaftMap;
                    if (cached!=null) map=cached;
                    else cb.GetTemporaryRT(ShaftMap,res,res,0,FilterMode.Bilinear,fmt,RenderTextureReadWrite.Linear);
                    if (refresh)
                    {
                        cb.SetRenderTarget(map);
                        // HairFilament must stay off for the solar map.
                        block.SetVector(ShaderIds.VolEnable, Vector4.zero);
                        if (caster != prepared) FillDensityLayer(block, pv, caster, vs);
                        cb.DrawProcedural(Matrix4x4.identity, material, 3, MeshTopology.Triangles, 3, 1, block);
                    }
                    cb.SetGlobalTexture(ShaftMap,map);
                    cb.SetGlobalFloat(ShaderIds.RV_ShaftResolution, res);
                }
            }
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cb.SetGlobalVector(ShaderIds.RV_CloudBufferSize,
                new Vector4(1f / width, 1f / height, scale, 0f));
            cb.SetGlobalTexture(ShaderIds.VolBuffer0, targets[0]);
            cb.SetGlobalTexture(ShaderIds.VolBuffer1, targets[1]);

            pv.CloudBuffer = true;
            pv.ShadowSettings = vs;
            return true;
        }

        private static readonly int PackedLight = Shader.PropertyToID("_RV_PackedLight");
        private static readonly int PackedDepth = Shader.PropertyToID("_RV_PackedDepth");
        private static readonly RenderTargetIdentifier[] packed = { PackedLight, PackedDepth };
        private static readonly int ShaftMap = Shader.PropertyToID("_RV_ShaftMap");
        private static readonly RenderTargetIdentifier[] targets = new RenderTargetIdentifier[2];

        /// <summary>The ground shadow is drawn for one layer: the one that blocks the most light.</summary>
        private static VolumeCloudLayer HeaviestLayer()
        {
            VolumeCloudLayer best = null;
            float bestWeight = 0f;
            for (int i = 0; i < scratch.Count; i++)
            {
                VolumeCloudLayer l = scratch[i];
                float weight = l.Flat.Coverage * l.Density * l.ThicknessKm * l.ShadowStrength;
                if (weight > bestWeight)
                {
                    bestWeight = weight;
                    best = l;
                }
            }
            return best;
        }

        /// <summary>Puts the cloud buffers on screen without an atmosphere pass (airless bodies, atmosphere switched off).</summary>
        public static void Composite(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s)
        {
            if (material == null || !pv.CloudBuffer) return;
            PlanetPasses.FillCommon(pv, cam, s);
            FillComposite(pv);
            cb.DrawProcedural(Matrix4x4.identity, material, 2, MeshTopology.Triangles, 3, 1, PlanetPasses.block);
            PlanetPasses.DrawForegroundIce(cb,pv,cam,s);
            ReleaseBuffers(cb, pv);
        }

        internal static void FillComposite(PlanetView pv)
        {
            var block = PlanetPasses.block;
            // A thin upper deck on Kerbin shares the weather texture. Earth
            // has its own measured ice map and an independent volume instead.
            bool climate = pv.CloudBuffer && pv.HasAtmosphere && pv.Volumes.Count > 0 &&
                pv.Volumes[0].CoverageReady && pv.Volumes[0].Flat.WeatherTypes;
            bool shadow = pv.CloudBuffer && pv.ShadowLayer != null && pv.ShadowLayer.CoverageReady;
            Vector4 polar = Vector4.zero;
            // Looking up above the liquid deck can cull the volume pass.
            // Polar ice still uses the loaded atlas and noise in that view.
            if (pv.HasAtmosphere && pv.Volumes.Count > 0 && pv.Medium != null && pv.VolumeWeight > 0)
            {
                var deck = pv.Volumes[0];
                if (deck.Flat.NativeAtlas && !deck.Flat.Cirrus && deck.Regime.w == 0 &&
                    deck.Flat.CoverageMap != null && deck.CoverageReady && CloudNoise.IsValid)
                {
                    polar = CloudForms.PolarLayers(pv.Name, pv.RadiusKm, pv.Medium.Height, deck.Flat.YearPhase(pv.Time));
                    if (!climate)
                    {
                        block.SetMatrix(ShaderIds.RV_SkyFrame, PlanetPasses.LayerMatrix(pv, deck.Flat));
                        block.SetTexture(ShaderIds.VolDetailTex, CloudNoise.Detail);
                    }
                }
            }
            if (climate)
            {
                var main = pv.Volumes[0];
                block.SetMatrix(ShaderIds.RV_SkyFrame, PlanetPasses.LayerMatrix(pv, main.Flat));
                block.SetVector(ShaderIds.RV_SkyIce, new Vector4(main.Flat.SurfaceClimate && !main.Flat.NativeAtlas && !main.Flat.Cirrus &&
                    main.Regime.w == 0 ? 1 : 0, 1, pv.RadiusKm + 8.8f, 0));
                if (!shadow)
                {
                    block.SetTexture(ShaderIds.VolShapeTex, CloudNoise.Shape);
                    block.SetTexture(ShaderIds.VolDetailTex, CloudNoise.Detail);
                    block.SetFloat(ShaderIds.RW_ChartMix, main.Flat.Forecast.Mix(pv.Time));
                    block.SetTexture(ShaderIds.VolCoverageMap, main.Coverage);
                }
            }
            else block.SetVector(ShaderIds.RV_SkyIce, Vector4.zero);
            block.SetVector(ShaderIds.RV_PolarIce, polar);
            block.SetVector(ShaderIds.VolEnable, new Vector4(pv.CloudBuffer ? 1f : 0f, shadow ? 1f : 0f, shadow ? pv.ShaftStrength : 0f, 0f));
            // Orbital snow follows the storm map even above the volume.
            // It used to overwrite the shadow bindings in this case.
            if (!climate && pv.StormLayer != null && pv.StormLayer.CoverageReady)
                FillDensityLayer(block, pv, pv.StormLayer, new VolumeSettings { Downscale=2, Steps=8 });
            else if (shadow)
                FillDensityLayer(block, pv, pv.ShadowLayer, pv.ShadowSettings);
            else
            {
                block.SetFloat(ShaderIds.RV_Weight, pv.VolumeWeight);
                if (!climate) block.SetTexture(ShaderIds.VolCoverageMap, Texture2D.blackTexture);
            }
        }

        internal static void ReleaseBuffers(CommandBuffer cb, PlanetView pv)
        {
            if (pv.ShaftStrength > 0f && !pv.ShadowSettings.PersistentShaft) cb.ReleaseTemporaryRT(ShaftMap);
            if (!pv.PersistentCloudBuffer)
            {
                cb.ReleaseTemporaryRT(ShaderIds.VolBuffer0);
                cb.ReleaseTemporaryRT(ShaderIds.VolBuffer1);
            }
            pv.CloudBuffer = false;
        }
    }
}
