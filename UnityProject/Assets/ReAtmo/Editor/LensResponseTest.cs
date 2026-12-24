using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    // -executeMethod ReAtmo.EditorTools.LensResponseTest.Run
    public static class LensResponseTest
    {
        public static void Run()
        {
            const int w = 768, h = 432;
            bool ok = false;
            var objects = new List<Object>();
            var cb = new CommandBuffer { name = "Lens energy and depth" };
            var old = RenderTexture.active;
            T Keep<T>(T item) where T : Object { objects.Add(item); return item; }
            Material Mat(string name) => Keep(new Material(Shader.Find(name)));
            try
            {
                var output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output = Path.Combine(Application.dataPath, "../../build/render-test");
                Directory.CreateDirectory(output);
                var lens = Mat(SunFlarePass.FlareShader);
                var flat = Mat(PlanetPasses.FlatCloudShader);
                var volume = Mat(VolumeCloudPass.ShaderName);
                CloudNoise.Build(Mat(CloudNoise.ShaderName));
                var camera = Keep(new GameObject("Optical bench")).AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << 29;
                camera.allowHDR = true;
                camera.allowMSAA = false;
                camera.renderingPath = RenderingPath.Forward;
                camera.nearClipPlane = .15f;
                camera.farClipPlane = 22000;
                camera.depthTextureMode = DepthTextureMode.Depth;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.fieldOfView = 43;
                camera.targetTexture = Keep(new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear));
                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cb);
                var read = Keep(new Texture2D(w,h,TextureFormat.RGBAFloat,false,true));
                var display = Keep(new Texture2D(w,h,TextureFormat.RGB24,false,true));
                var shield = Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
                shield.layer = 29;
                var black = Mat("Standard");
                black.color = Color.black;
                black.SetFloat("_Glossiness", 0);
                black.SetFloat("_SpecularHighlights", 0);
                black.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                black.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
                shield.GetComponent<Renderer>().sharedMaterial = black;
                shield.transform.localScale = new Vector3(5,4,.01f);
                shield.SetActive(false);
                var settings = new PassSettings { HdrTarget = true };
                var controls = new FlareSettings { DepthTaps = 12, GhostCount = 8, Spikes = true, Rays = true,
                    Halo = true, Streak = true, HdrGain = 1, Intensity = 1 };
                var source = new SunFlareView { Style = new SunFlareStyle(), UseDepth = true, AngularRadius = .013f };
                void Aim(float x, float y, float range)
                {
                    source.Direction = camera.ViewportPointToRay(new Vector3(x,y,0)).direction;
                    source.SourceDistance = range;
                    source.EyeDepth = range * source.Direction.z;
                }

                double Frame(string name, bool draw = true)
                {
                    cb.Clear();
                    PlanetPasses.SetCamera(cb, camera, settings);
                    if (draw) SunFlarePass.Draw(cb,lens,flat,volume,source,camera,settings,controls);
                    camera.Render();
                    RenderTexture.active = camera.targetTexture;
                    read.ReadPixels(new Rect(0,0,w,h),0,0);
                    read.Apply(false);
                    var pixels = read.GetPixels();
                    double energy = 0;
                    for (int i=0;i<pixels.Length;i++)
                    {
                        Color c = pixels[i];
                        energy += c.r + c.g + c.b;
                        pixels[i] = new Color(Mathf.Sqrt(Mathf.Clamp01(c.r)), Mathf.Sqrt(Mathf.Clamp01(c.g)),
                            Mathf.Sqrt(Mathf.Clamp01(c.b)));
                    }
                    if (!(energy >= 0 && energy < 1e7)) throw new Exception("Nonfinite HDR frame " + name);
                    display.SetPixels(pixels);
                    display.Apply(false);
                    File.WriteAllBytes(Path.Combine(output,name+".png"),display.EncodeToPNG());
                    Debug.Log("[LensTest] " + name + " energy=" + energy.ToString("F4"));
                    return energy;
                }

                void Check(bool valid, string reason) { if (!valid) throw new Exception(reason); }
                Aim(.71f,.67f,0);
                double star = Frame("sun");
                controls.GhostCount = 0;
                double direct = Frame("sun-no-ghosts");
                Check(star > direct + .5 && direct > 10, "Missing internal reflections");
                controls.GhostCount = 8;
                source.Visibility = .25f;
                Check(Math.Abs(Frame("sun-eclipse")/star-.25) < .002, "Eclipse did not scale sensor energy");
                source.Visibility = 1;
                shield.SetActive(true);
                var centre = source.Direction * (8 / source.Direction.z);
                shield.transform.position = centre;
                double blackLevel = Frame("shield-only",false);
                Check(Math.Abs(Frame("sun-hidden")-blackLevel)<.01,"Sun leaked through terrain");
                shield.transform.position = centre + Vector3.right * 2.5f;
                double half = Frame("sun-half") - Frame("half-shield-only",false);
                Check(half/star > .38 && half/star < .62, "Depth samples unbalanced at a half-disc");
                shield.transform.position = centre;
                source.Style.Color = new Color(.22f,.6f,1);
                source.Style.Size = .34f;
                source.Brightness = .43f;
                Aim(.71f,.67f,4);
                double near = Frame("lamp-near") - blackLevel;
                Aim(.71f,.67f,12);
                Check(near > 5 && Math.Abs(Frame("lamp-hidden")-blackLevel)<.01, "Finite depth mismatch");
                shield.SetActive(false);
                source.Style.Color = new Color(1,.64f,.39f);
                source.Style.Size = .48f;
                source.Brightness = .72f;
                Aim(.38f,.56f,120);
                var view = new PlanetView { Name="Earth", RadiusKm=6371, CameraPosKm=source.Direction * 6371.125f };
                var cloud = new FlatCloudLayer { CoverageMap=Texture2D.whiteTexture, AltitudeKm=.55f,
                    ShellRadiusM=6371550, Opacity=1, Coverage=1, Erosion=0, ShadowStrength=1 };
                view.SunOccluders.Add(cloud);
                Check(!SunFlarePass.CloudsInRange(view,source.Direction,120) &&
                    SunFlarePass.CloudsInRange(view,source.Direction,800), "Shell prefilter");
                double unmasked = Frame("plume-clear");
                source.Clouds.Add(view);
                double inFront = Frame("plume-before-deck");
                Aim(.38f,.56f,800);
                double behind = Frame("plume-behind-deck");
                Check(unmasked > 5 && Math.Abs(inFront-unmasked)<.01 && behind < .7*inFront, "Flat cloud distance");
                view.SunOccluders.Clear();
                var map = Keep(new RenderTexture(64,32,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear));
                map.Create();
                RenderTexture.active = map;
                GL.Clear(false,true,Color.white);
                view.Volumes.Add(new VolumeCloudLayer { Flat=cloud, BottomKm=.4f, ThicknessKm=1.2f,
                    Coverage=map, BakedPhase=0, Density=24, MinTop=1, Erosion=0 });
                Aim(.38f,.56f,120);
                double a = Frame("plume-before-cumulus");
                Aim(.38f,.56f,520);
                double b = Frame("plume-in-cumulus");
                Aim(.38f,.56f,1900);
                double farEnergy = Frame("plume-behind-cumulus");
                Check(Math.Abs(a-unmasked)<.01 && b<a && farEnergy<b && farEnergy<.25*a, "Volume distance response");
                Debug.Log("[LensTest] Passed, " + SystemInfo.graphicsDeviceType);
                ok = true;
            }
            catch(Exception e) { Debug.LogException(e); }
            finally
            {
                RenderTexture.active = old;
                cb.Release();
                CloudNoise.Release();
                foreach (var obj in objects) Object.DestroyImmediate(obj);
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
