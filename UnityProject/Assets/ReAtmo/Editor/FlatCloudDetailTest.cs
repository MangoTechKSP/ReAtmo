using System;
using System.IO;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    // -executeMethod ReAtmo.EditorTools.FlatCloudDetailTest.Run
    public static class FlatCloudDetailTest
    {
        public static void Run()
        {
            const int w = 321, h = 193;
            bool ok = false;
            var previous = RenderTexture.active;
            var go = new GameObject("Flat cloud optics");
            var cam = go.AddComponent<Camera>();
            var cb = new CommandBuffer { name = "Flat cloud detail" };
            var target = new RenderTexture(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            var chart = new RenderTexture(64,64,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var read = new Texture2D(w,h,TextureFormat.RGBAFloat,false,true);
            var image = new Texture2D(w,h,TextureFormat.RGB24,false,true);
            Material flat = null;
            try
            {
                string output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output = Path.Combine(Application.dataPath,"../../build/render-test");
                Directory.CreateDirectory(output);
                flat = new Material(Shader.Find(PlanetPasses.FlatCloudShader));
                cam.enabled = false;
                cam.allowHDR = true;
                cam.allowMSAA = false;
                cam.cullingMask = 0;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.fieldOfView = 43;
                cam.targetTexture = target;
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                chart.Create();
                RenderTexture.active = chart;
                GL.Clear(false,true,new Color(.60f,.5f,0,1));
                RenderTexture.active = previous;
                var settings = new PassSettings { Exposure=10, HdrTarget=true, Steps=16 };
                void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
                double Difference(Color[] a, Color[] b)
                {
                    double sum = 0;
                    for (int i=0;i<a.Length;i++) sum += Math.Abs(a[i].r-b[i].r);
                    return sum/a.Length;
                }
                double Gradient(Color[] data)
                {
                    double sum = 0;
                    for (int y=0;y<h;y++) for (int x=1;x<w;x++)
                        sum += Math.Abs(data[y*w+x].r-data[y*w+x-1].r);
                    return sum/((w-1)*h);
                }
                foreach (bool earth in new[] { false,true })
                {
                    float radius = earth ? 6371 : 600;
                    string tag = earth ? "rss" : "stock";
                    var planet = new PlanetView { RadiusKm=radius, Medium=AtmosphereMedium.Vacuum(radius),
                        CameraPosKm=Vector3.back*(radius*1.19f), SunDir=Vector3.back };
                    var layer = new FlatCloudLayer { AltitudeKm=5, ThicknessKm=2, ShellRadiusM=(radius+5)*1000,
                        WeatherTypes=true, AnnualWeather=earth, Coverage=.59f, Erosion=.55f, BakedWeather=chart,
                        DetailFrequency=earth ? 438 : 88, Seed=9.7f, WindSpeed=18, Evolution=1 };
                    planet.Clouds.Add(layer);
                    Color[] Draw(string name)
                    {
                        layer.BakedWeatherTime = planet.Time;
                        cb.Clear();
                        PlanetPasses.SetCamera(cb,cam,settings);
                        PlanetPasses.DrawClouds(cb,flat,planet,cam,settings);
                        cam.Render();
                        RenderTexture.active=target;
                        read.ReadPixels(new Rect(0,0,w,h),0,0);
                        read.Apply(false);
                        var data = read.GetPixels();
                        var preview = new Color[data.Length];
                        for (int i=0;i<data.Length;i++)
                        {
                            Color c = data[i];
                            Check(c.r>=0 && c.r<5 && c.g>=0 && c.g<5 && c.b>=0 && c.b<5, "Invalid cloud pixel");
                            preview[i]=new Color(Mathf.Sqrt(c.r),Mathf.Sqrt(c.g),Mathf.Sqrt(c.b));
                        }
                        image.SetPixels(preview);
                        image.Apply(false);
                        File.WriteAllBytes(Path.Combine(output,"flat-"+tag+"-"+name+".png"),image.EncodeToPNG());
                        return data;
                    }
                    // A uniform chart isolates the procedural scales from large weather fronts.
                    var meridian = Quaternion.FromToRotation(Vector3.back,Vector3.left);
                    planet.WorldToBody=Matrix4x4.Rotate(meridian);
                    settings.CloudDetail=false;
                    var basic=Draw("uniform");
                    settings.CloudDetail=true;
                    var detailed=Draw("detail");
                    Check(Gradient(detailed)>Gradient(basic)*1.35+.00004,tag+" unresolved texture");
                    Check(Difference(detailed,Draw("repeat"))<.00001,tag+" unstable stationary frame");
                    planet.WorldToBody=Matrix4x4.Rotate(Quaternion.AngleAxis(.0001f,Vector3.up)*meridian);
                    Check(Difference(detailed,Draw("dateline"))<.001,tag+" dateline motion discontinuity");
                    planet.WorldToBody=Matrix4x4.Rotate(meridian);
                    planet.Time=3600;
                    var moved=Draw("moved");
                    Check(Difference(detailed,moved)>.0001,tag+" wind did not move detail");
                    planet.Time=0;
                    var pole=Quaternion.FromToRotation(Vector3.back,Vector3.down);
                    planet.WorldToBody=Matrix4x4.Rotate(pole);
                    layer.Cirrus=true;
                    var ice=Draw("south-pole");
                    planet.WorldToBody=Matrix4x4.Rotate(Quaternion.AngleAxis(.0001f,Vector3.right)*pole);
                    Check(Difference(ice,Draw("polar-step"))<.001,tag+" polar discontinuity");
                    // Place the analytic limb 0.4 pixels beyond a sample centre.
                    // A hard-edged slant response leaves that sample fully lit.
                    layer.Cirrus=false;
                    settings.CloudDetail=false;
                    float focal=1/PlanetPasses.PixelAngle(cam);
                    float d=(radius+5)*Mathf.Sqrt(1+Mathf.Pow(focal/68.4f,2));
                    planet.CameraPosKm=Vector3.back*d;
                    var rim=Draw("limb");
                    int middle=(h/2)*w+w/2;
                    float inner=rim[middle+66].r, edge=rim[middle+68].r;
                    Check(inner>.005f && edge>0 && edge<.65f*inner && rim[middle+69].r<.0001f,tag+" hard limb");
                    planet.CameraPosKm=Vector3.back*(radius*1.28f);
                    planet.WorldToBody=Matrix4x4.identity;
                    layer.BakedWeather=null;
                    settings.CloudDetail=true;
                    Draw("procedural");
                    Debug.Log($"[FlatCloudTest] {tag} gradient {Gradient(basic):F6} -> {Gradient(detailed):F6}, " +
                        $"wind delta {Difference(detailed,moved):F6}, limb {edge/inner:F3}");
                }
                ok=true;
                Debug.Log("[FlatCloudTest] Passed on "+SystemInfo.graphicsDeviceType);
            }
            catch (Exception e) { Debug.LogException(e); }
            finally
            {
                RenderTexture.active=previous;
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                cam.targetTexture=null;
                cb.Release();
                EarthWeather.Release();
                foreach (Object obj in new Object[] { go,target,chart,read,image,flat })
                    if (obj!=null) Object.DestroyImmediate(obj);
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
