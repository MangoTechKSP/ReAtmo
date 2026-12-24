using System;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    // -executeMethod ReAtmo.EditorTools.SolarPenumbraTest.Run
    public static class SolarPenumbraTest
    {
        public static void Run()
        {
            const int size = 513;
            var old = RenderTexture.active;
            var target = new RenderTexture(size,1,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size,1,TextureFormat.RGBAFloat,false,true);
            var lens = new Material(Shader.Find("Hidden/ReAtmo/Test/SolarPenumbra"));
            var obj = new GameObject("Horizon");
            var camera = obj.AddComponent<Camera>();
            camera.enabled = false;
            var cb = new CommandBuffer();
            bool ok = false;
            try
            {
                target.Create();
                int total = 0;
                double error=0, oldError=0;
                foreach(float ground in new[]{150f,600f,1500f,6371f,10000f})
                foreach(float height in new[]{0f,.01f,.1f})
                foreach(float sun in new[]{.00015f,.00465f,.0192f,.04f})
                {
                    float r=ground*(1+height);
                    float sinH=ground/r;
                    float centre=-Mathf.Sqrt(Mathf.Max(0,1-sinH*sinH));
                    float extent=1.3f*sinH*sun;
                    var view=new PlanetView { Name="Horizon probe", RadiusKm=ground, CameraPosKm=Vector3.up*r };
                    Color[] reference=null;
                    for (int pass=0;pass<3;pass++)
                    {
                        view.SunDiscRadius = pass==2 ? 0 : sun;
                        view.GloryFallbackDiscRadius=pass==2 ? sun : 0;
                        PlanetPasses.FillCommon(view,camera,new PassSettings { CloudCorona=pass==1 });
                        PlanetPasses.block.SetVector("_TestSun",new Vector4(r,centre,extent,0));
                        cb.Clear();
                        cb.SetRenderTarget(target);
                        cb.DrawProcedural(Matrix4x4.identity,lens,0,MeshTopology.Triangles,3,1,PlanetPasses.block);
                        Graphics.ExecuteCommandBuffer(cb);
                        RenderTexture.active=target;
                        pixels.ReadPixels(new Rect(0,0,size,1),0,0);
                        Color[] curve=pixels.GetPixels();
                        float last=-1;
                        for(int i=0;i<size;i++)
                        {
                            Color p=curve[i];
                            if(!(p.r>=last-.00001f && p.r<=1 && p.r>=0 && Mathf.Abs(p.b-sun)<1e-7f))
                                throw new Exception("Invalid or non-monotonic limb at "+i+" sun "+sun+" pixel "+p);
                            if(reference!=null && reference[i].r!=p.r)
                                throw new Exception("Corona switch or distant-camera fallback changed the shadow");
                            last=p.r;
                            // Use the rounded ratio from the shader to isolate
                            // the shape from sub-metre radius quantization.
                            double separation=Math.Acos(Math.Max(-1,Math.Min(1,-p.g)));
                            double exact=SunFlarePass.DiscVisibility(separation,Math.Asin(sun),Math.Asin(sinH));
                            double baseLine=Mathf.SmoothStep(0,1,Mathf.InverseLerp(-.0046f,.0046f,p.g-centre));
                            oldError=Math.Max(oldError,Math.Abs(baseLine-exact));
                            error=Math.Max(error,Math.Abs(p.r-exact));
                            total++;
                        }
                        if(curve[0].r>1e-5f || curve[size-1].r<.99999f || Mathf.Abs(curve[size/2].r-.5f)>.003f)
                            throw new Exception("Incorrect contact or centre");
                        reference=curve;
                    }
                }
                Debug.Log("[PenumbraTest] "+SystemInfo.graphicsDeviceType+" samples="+total+
                    " max error="+error+" fixed-width error="+oldError);
                if(!(error<.014 && oldError>.3)) throw new Exception("Solar contact tolerance");
                ok=true;
            }
            catch(Exception e){ Debug.LogException(e); }
            finally
            {
                RenderTexture.active=old;
                cb.Release();
                Object.DestroyImmediate(obj);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(lens);
            }
            if(Application.isBatchMode) EditorApplication.Exit(ok?0:1);
        }
    }
}
