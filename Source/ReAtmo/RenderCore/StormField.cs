using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // A rolling, planet-fixed patch. R precipitation, G liquid on the
    // ground, B snow cover, A scaled optical depth. Two 64 x 64 targets.
    public sealed class StormField
    {
        public const int Side=64;
        public const float Span=96f;
        static readonly VolumeSettings bakeSettings=new VolumeSettings { Downscale=2, Steps=8 };
        readonly MaterialPropertyBlock bake=new MaterialPropertyBlock();
        readonly RenderTexture[] textures=new RenderTexture[2];
        readonly Color32[] sample=new Color32[Side*Side];
        int current=-1, generation;
        bool pending, readable;
        Vector3 centre, east, north;
        Vector3 sampleCentre, sampleEast, sampleNorth, sentCentre, sentEast, sentNorth;
        double lastTime, observedTime = double.NaN;
        VolumeCloudLayer activeLayer;
        float deadline;

        VolumeCloudLayer sentLayer, syncLayer, sampledLayer;
        double sentTime, sampledTime;
        float sentAt, sampledAt;
        internal int ChartVersion { get; private set; }

        // Funnels require a tighter time window than ordinary precipitation.
        // The chart can move 8 km between bakes, the camera up to 11 km
        // vertically. Reject distant charts before projecting onto the plane.
        internal bool Recent(VolumeCloudLayer layer, double time, float now, Vector3 eye)
        {
            return (readable || syncReadable) && layer != null && layer == sampledLayer &&
                time >= sampledTime && time - sampledTime <= 12 &&
                now >= sampledAt && now - sampledAt <= MaxAge &&
                (eye-sampleCentre).sqrMagnitude <= 18*18;
        }

        void Stamp(VolumeCloudLayer layer, double time, float now)
        {
            sampledLayer = layer;
            sampledTime = time;
            sampledAt = now;
            ChartVersion++;
        }

        const float SyncInterval = 1.5f, MaxAge = 4f;
        const double MaxTimeJump = 120;
        const GraphicsFormat SyncFormat = GraphicsFormat.R8G8B8A8_UNorm;
        RenderTexture staging;
        Texture2D readback;
        bool syncDemand, syncReadable, syncFailed;
        int syncFrame = -1, syncGeneration;
        Vector3 syncCentre, syncEast, syncNorth;
        double syncTime;
        float syncRecordedAt, nextSync;

        static bool Fresh(double time, float now, double recorded, float at) =>
            time >= recorded && time - recorded <= MaxTimeJump && now >= at && now - at <= MaxAge;

        // A cleared command buffer may never deliver its readback. Retire the
        // ticket immediately; a late callback cannot consume a newer request.
        void Invalidate()
        {
            generation++;
            pending = readable = syncReadable = false;
            sentLayer = sampledLayer = syncLayer = null;
            syncFrame = current = -1;
            nextSync = deadline = 0;
        }

        // Run before weather consumers, including physics ticks before the
        // first camera, and before baking for standalone editor callers.
        internal void AdvanceTime(double time, float now)
        {
            if (time < observedTime) snowIndex=-1;
            if (time < observedTime || (current >= 0 && time - lastTime > MaxTimeJump))
                Invalidate();
            observedTime = time;
            if ((readable || syncReadable) && !Fresh(time, now, sampledTime, sampledAt))
            {
                readable = syncReadable = false;
                sampledLayer = null;
            }
            if (pending && !Fresh(time, now, sentTime, sentAt))
            {
                generation++;
                pending = false;
                sentLayer = null;
            }
        }

        internal void Prepare(VolumeCloudLayer layer, double time, float now)
        {
            if (layer != activeLayer)
            {
                Invalidate();
                ReleaseSnow();
                activeLayer = layer;
            }
            AdvanceTime(time, now);
        }

        public void Clear()
        {
            if (activeLayer != null || current >= 0 || pending || readable || syncReadable || syncFrame >= 0)
                Invalidate();
            ReleaseSnow();
            activeLayer = null;
            observedTime = double.NaN;
            ReleaseSynchronousReadback();
            syncFailed = false;
            if(textures[0]==null && textures[1]==null) return;
            for(int i=0;i<textures.Length;i++)
            {
                CloudNoise.DestroyTexture(textures[i]);
                textures[i]=null;
            }
        }

        // A body-fixed snow sheet must survive the camera-centred chart moving
        // or resetting. Two single-channel maps, no readback or screen-size RT.
        readonly RenderTexture[] snow=new RenderTexture[2];
        int snowIndex=-1;
        double snowTime;
        float nextSnow;
        internal RenderTexture SnowMap => snowIndex<0 ? null : snow[snowIndex];

        internal void ReleaseSnow()
        {
            if(snow[0]==null && snow[1]==null) return;
            snowIndex=-1;
            for(int i=0;i<snow.Length;i++)
            {
                if(snow[i]!=null) CloudNoise.DestroyTexture(snow[i]);
                snow[i]=null;
            }
        }

        void BakeSnow(CommandBuffer cb,Material material,PlanetView view,VolumeCloudLayer layer)
        {
            if(view.SnowSurface.x<=0 || view.Season.y<=0 || layer.Flat.Cirrus)
            {
                if(snow[0]!=null) ReleaseSnow();
                return;
            }
            float now=Time.realtimeSinceStartup;
            double elapsed=view.Time-snowTime;
            bool valid=snowIndex>=0 && elapsed>=0 && snow[snowIndex]!=null && snow[snowIndex].IsCreated();
            // A warp step can invalidate the moving rain chart without
            // invalidating cold, settled snow. Discard genuinely old seasons.
            double maxAge=layer.Flat.YearSeconds>0 ? layer.Flat.YearSeconds/8 : 86400;
            bool reset=!valid || elapsed>Math.Max(MaxTimeJump,maxAge);
            // Share the same map between near and far cameras, including on
            // pause. Bound real-time work even when the clock is accelerated.
            if(valid && (elapsed<12 || (Application.isPlaying && now<nextSnow))) return;
            int next=snowIndex==0 ? 1 : 0;
            if(snow[next]==null)
            {
                int size=view.RadiusKm>1600 ? 512 : 256;
                var format=SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RHalf)
                    ? RenderTextureFormat.RHalf : RenderTextureFormat.ARGB32;
                snow[next]=new RenderTexture(size,size,0,format,RenderTextureReadWrite.Linear)
                {
                    name="ReAtmo settled snow",wrapMode=TextureWrapMode.Clamp,
                    filterMode=FilterMode.Trilinear,hideFlags=HideFlags.HideAndDontSave,
                    useMipMap=true,autoGenerateMips=false
                };
            }
            var target=snow[next];
            if(!target.IsCreated() && !target.Create()) { ReleaseSnow(); return; }
            // The rain map can outlive a disabled or lost snow sheet. Its
            // old B channel must not override the newly seeded global cover
            // when the camera returns to the local chart at the same UT.
            if(reset && current>=0) Invalidate();
            bake.Clear();
            VolumeCloudPass.FillDensityLayer(bake,view,layer,bakeSettings);
            bake.SetMatrix(ShaderIds.RW_ToLayer,PlanetPasses.LayerMatrix(view,layer.Flat)*view.WorldToBody.transpose);
            bake.SetVector(ShaderIds.RW_Centre,new Vector4(0,0,0,view.RadiusKm));
            bake.SetVector(ShaderIds.RE_Season,view.Season);
            Vector3 light=view.WorldToBody.MultiplyVector(view.SunDir.normalized);
            bake.SetVector(ShaderIds.RW_SnowGlobe,new Vector4(light.x,light.y,light.z,target.width));
            // A new chart has no past observations. Seed only active snowfall,
            // then integrate precipitation and thaw in simulation seconds.
            bake.SetVector(ShaderIds.RW_Bake,new Vector4(reset ? 60 : (float)System.Math.Min(600,elapsed),0,reset ? 0 : 1,layer.ThicknessKm));
            if(!reset) bake.SetTexture(ShaderIds.RW_Previous,snow[snowIndex]);
            cb.SetRenderTarget(target);
            cb.DrawProcedural(Matrix4x4.identity,material,7,MeshTopology.Triangles,3,1,bake);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cb.GenerateMips(target);
            snowIndex=next;
            snowTime=view.Time;
            nextSnow=now+0.65f;
        }


        public void Bake(CommandBuffer cb, Material material, PlanetView view)
        {
            var layer=view.StormLayer;
            Prepare(layer, view.Time, Time.realtimeSinceStartup);
            if(layer==null || !layer.CoverageReady || !CloudNoise.IsValid || material.passCount<=7) return;
            BakeSnow(cb,material,view,layer);
            // The distant precipitation veil already reads the global layer.
            // Do not move the local chart or schedule readbacks for a map camera.
            if(view.Season.y>0 && view.Season.z>Mathf.Max(32,layer.BottomKm+layer.ThicknessKm+5))
            {
                view.RainMap=null;
                return;
            }
            Vector3 eye=view.WorldToBody.MultiplyVector(view.CameraPosKm);
            Vector3 anchor=eye.normalized*view.RadiusKm;
            float displacement = (anchor-centre).sqrMagnitude;
            // Two squares cannot overlap beyond the sum of their half-diagonals.
            // A tangent projection alone maps the antipode back to the centre.
            if (current >= 0 && (displacement > 2*Span*Span || Vector3.Dot(anchor,centre) <= 0))
                Invalidate();
            bool move=current<0 || displacement>8*8;
            bool reset=current<0;
            if(move || reset || !Application.isPlaying || Time.realtimeSinceStartup>=deadline)
            {
                int next=current==0 ? 1 : 0;
                if(textures[next]==null)
                {
                    var format=SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                        ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
                    textures[next]=new RenderTexture(Side,Side,0,format,RenderTextureReadWrite.Linear)
                    {
                        name="ReAtmo precipitation field",filterMode=FilterMode.Bilinear,
                        wrapMode=TextureWrapMode.Clamp,hideFlags=HideFlags.HideAndDontSave
                    };
                    textures[next].Create();
                }
                Vector3 oldCentre=centre, oldEast=east, oldNorth=north;
                if(move)
                {
                    centre=anchor;
                    east=Vector3.Cross(Mathf.Abs(anchor.normalized.y)>0.98f ? Vector3.right : Vector3.up,anchor).normalized;
                    north=Vector3.Cross(anchor.normalized,east);
                }

                bake.Clear();
                VolumeCloudPass.FillDensityLayer(bake,view,layer,bakeSettings);
                Matrix4x4 bodyToLayer=PlanetPasses.LayerMatrix(view,layer.Flat)*view.WorldToBody.transpose;
                bake.SetMatrix(ShaderIds.RW_ToLayer,bodyToLayer);
                bake.SetVector(ShaderIds.RW_Centre,new Vector4(centre.x,centre.y,centre.z,view.RadiusKm));
                bake.SetVector(ShaderIds.RW_BakeEast,east*Span);
                bake.SetVector(ShaderIds.RW_BakeNorth,north*Span);
                if(view.Terrain!=null)
                {
                    // Reproject the ground height patch into the moving storm
                    // chart, in body coordinates. Do not move snow with clouds.
                    Vector3 tx=view.WorldToBody.MultiplyVector(view.TerrainEast);
                    Vector3 ty=view.WorldToBody.MultiplyVector(view.TerrainNorth);
                    bake.SetVector(ShaderIds.RW_HeightX,new Vector4(tx.x,tx.y,tx.z,view.TerrainEast.w+Vector3.Dot(centre-eye,tx)));
                    bake.SetVector(ShaderIds.RW_HeightY,new Vector4(ty.x,ty.y,ty.z,view.TerrainNorth.w+Vector3.Dot(centre-eye,ty)));
                    bake.SetTexture(ShaderIds.RV_Terrain,view.Terrain);
                    bake.SetVector(ShaderIds.RV_Relief,view.TerrainRelief);
                }
                bake.SetVector(ShaderIds.RE_Season,view.Season);
                Vector3 light=view.WorldToBody.MultiplyVector(view.SunDir.normalized);
                bake.SetVector(ShaderIds.RW_SnowGlobe,new Vector4(light.x,light.y,light.z,0));
                bake.SetVector(ShaderIds.RW_Thermal,new Vector4(view.Terrain!=null?1:0,view.SnowSurface.w,
                    view.GroundKelvin,Mathf.Clamp01(Vector3.Dot(view.SunDir,view.CameraPosKm.normalized))));
                // Returning from orbit can start a new chart. Seed its cold
                // ground from the body-fixed cover rather than starting dry.
                bool seed=reset && SnowMap!=null;
                bake.SetVector(ShaderIds.RW_Bake,new Vector4(reset ? 0 : Mathf.Clamp((float)(view.Time-lastTime),0f,120f),
                    view.FreezeFraction,seed ? -1 : reset ? 0 : 1, layer.ThicknessKm));
                if(seed) bake.SetTexture(ShaderIds.RW_Previous,SnowMap);
                if(!reset)
                {
                    if(move && SnowMap!=null)
                    {
                        // Fresh edges of a recentered local chart inherit
                        // settled snow from the same body-fixed sheet.
                        bake.SetTexture(ShaderIds.RW_Settled,SnowMap);
                        bake.SetFloat(ShaderIds.RW_HasSettled,1);
                    }
                    bake.SetTexture(ShaderIds.RW_Previous,textures[current]);
                    bake.SetVector(ShaderIds.RW_PreviousEast,ChartAxis(oldEast,centre-oldCentre));
                    bake.SetVector(ShaderIds.RW_PreviousNorth,ChartAxis(oldNorth,centre-oldCentre));
                }
                cb.SetRenderTarget(textures[next]);
                cb.DrawProcedural(Matrix4x4.identity,material,7,MeshTopology.Triangles,3,1,bake);
                current=next;
                lastTime=view.Time;
                deadline=Time.realtimeSinceStartup+0.65f;
                if(SystemInfo.supportsAsyncGPUReadback && !pending)
                {
                    pending=true;
                    sentCentre=centre;
                    sentEast=east;
                    sentNorth=north;
                    sentLayer=layer;
                    sentTime=view.Time;
                    sentAt=Time.realtimeSinceStartup;
                    Request(cb, generation);
                }
                else if (syncDemand)
                    StageSynchronousReadback(cb, textures[current], centre, east, north, view.Time,
                        Time.frameCount, Time.realtimeSinceStartup, layer);
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }

            Matrix4x4 toWorld=view.WorldToBody.transpose;
            Vector3 offset=eye-centre;
            Vector4 x=ChartAxis(east,offset), y=ChartAxis(north,offset);
            Vector3 xAxis=toWorld.MultiplyVector(east)/Span, yAxis=toWorld.MultiplyVector(north)/Span;
            view.RainEast=new Vector4(xAxis.x,xAxis.y,xAxis.z,x.w);
            view.RainNorth=new Vector4(yAxis.x,yAxis.y,yAxis.z,y.w);
            view.RainMap=textures[current];
        }

        static Vector4 ChartAxis(Vector3 tangent,Vector3 offset)
        {
            Vector3 axis=tangent/Span;
            return new Vector4(axis.x,axis.y,axis.z,0.5f+Vector3.Dot(offset,axis));
        }

        void Request(CommandBuffer cb, int ticket)
        {
            cb.RequestAsyncReadback(textures[current],0,TextureFormat.RGBA32,request => Complete(request, ticket));
        }

        void Complete(AsyncGPUReadbackRequest request, int ticket)
        {
            if (ticket != generation || !pending) return;
            pending=false;
            if (request.hasError || !Fresh(observedTime, Time.realtimeSinceStartup, sentTime, sentAt))
            {
                readable = false;
                sampledLayer = null;
                return;
            }
            request.GetData<Color32>().CopyTo(sample);
            sampleCentre=sentCentre;
            sampleEast=sentEast;
            sampleNorth=sentNorth;
            readable=true;
            Stamp(sentLayer, sentTime, sentAt);
        }

        // Call from the scene update before rendering. Clear the field on a body change,
        // even if the next camera has not yet populated the new body's weather.
        public void UpdateSynchronousReadback(bool localDemand, double universalTime)
        {
            if (!localDemand && !syncDemand && !syncFailed) return;
            UpdateSynchronousReadback(localDemand && !SystemInfo.supportsAsyncGPUReadback &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore,
                universalTime, Time.frameCount, Time.realtimeSinceStartup);
        }

        internal void UpdateSynchronousReadback(bool localDemand, double universalTime, int frame, float now)
        {
            if (!localDemand)
            {
                ReleaseSynchronousReadback();
                syncFailed = false;
                return;
            }
            if (syncFailed) return;
            syncDemand = true;
            AdvanceTime(universalTime, now);
            if (syncFrame < 0 || frame <= syncFrame) return;
            syncFrame = -1;
            if (syncGeneration != generation || !Fresh(universalTime, now, syncTime, syncRecordedAt) ||
                staging == null || !staging.IsCreated()) return;

            RenderTexture previous = RenderTexture.active;
            string failure = null;
            try
            {
                RenderTexture.active = staging;
                readback.ReadPixels(new Rect(0, 0, Side, Side), 0, 0, false);
                readback.GetRawTextureData<Color32>().CopyTo(sample);
                sampleCentre = syncCentre;
                sampleEast = syncEast;
                sampleNorth = syncNorth;
                syncReadable = true;
                Stamp(syncLayer, syncTime, syncRecordedAt);
            }
            catch (Exception exception)
            {
                failure = exception.Message;
            }
            finally
            {
                RenderTexture.active = previous;
            }
            if (failure != null) DisableSynchronousReadback(failure);
        }

        internal bool StageSynchronousReadback(CommandBuffer cb, RenderTexture source, Vector3 chartCentre,
            Vector3 chartEast, Vector3 chartNorth, double universalTime, int frame, float now, VolumeCloudLayer layer = null)
        {
            if (!syncDemand || syncFailed || syncFrame >= 0 || now < nextSync) return false;
            if (staging == null)
            {
                try
                {
                    if (!SystemInfo.IsFormatSupported(SyncFormat, FormatUsage.Render) ||
                        !SystemInfo.IsFormatSupported(SyncFormat, FormatUsage.Sample))
                        throw new InvalidOperationException("linear RGBA8 is unavailable");
                    staging = new RenderTexture(new RenderTextureDescriptor(Side, Side)
                    {
                        graphicsFormat = SyncFormat, depthBufferBits = 0, msaaSamples = 1,
                        useMipMap = false, autoGenerateMips = false
                    }) { name = "ReAtmo storm readback staging", hideFlags = HideFlags.HideAndDontSave };
                    readback = new Texture2D(Side, Side, SyncFormat, TextureCreationFlags.None)
                        { name = "ReAtmo storm readback pixels", hideFlags = HideFlags.HideAndDontSave };
                    if (!staging.Create() || staging.graphicsFormat != SyncFormat || readback.graphicsFormat != SyncFormat)
                        throw new InvalidOperationException("could not match linear RGBA8 readback formats");
                }
                catch (Exception exception)
                {
                    DisableSynchronousReadback(exception.Message);
                    return false;
                }
            }

            if (!staging.IsCreated() && !staging.Create())
            {
                DisableSynchronousReadback("could not recreate the staging texture");
                return false;
            }
            cb.Blit(source, staging);
            syncFrame = frame;
            syncGeneration = generation;
            syncCentre = chartCentre;
            syncEast = chartEast;
            syncNorth = chartNorth;
            syncLayer = layer;
            syncTime = universalTime;
            syncRecordedAt = now;
            nextSync = now + SyncInterval;
            return true;
        }

        void DisableSynchronousReadback(string reason)
        {
            ReleaseSynchronousReadback();
            syncFailed = true;
            Debug.LogWarning("[ReAtmo] Synchronous storm readback unavailable: " + reason);
        }

        void ReleaseSynchronousReadback()
        {
            if (syncReadable) sampledLayer = null;
            syncLayer = null;
            syncDemand = syncReadable = false;
            syncFrame = -1;
            nextSync = 0;
            CloudNoise.DestroyTexture(staging);
            staging = null;
            if (readback != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(readback);
                else UnityEngine.Object.DestroyImmediate(readback);
                readback = null;
            }
        }

        // Public samples can also arrive between camera updates. The GL path
        // uses the explicit update clock, async requests use the engine clock.
        bool CanSample(Vector3 point) => (readable || syncReadable) &&
            Vector3.Dot(point, sampleCentre) > 0 &&
            (!readable || Fresh(observedTime, Time.realtimeSinceStartup, sampledTime, sampledAt));

        public Vector4 Sample(Vector3 point)
        {
            if (!CanSample(point)) return Vector4.zero;
            Vector3 rel=point-sampleCentre;
            float u=(Vector3.Dot(rel,sampleEast)/Span+0.5f)*Side-0.5f;
            float v=(Vector3.Dot(rel,sampleNorth)/Span+0.5f)*Side-0.5f;
            int x=Mathf.FloorToInt(u), y=Mathf.FloorToInt(v);
            if(x<0 || y<0 || x>=Side-1 || y>=Side-1) return Vector4.zero;
            int a=y*Side+x;
            return Vector4.Lerp(Vector4.Lerp(AsVector(sample[a]),AsVector(sample[a+1]),u-x),
                Vector4.Lerp(AsVector(sample[a+Side]),AsVector(sample[a+Side+1]),u-x),v-y);
        }

        // Compare optical depth with four points 4.5 km away. Every
        // bilinear footprint must fit, or a chart edge could resemble a core.
        internal float DepthContrast(Vector3 point, float depth)
        {
            if (!CanSample(point)) return 0;
            Vector3 rel = point - sampleCentre;
            return DepthContrast(sample, (Vector3.Dot(rel,sampleEast)/Span+0.5f)*Side-0.5f,
                (Vector3.Dot(rel,sampleNorth)/Span+0.5f)*Side-0.5f, depth);
        }

        internal static float DepthContrast(Color32[] chart, float u, float v, float depth)
        {
            const int step = 3;
            if (!(u >= step && v >= step && u < Side-1-step && v < Side-1-step)) return 0;
            int x = (int)u, y = (int)v, i = y*Side+x;
            float a = u-x, b = v-y;
            float Alpha(int k) => Mathf.Lerp(Mathf.Lerp(chart[k].a,chart[k+1].a,a),
                Mathf.Lerp(chart[k+Side].a,chart[k+Side+1].a,a),b);
            return depth - (Alpha(i-step)+Alpha(i+step)+Alpha(i-step*Side)+Alpha(i+step*Side))/(4*255f);
        }

        public bool DropDrawRequired(Vector3 eye)
        {
            if(!readable || !CanSample(eye)) return true;
            Vector3 p=eye-sampleCentre;
            int x=Mathf.RoundToInt((Vector3.Dot(p,sampleEast)/Span+0.5f)*Side-0.5f);
            int y=Mathf.RoundToInt((Vector3.Dot(p,sampleNorth)/Span+0.5f)*Side-0.5f);
            // A ground-level shower can be up to about 1.3 km downwind
            // of the parent column. Check the neighbouring texels too.
            if (x < 1 || y < 1 || x >= Side-1 || y >= Side-1) return true;
            for(int j=y-1;j<=y+1;j++)
                for(int i=x-1;i<=x+1;i++)
                    if(sample[j*Side+i].r>5) return true;
            return false;
        }

        static Vector4 AsVector(Color32 c)
        {
            return new Vector4(c.r,c.g,c.b,c.a)/255f;
        }
    }
}
