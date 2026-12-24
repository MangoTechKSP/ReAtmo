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
        int current=-1, generation, sentGeneration;
        bool pending, readable;
        Vector3 centre, east, north;
        Vector3 sampleCentre, sampleEast, sampleNorth, sentCentre, sentEast, sentNorth;
        double lastTime;
        float deadline;

        VolumeCloudLayer sentLayer, syncLayer, sampledLayer;
        double sentTime, sampledTime;
        float sentAt, sampledAt;
        internal int ChartVersion { get; private set; }

        // Only newly scheduled funnels require a fresh, identified chart.
        // Keep Sample and DropDrawRequired unchanged for all other consumers.
        // The chart can move 8 km between bakes, the camera up to 11 km
        // vertically. Reject distant charts before projecting onto the plane.
        internal bool Recent(VolumeCloudLayer layer, double time, float now, Vector3 eye)
        {
            return (readable || syncReadable) && layer != null && layer == sampledLayer &&
                time >= sampledTime && time - sampledTime <= 12 &&
                now >= sampledAt && now - sampledAt <= SyncMaxAge &&
                (eye-sampleCentre).sqrMagnitude <= 18*18;
        }

        void Stamp(VolumeCloudLayer layer, double time, float now)
        {
            sampledLayer = layer;
            sampledTime = time;
            sampledAt = now;
            ChartVersion++;
        }

        const float SyncInterval = 1.5f, SyncMaxAge = 4f;
        const double SyncMaxTimeJump = 120;
        const GraphicsFormat SyncFormat = GraphicsFormat.R8G8B8A8_UNorm;
        RenderTexture staging;
        Texture2D readback;
        bool syncDemand, syncReadable, syncFailed;
        int syncFrame = -1, syncGeneration;
        Vector3 syncCentre, syncEast, syncNorth;
        double syncTime, lastSyncTime;
        float syncRecordedAt, lastSyncRecordedAt, nextSync;

        public void Clear()
        {
            sentLayer = sampledLayer = null;
            ReleaseSynchronousReadback();
            syncFailed = false;
            if(current<0 && textures[0]==null && textures[1]==null) return;
            for(int i=0;i<textures.Length;i++)
            {
                CloudNoise.DestroyTexture(textures[i]);
                textures[i]=null;
            }
            current=-1;
            readable=false;
            generation++;
            deadline=0;
        }

        public void Bake(CommandBuffer cb, Material material, PlanetView view)
        {
            var layer=view.StormLayer;
            if(layer==null || !layer.CoverageReady || !CloudNoise.IsValid || material.passCount<=7) return;
            Vector3 eye=view.WorldToBody.MultiplyVector(view.CameraPosKm);
            Vector3 anchor=eye.normalized*view.RadiusKm;
            bool move=current<0 || (anchor-centre).sqrMagnitude>8*8;
            bool reset=current<0 || view.Time<lastTime;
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
                VolumeCloudPass.FillLayer(bake,view,layer,bakeSettings);
                Matrix4x4 bodyToLayer=PlanetPasses.LayerMatrix(view,layer.Flat)*view.WorldToBody.transpose;
                bake.SetMatrix("_RW_ToLayer",bodyToLayer);
                bake.SetVector("_RW_Centre",new Vector4(centre.x,centre.y,centre.z,view.RadiusKm));
                bake.SetVector("_RW_BakeEast",east*Span);
                bake.SetVector("_RW_BakeNorth",north*Span);
                if(view.Terrain!=null)
                {
                    // Reproject the ground height patch into the moving storm
                    // chart, in body coordinates. Do not move snow with clouds.
                    Vector3 tx=view.WorldToBody.MultiplyVector(view.TerrainEast);
                    Vector3 ty=view.WorldToBody.MultiplyVector(view.TerrainNorth);
                    bake.SetVector("_RW_HeightX",new Vector4(tx.x,tx.y,tx.z,view.TerrainEast.w+Vector3.Dot(centre-eye,tx)));
                    bake.SetVector("_RW_HeightY",new Vector4(ty.x,ty.y,ty.z,view.TerrainNorth.w+Vector3.Dot(centre-eye,ty)));
                    bake.SetTexture("_RV_Terrain",view.Terrain);
                    bake.SetVector("_RV_Relief",view.TerrainRelief);
                }
                bake.SetVector("_RE_Season",view.Season);
                bake.SetVector("_RW_Thermal",new Vector4(view.Terrain!=null?1:0,view.SnowSurface.w,
                    view.GroundKelvin,Mathf.Clamp01(Vector3.Dot(view.SunDir,view.CameraPosKm.normalized))));
                bake.SetVector("_RW_Bake",new Vector4(reset ? 0 : Mathf.Clamp((float)(view.Time-lastTime),0f,120f),
                    view.FreezeFraction,reset ? 0 : 1, layer.ThicknessKm));
                if(!reset)
                {
                    bake.SetTexture("_RW_Previous",textures[current]);
                    bake.SetVector("_RW_PreviousEast",ChartAxis(oldEast,centre-oldCentre));
                    bake.SetVector("_RW_PreviousNorth",ChartAxis(oldNorth,centre-oldCentre));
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
                    sentGeneration=generation;
                    sentLayer=layer;
                    sentTime=view.Time;
                    sentAt=Time.realtimeSinceStartup;
                    cb.RequestAsyncReadback(textures[current],0,TextureFormat.RGBA32,Complete);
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

        void Complete(AsyncGPUReadbackRequest request)
        {
            pending=false;
            if(sentGeneration!=generation) return;
            if(request.hasError) { sampledLayer=null; return; }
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
            if (syncReadable && (universalTime < lastSyncTime || universalTime - lastSyncTime > SyncMaxTimeJump ||
                now - lastSyncRecordedAt > SyncMaxAge)) syncReadable = false;
            if (syncFrame < 0 || frame <= syncFrame) return;
            syncFrame = -1;
            if (syncGeneration != generation || universalTime < syncTime || universalTime - syncTime > SyncMaxTimeJump ||
                now - syncRecordedAt > SyncMaxAge || staging == null || !staging.IsCreated()) return;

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
                lastSyncTime = syncTime;
                lastSyncRecordedAt = syncRecordedAt;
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

        public Vector4 Sample(Vector3 point)
        {
            if(!readable && !syncReadable) return Vector4.zero;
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
            if(!readable) return true;
            Vector3 p=eye-sampleCentre;
            int x=Mathf.RoundToInt((Vector3.Dot(p,sampleEast)/Span+0.5f)*Side-0.5f);
            int y=Mathf.RoundToInt((Vector3.Dot(p,sampleNorth)/Span+0.5f)*Side-0.5f);
            // A ground-level shower can be up to about 1.3 km downwind
            // of the parent column. Check the neighbouring texels too.
            for(int j=Mathf.Max(0,y-1);j<=Mathf.Min(Side-1,y+1);j++)
                for(int i=Mathf.Max(0,x-1);i<=Mathf.Min(Side-1,x+1);i++)
                    if(sample[j*Side+i].r>5) return true;
            return false;
        }

        static Vector4 AsVector(Color32 c)
        {
            return new Vector4(c.r,c.g,c.b,c.a)/255f;
        }
    }
}
