using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    [System.Flags]
    internal enum CloudHistoryOptics { None = 0, IceHalo = 1, IcePillars = 2, Corona = 4, Glory = 8, Pressure = 16, Clearance = 32, TerrainShadows = 64, ScaledRelief = 128, Lightning = 256, TerrainLift = 512, MountainClouds = 1024 }

    // One local camera, one volume. The write pair replaces the transient MRTs.
    // No full-resolution history, no separate colour copy or extra resolve pass.
    public sealed class CloudHistory
    {
        readonly RenderTexture[] buffers = new RenderTexture[4];
        int previous, lastFrame = -100;
        Camera camera;
        VolumeCloudLayer layer;
        Matrix4x4 projection, worldToLayer;
        Vector3 cameraPos, sun, reflector;
        Vector4 sunlight, reflectedLight;
        Quaternion rotation;
        double time;
        Matrix4x4 previousLens;
        double coveragePhase;
        CloudHistoryOptics previousOptics;
        public int Bytes { get; private set; }
        public bool Reused { get; private set; }
        public RenderTexture Light => buffers[previous];
        public RenderTexture Moments => buffers[previous+1];

        public void Release()
        {
            for (int i=0;i<4;i++)
            {
                CloudNoise.DestroyTexture(buffers[i]);
                buffers[i] = null;
            }
            camera = null;
            layer = null;
            Bytes = 0;
            lastFrame = -100;
            Reused = false;
        }

        public bool Begin(PlanetView pv, Camera cam, VolumeCloudLayer current, int w, int h, MaterialPropertyBlock block)
            => Begin(pv, cam, current, w, h, block, CloudHistoryOptics.None);

        internal bool Begin(PlanetView pv, Camera cam, VolumeCloudLayer current, int w, int h, MaterialPropertyBlock block, CloudHistoryOptics optics)
        {
            bool wide = VolumeCloudPass.WideMoments(pv);
            var format = wide ? RenderTextureFormat.RGFloat : RenderTextureFormat.RGHalf;
            long bytes = (long)w*h*(wide ? 32 : 24);
            if (bytes > 32*1024*1024 || !SystemInfo.SupportsRenderTextureFormat(format))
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
            Reused = previousOptics==optics && camera==cam && layer==current && index==lastFrame+1
                && System.Math.Abs(time-pv.Time)<0.5 && Quaternion.Angle(rotation,cam.transform.rotation)<8
                && lensChange<0.32f && coveragePhase==current.BakedPhase && move.sqrMagnitude<0.25f && Vector3.Dot(sun,pv.SunDir)>0.999f
                && SimilarLight(sunlight,incomingSunlight) && SimilarLight(reflectedLight,pv.ReflectedLight)
                && (pv.ReflectedLight.w<=0 || Vector3.Dot(reflector,incomingReflector)>0.999f);
            if (Reused)
            {
                block.SetMatrix("_RV_Previous", projection * Matrix4x4.Translate(move) * delta);
                block.SetVector("_RV_CameraDelta", delta.transpose.MultiplyVector(move));
                block.SetTexture("_RV_LastLight",Light);
                block.SetTexture("_RV_LastMoments",Moments);
            }
            // Reproject changes in focal length as well as camera motion.
            block.SetVector("_RV_Temporal", new Vector4(Reused ? 1 : 0,
                Reused ? Mathf.Lerp(0.66f, 0.15f, Mathf.InverseLerp(0.004f, 0.085f, lensChange)) : 0,
                Reused ? Mathf.Repeat((index & 63) * 0.61803399f, 1f) : 0f, 0));
            previous=2-previous;
            var view=cam.worldToCameraMatrix;
            view.m03=view.m13=view.m23=0;
            projection=lens*view;
            previousLens=lens; coveragePhase=current.BakedPhase; previousOptics=optics;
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
