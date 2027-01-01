using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    [System.Flags]
    internal enum CloudHistoryOptics { None = 0, IceHalo = 1, IcePillars = 2, Corona = 4, Glory = 8, Pressure = 16, Clearance = 32, TerrainShadows = 64, ScaledRelief = 128, Lightning = 256, TerrainLift = 512, MountainClouds = 1024 }

    // One local camera, one volume. The write pair replaces the transient MRTs.
    // The optional native grid keeps full-size buffers and resolves a packed march.
    public sealed class CloudHistory
    {
        readonly RenderTexture[] buffers = new RenderTexture[4];
        int previous, lastFrame = -100;
        Texture cityAtlas, cityDistricts;
        Camera camera;
        VolumeCloudLayer layer;
        Matrix4x4 projection, worldToLayer;
        Vector3 cameraPos, sun, reflector;
        Vector4 sunlight, reflectedLight;
        Quaternion rotation;
        double time;
        Matrix4x4 previousLens;
        int coverageRevision;
        CloudHistoryOptics previousOptics;
        public int Bytes { get; private set; }
        public bool Reused { get; private set; }
        internal int Visit { get; private set; }
        internal bool InMotion { get; private set; }
        private int lastCycle;
        public RenderTexture Light => buffers[previous];
        public RenderTexture Moments => buffers[previous+1];

        RenderTexture shaft;
        Vector3 shaftEye, shaftSun;
        double shaftTime;
        int shaftAge;
        float shaftWork;
        int shaftFrame;

        internal static bool ReuseSolar(int age, double elapsed, float shiftSquared, Vector3 before, Vector3 now)
        {
            // SolarAxes switches basis at the pole. A tiny sun movement there
            // can rotate the entire texture, even with a stationary observer.
            return age<3 && System.Math.Abs(elapsed)<0.08 && shiftSquared<0.0001f &&
                (before-now).sqrMagnitude<1e-8f && (Mathf.Abs(before.y)<0.95f)==(Mathf.Abs(now.y)<0.95f);
        }

        // Solar projection is independent of camera orientation. Reuse for at
        // most four draws, with tighter bounds than a quarter of a shadow texel.
        internal RenderTexture SolarMap(int size, RenderTextureFormat format, float work, out bool refresh)
        {
            refresh=true;
            if (shaft==null || shaft.width!=size || shaft.format!=format || !shaft.IsCreated())
            {
                CloudNoise.DestroyTexture(shaft);
                shaft=new RenderTexture(size,size,0,format,RenderTextureReadWrite.Linear) {
                    name="ReAtmo solar history",filterMode=FilterMode.Bilinear,
                    wrapMode=TextureWrapMode.Clamp,hideFlags=HideFlags.HideAndDontSave };
                if (!shaft.Create()) { CloudNoise.DestroyTexture(shaft); shaft=null; return null; }
            }
            else if (Reused && work==shaftWork && lastFrame==shaftFrame+shaftAge+1 &&
                ReuseSolar(shaftAge,time-shaftTime,(shaftEye-cameraPos).sqrMagnitude,shaftSun,sun))
            {
                shaftAge++;
                refresh=false;
                return shaft;
            }
            shaftFrame=lastFrame; shaftAge=0; shaftEye=cameraPos; shaftSun=sun; shaftTime=time; shaftWork=work;
            return shaft;
        }

        public void Release()
        {
            CloudNoise.DestroyTexture(shaft);
            shaft=null;
            for (int i=0;i<4;i++)
            {
                CloudNoise.DestroyTexture(buffers[i]);
                buffers[i] = null;
            }
            cityAtlas = cityDistricts = null;
            camera = null;
            layer = null;
            Bytes = 0;
            lastFrame = -100;
            Reused = false;
        }

        public bool Begin(PlanetView pv, Camera cam, VolumeCloudLayer current, int w, int h, MaterialPropertyBlock block)
            => Begin(pv, cam, current, w, h, block, CloudHistoryOptics.None);

        internal bool Begin(PlanetView pv, Camera cam, VolumeCloudLayer current, int w, int h, MaterialPropertyBlock block, CloudHistoryOptics optics, bool lowBudget=false, int cycle=0, bool fullCapture=false)
        {
            bool wide = VolumeCloudPass.WideMoments(pv);
            var format = wide ? RenderTextureFormat.RGFloat : RenderTextureFormat.RGHalf;
            long bytes = (long)w*h*(wide ? 32 : 24);
            if (bytes > (cycle>0 ? 128 : 32)*1024*1024 || !SystemInfo.SupportsRenderTextureFormat(format))
            { Release(); return false; }
            if (Light == null || Light.width != w || Light.height != h || !Light.IsCreated() || !Moments.IsCreated() || Moments.format != format ||
                !buffers[2-previous].IsCreated() || !buffers[3-previous].IsCreated())
            {
                Release();
                for (int i=0; i<4; i++)
                {
                    buffers[i] = new RenderTexture(w,h,0,i%2==0 ? RenderTextureFormat.ARGBHalf : format, RenderTextureReadWrite.Linear)
                    {
                        name="ReAtmo cloud history", filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp,
                        hideFlags=HideFlags.HideAndDontSave
                    };
                    if (!buffers[i].Create()) { Release(); return false; }
                }
                Bytes=(int)bytes;
            }
            Matrix4x4 frame = PlanetPasses.LayerMatrix(pv,current.Flat);
            Matrix4x4 delta = worldToLayer.transpose * frame;
            Vector3 move = delta.MultiplyVector(pv.CameraPosKm) - cameraPos;
            int index = Application.isPlaying ? Time.frameCount : lastFrame+1;
            Matrix4x4 lens = cam.projectionMatrix;
            float lensChange = camera==cam && previousLens.m11!=0
                ? Mathf.Abs(Mathf.Log(Mathf.Abs(lens.m11/previousLens.m11))) : 1;
            Vector4 incomingSunlight = pv.SunColor;
            incomingSunlight.w = 0; // The volume march uses only solar RGB.
            Vector3 incomingReflector = pv.ReflectorDirection;
            float turn = Quaternion.Angle(rotation,cam.transform.rotation);
            InMotion = turn>0.04f || move.sqrMagnitude>0.000004f || lensChange>0.0005f;
            Reused = !fullCapture && cycle==lastCycle && previousOptics==optics && camera==cam && layer==current && index==lastFrame+1
                && System.Math.Abs(time-pv.Time)<0.5 && turn<8
                && lensChange<0.32f && coverageRevision==current.CoverageRevision && move.sqrMagnitude<0.25f && Vector3.Dot(sun,pv.SunDir)>0.999f
                && SimilarLight(sunlight,incomingSunlight) && SimilarLight(reflectedLight,pv.ReflectedLight)
                && (pv.ReflectedLight.w<=0 || Vector3.Dot(reflector,incomingReflector)>0.999f);
            // A toggled provider cannot leave a ghost on the next 64 frames.
            Reused &= ReferenceEquals(cityAtlas,pv.Cities.Atlas) && ReferenceEquals(cityDistricts,pv.Cities.Districts);
            cityAtlas=pv.Cities.Atlas;
            cityDistricts=pv.Cities.Districts;
            if (cycle>0 && Reused && pv.CloudShocks)
            {
                VolumeCloudPass.ShockOverlap(pv,current,out float bow,out float pulse);
                if (bow>0 || pulse>0) Reused=false;
            }
            if (cycle>0 && (lensChange>0.04f || turn>2f || move.sqrMagnitude>0.01f ||
                System.Math.Abs(time-pv.Time)>0.12 || pv.CloudStroke.w>0))
                Reused=false;
            if (!Reused) shaftAge=4;
            lastCycle=cycle;
            Visit=Reused ? (Visit+1)&63 : 0;
            if (Reused)
            {
                block.SetMatrix(ShaderIds.RV_Previous, projection * Matrix4x4.Translate(move) * delta);
                block.SetVector(ShaderIds.RV_CameraDelta, delta.transpose.MultiplyVector(move));
                block.SetTexture(ShaderIds.RV_LastLight,Light);
                block.SetTexture(ShaderIds.RV_LastMoments,Moments);
            }
            // History filters radiance, never the location of the next density sample.
            // A ray that misses a thin cloud is discarded before it can reuse history.
            float weight=lowBudget ? 0.78f : 0.66f;
            // Native interleave resolves history once, after the packed march.
            block.SetVector(ShaderIds.RV_Temporal, new Vector4(Reused && cycle==0 ? 1 : 0,
                Reused ? Mathf.Lerp(weight, 0.15f, Mathf.InverseLerp(0.004f, 0.085f, lensChange)) : 0,
                0, 0));
            previous=2-previous;
            var view=cam.worldToCameraMatrix;
            view.m03=view.m13=view.m23=0;
            projection=lens*view;
            previousLens=lens; coverageRevision=current.CoverageRevision; previousOptics=optics;
            camera=cam; layer=current; worldToLayer=frame; cameraPos=pv.CameraPosKm;
            lastFrame=index; time=pv.Time; rotation=cam.transform.rotation; sun=pv.SunDir;
            sunlight=incomingSunlight; reflectedLight=pv.ReflectedLight; reflector=incomingReflector;
            return true;
        }

        static bool SimilarLight(Vector4 before, Vector4 after)
        {
            float change = (before-after).sqrMagnitude;
            // A change of two percent already moves beyond the useful history for a sudden eclipse.
            return change == 0 || change <= 0.0004f * Mathf.Max(before.sqrMagnitude,after.sqrMagnitude);
        }
    }
}
