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
    // -executeMethod ReAtmo.EditorTools.BowShockTest.Run
    public static class BowShockTest
    {
        public static void Run()
        {
            const int w = 960, h = 540;
            var commands = new CommandBuffer { name = "Bow shock regression" };
            var objects = new List<Object>();
            var previous = RenderTexture.active;
            T Keep<T>(T item) where T : Object { objects.Add(item); return item; }
            bool ok = false;
            try
            {
                string output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output = Path.Combine(Application.dataPath, "../../build/render-test");
                Directory.CreateDirectory(output);
                if (BowShockPass.Strength(0.99f, 300, 1) != 0 || BowShockPass.Strength(7, 2100, 0) != 0 ||
                    BowShockPass.Strength(3, 900, 0.001f) >= BowShockPass.Strength(3, 900, 0.1f))
                    throw new Exception("Invalid Mach or density response");

                // Hold strength constant to isolate the visible angle from heat and opacity.
                var sample = new PlanetView();
                float HalfAngle(float mach, float q, float length)
                {
                    BowShockPass.Fit(sample, Vector3.zero, new Vector3(0.004f, length, 0.004f),
                        Matrix4x4.identity, Vector3.down, mach, 1, q);
                    return Mathf.Atan(sample.BowSlope) * Mathf.Rad2Deg;
                }
                BowShockPass.Strength(2, 600, 0.1f, out float pressurePa);
                float weak = HalfAngle(2, 500, 0.024f);
                float strong = HalfAngle(2, 60000, 0.024f);
                if (Mathf.Abs(pressurePa - 18000) > 0.1f || !(weak >= 30 && strong > weak + 1 &&
                    HalfAngle(2, 60000, 0.004f) > strong && HalfAngle(5, 60000, 0.024f) < strong &&
                    HalfAngle(1.1f, 500, 0.024f) >= Mathf.Asin(1 / 1.1f) * Mathf.Rad2Deg))
                    throw new Exception("Invalid bow pressure, hull or Mach angle response");

                var mat = Keep(new Material(Shader.Find(PlanetPasses.PlasmaShader)));
                var root = Keep(new GameObject("Bow shock camera"));
                var cam = root.AddComponent<Camera>();
                cam.enabled = false;
                cam.cullingMask = 1 << 29;
                cam.renderingPath = RenderingPath.Forward;
                cam.allowHDR = cam.allowMSAA = false;
                cam.nearClipPlane = 0.2f;
                cam.farClipPlane = 1500;
                cam.fieldOfView = 42;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.gray;
                cam.depthTextureMode = DepthTextureMode.Depth;
                var target = Keep(new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32));
                cam.targetTexture = target;
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, commands);
                var read = Keep(new Texture2D(w, h, TextureFormat.RGBA32, false));
                var settings = new PassSettings { GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma };
                var view = new PlanetView { UseDepth = true, ApplyBackground = true, UnitsToKm = 0.001f };
                var centre = new Vector3(10, 6, 110);
                var rotation = Quaternion.Euler(0, 0, -17);
                GameObject Part(PrimitiveType type, Vector3 pos, Vector3 size, Material material)
                {
                    var obj = Keep(GameObject.CreatePrimitive(type));
                    obj.layer = 29;
                    obj.transform.position = pos;
                    obj.transform.localScale = size;
                    obj.GetComponent<Renderer>().sharedMaterial = material;
                    return obj;
                }

                // A textured bright background makes a subpixel displacement
                // measurable without depending on weather bakes or time jitter.
                var sky = Keep(new Texture2D(512, 256, TextureFormat.RGB24, false));
                for (int y = 0; y < sky.height; y++)
                    for (int x = 0; x < sky.width; x++)
                    {
                        float f = Mathf.PerlinNoise(x * 0.023f, y * 0.041f) + 0.25f * Mathf.PerlinNoise(x * 0.14f, y * 0.19f);
                        sky.SetPixel(x, y, Color.Lerp(new Color(0.3f,0.54f,0.76f), Color.white, Mathf.SmoothStep(0,1, f)));
                    }
                sky.Apply();
                var background = Keep(new Material(Shader.Find("Unlit/Texture")) { mainTexture = sky });
                Part(PrimitiveType.Quad, Vector3.forward * 300, new Vector3(430, 240, 1), background);
                var hull = Keep(new Material(Shader.Find("Standard")) { color = new Color(0.64f,0.68f,0.70f) });
                var band = Keep(new Material(Shader.Find("Standard")) { color = new Color(0.08f,0.10f,0.13f) });
                var sun = Keep(new GameObject("Bow shock test light")).AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.transform.rotation = Quaternion.LookRotation(new Vector3(0.45f,-0.50f,1));
                Part(PrimitiveType.Cylinder, centre, new Vector3(8, 24, 8), hull).transform.rotation = rotation;
                foreach (float y in new[] { -22f, 16f, 22f })
                    Part(PrimitiveType.Cylinder, centre + rotation * (Vector3.up * y), new Vector3(8.1f,1.1f,8.1f), band)
                        .transform.rotation = rotation;
                var shield = Part(PrimitiveType.Cube, Vector3.forward * 20, new Vector3(60, 40, 1), hull);
                shield.SetActive(false);

                var cloud = Keep(new Texture2D(1,1,TextureFormat.RGBA32,false,true));
                cloud.SetPixel(0,0,new Color(0.04f,1,0,0)); // 40 m mean depth, no transmission
                cloud.Apply();
                Color32[] Frame(string name, bool enabled, bool culled = false)
                {
                    commands.Clear();
                    PlanetPasses.SetCamera(commands, cam, settings);
                    if (view.CloudBuffer)
                    {
                        commands.SetGlobalTexture("_RV_Buffer0",cloud);
                        commands.SetGlobalTexture("_RV_Buffer1",cloud);
                    }
                    var tip = view.BowShock;
                    bool blast=view.BlastRefraction;
                    if (!enabled) { view.BowShock = Vector4.zero; view.BlastRefraction=false; }
                    int size = commands.sizeInBytes;
                    bool drew = BowShockPass.Draw(commands, mat, view, cam, settings);
                    if (culled && size != commands.sizeInBytes) throw new Exception("Culled front recorded a copy");
                    view.BowShock = tip;
                    view.BlastRefraction=blast;
                    if (drew != (enabled && !culled)) throw new Exception("Unexpected shock submission " + name);
                    cam.Render();
                    RenderTexture.active = target;
                    read.ReadPixels(new Rect(0,0,w,h), 0, 0, false);
                    read.Apply();
                    File.WriteAllBytes(Path.Combine(output, name + ".png"), read.EncodeToPNG());
                    return read.GetPixels32();
                }
                int Difference(Color32[] a, Color32[] b)
                {
                    int changed = 0;
                    for (int i = 0; i < a.Length; i++)
                        if (Math.Abs(a[i].g - b[i].g) >= 3) changed++;
                    return changed;
                }
                foreach (bool earth in new[] { false, true })
                {
                    string name = earth ? "bow-rss" : "bow-kerbin";
                    view.RadiusKm = earth ? 6371 : 600;
                    view.CameraPosKm = Vector3.up * (view.RadiusKm + 10);
                    float mach = earth ? 4.5f : 2.4f;
                    Vector3 wind = rotation * new Vector3(earth ? 0.16f : 0, -1, earth ? 0.24f : 0).normalized;
                    float gain = BowShockPass.Strength(mach, mach * 310, 0.2f, out float qPa);
                    BowShockPass.Fit(view, centre * 0.001f, new Vector3(0.004f,0.024f,0.004f),
                        Matrix4x4.Rotate(Quaternion.Inverse(rotation)), wind, mach, gain, qPa);
                    float gap = Vector3.Dot((Vector3)view.BowShock - centre * 0.001f, wind);
                    if (!earth && !(gap > 0.0263f && gap < 0.0281f)) throw new Exception("Incorrect standoff");
                    var before = Frame(name + "-off", false);
                    var after = Frame(name + "-on", true);
                    int count = Difference(before, after);
                    Debug.Log($"[ReAtmoTest] {name} changed={count}, tip={view.BowShock}, radius={view.BowFlow.w}");
                    if (count < 80 || count > w*h/20) throw new Exception("Missing or oversized bow " + name);
                }
                view.PlasmaCenter.w=.86f;
                int hot=Difference(Frame("bow-hot-off",false),Frame("bow-hot-on",true));
                if(hot<90)throw new Exception("Missing reentry distortion");
                view.PlasmaCenter.w=0;
                var savedTip=view.BowShock;
                view.BowShock=Vector4.zero;
                view.BlastRefraction=true;
                view.RefractionGain=.87f;
                view.RefractionFront=new Vector4(.01f,.006f,.11f,.021f);
                var empty=Frame("pulse-off",false);
                int small=Difference(empty,Frame("pulse-small",true));
                view.RefractionFront.w=.035f;
                int large=Difference(empty,Frame("pulse-large",true));
                Debug.Log($"[ReAtmoTest] heat={hot} refracted, pulse 21m={small}, 35m={large}");
                if(small<120 || large<=small)throw new Exception("Missing pressure wave growth");
                view.RefractionFront.w=.188f;
                Frame("pulse-inside",true,true);
                view.RefractionFront.w=.021f;
                var grid=Keep(new Texture2D(512,256,TextureFormat.RGB24,false));
                for(int y=0;y<grid.height;y++)
                for(int x=0;x<grid.width;x++)
                    grid.SetPixel(x,y,x%16<2 || y%16<2 ? new Color(.09f,.12f,.16f) : new Color(.84f,.89f,.93f));
                grid.Apply();
                background.mainTexture=grid;
                var gridOff=Frame("pulse-grid-off",false);
                if(Difference(gridOff,Frame("pulse-grid-on",true))<100)
                    throw new Exception("Missing pressure front against grid");
                view.CloudBuffer=true;
                if(Difference(gridOff,Frame("pulse-grid-cloud",true))!=0)
                    throw new Exception("Pulse refracted an opaque foreground cloud");
                view.CloudBuffer=false;

                // Let the far camera own a textured shield in front of the pulse.
                // Its depth is absent from the near camera after the depth clear.
                var far=Keep(new GameObject("Far shock camera")).AddComponent<Camera>();
                far.CopyFrom(cam);
                far.RemoveAllCommandBuffers();
                far.enabled=false;
                far.targetTexture=target;
                far.nearClipPlane=90;
                var farCommands=new CommandBuffer { name="Far refraction" };
                far.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,farCommands);
                try
                {
                    var panel=Keep(new Material(Shader.Find("Standard")) { color=Color.black });
                    panel.EnableKeyword("_EMISSION");
                    panel.SetTexture("_EmissionMap",grid);
                    panel.SetColor("_EmissionColor",Color.white);
                    shield.GetComponent<Renderer>().sharedMaterial=panel;
                    shield.transform.position=Vector3.forward*95;
                    shield.transform.localScale=new Vector3(160,90,1);
                    cam.clearFlags=CameraClearFlags.Depth;
                    cam.farClipPlane=90;
                    Color32[] Pair(string name,bool enabled)
                    {
                        farCommands.Clear();
                        PlanetPasses.SetCamera(farCommands,far,settings);
                        view.TrailNearClipKm=.09f;
                        view.TrailFarClipKm=0;
                        if(enabled && !BowShockPass.Draw(farCommands,mat,view,far,settings))
                            throw new Exception("Far camera skipped visible front");
                        far.Render();
                        view.TrailNearClipKm=0;
                        view.TrailFarClipKm=.09f;
                        return Frame(name,enabled);
                    }
                    int open=Difference(Pair("pulse-split-off",false),Pair("pulse-split-on",true));
                    shield.SetActive(true);
                    int behind=Difference(Pair("pulse-split-wall-off",false),Pair("pulse-split-wall-on",true));
                    Debug.Log($"[ReAtmoTest] split pulse pixels open={open}, behind far shield={behind}");
                    if(open<100 || behind!=0) throw new Exception("Split refraction depth mismatch");
                }
                finally
                {
                    far.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,farCommands);
                    farCommands.Release();
                    view.TrailNearClipKm=view.TrailFarClipKm=0;
                    cam.clearFlags=CameraClearFlags.SolidColor;
                    cam.farClipPlane=1500;
                    shield.SetActive(false);
                    shield.GetComponent<Renderer>().sharedMaterial=hull;
                    shield.transform.position=Vector3.forward*20;
                    shield.transform.localScale=new Vector3(60,40,1);
                }
                view.BlastRefraction=false;
                view.BowShock=savedTip;
                var bowGrid=Frame("bow-grid-off",false);
                if(Difference(bowGrid,Frame("bow-grid-on",true))<80)
                    throw new Exception("Missing bow against grid");
                view.CloudBuffer=true;
                if(Difference(bowGrid,Frame("bow-grid-cloud",true))!=0)
                    throw new Exception("Bow refracted an opaque foreground cloud");
                view.CloudBuffer=false;
                background.mainTexture=sky;
                var texture=background.mainTexture;
                background.mainTexture=Texture2D.whiteTexture;
                int uniform=Difference(Frame("bow-uniform-off",false),Frame("bow-uniform-on",true));
                background.mainTexture=texture;
                Debug.Log("[ReAtmoTest] uniform field changed="+uniform);
                if(uniform>10)throw new Exception("Spurious dark outline");
                shield.SetActive(true);
                int blocked = Difference(Frame("bow-occluded-off", false), Frame("bow-occluded-on", true));
                if (blocked != 0) throw new Exception("Shock leaked through opaque geometry: " + blocked);
                Debug.Log("[ReAtmoTest] Bow shock passed, occluded pixels changed=0");
                ok = true;
            }
            catch (Exception e) { Debug.LogException(e); }
            finally
            {
                RenderTexture.active = previous;
                foreach (var obj in objects) Object.DestroyImmediate(obj);
                commands.Release();
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
