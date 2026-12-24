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
    // -executeMethod ReAtmo.EditorTools.BasinLandscapeTest.Run
    public static class BasinLandscapeTest
    {
        const int Width = 640, Height = 360, Layer = 29;
        const float Low = -12, High = 32, Half = 22;
        static float Ramp(float a, float b, float x) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a, b, x));
        static float Noise(float x, float z) => Mathf.PerlinNoise(x + 38.41f, z + 71.07f);
        static float River(float z) => 0.83f * Mathf.Sin(z * .43f) + .24f * Mathf.Sin(z * 1.19f);

        // Kilometres above the valley datum. The outer cirque closes the valley;
        // staggered spurs on both walls give the depth buffer several silhouettes.
        static float Relief(float x, float z)
        {
            float bank = Mathf.Abs(x - River(z));
            float d = bank + 0.7f * Mathf.Sin(z * 0.65f + Mathf.Sign(x) * 1.4f);
            float wall = Ramp(1.45f, 6.2f, d);
            float outer = Ramp(6, 13, bank);
            float cirque = Ramp(7, 15, z + 0.8f * Mathf.Sin(x));
            float rock = Mathf.Max(wall, cirque);
            float f = 0, a = 0.73f;
            for (int i = 0; i < 5; i++)
            {
                f += a * (1 - Mathf.Abs(2 * Noise(x * .27f, z * .18f) - 1));
                float next = 1.73f * x + 1.04f * z;
                z = 1.73f * z - 1.04f * x;
                x = next;
                a *= .49f;
            }
            return .009f + .025f * Mathf.Min(bank, 1.7f) + rock * (.46f + f * 1.28f)
                + .92f * outer + cirque * (1.05f + .78f * f);
        }

        static Mesh Mountains(float radius, float floor)
        {
            const int nx = 249, nz = 257;
            var vertices = new Vector3[nx * nz];
            var uv = new Vector2[vertices.Length];
            var indices = new int[6 * (nx - 1) * (nz - 1)];
            int k = 0;
            for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int n = j * nx + i;
                float u = 2f * i / (nx - 1) - 1;
                float x = Half * u * (.39f + .61f * Mathf.Abs(u));
                float z = Mathf.Lerp(Low, High, (float)j / (nz - 1));
                float h = Relief(x, z), r = radius + floor + h;
                // Rationalised sagitta avoids subtracting two Earth radii.
                float q = x*x + z*z;
                float sag = q / (r + Mathf.Sqrt(r*r - q));
                vertices[n] = new Vector3(x, h - sag, z) * 1000;
                uv[n] = new Vector2(.5f + x / (2 * Half), (z - Low) / (High - Low));
                if (i == 0 || j == 0) continue;
                indices[k++] = n - nx - 1; indices[k++] = n - 1; indices[k++] = n;
                indices[k++] = n - nx - 1; indices[k++] = n; indices[k++] = n - nx;
            }
            var mesh = new Mesh { name = "Glacial valley", vertices = vertices, uv = uv, triangles = indices };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static Texture2D Albedo()
        {
            const int size = 1024;
            var pixels = new Color32[size * size];
            for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
            {
                float x = Half * ((i + .5f) * 2 / size - 1), z = Mathf.Lerp(Low, High, (j + .5f) / size);
                float h = Relief(x, z);
                float grain = Noise(8*x, 8*z);
                float strata = Noise(1.2f*x + h*4, 1.8f*z);
                float meadow = Noise(x*.7f, z*.9f);
                Color land = Color.Lerp(new Color(.10f,.19f,.16f), new Color(.53f,.54f,.28f), meadow);
                Color stone = Color.Lerp(new Color(.24f,.24f,.28f), new Color(.62f,.53f,.44f), strata);
                Color c = Color.Lerp(land, stone, Ramp(.29f,1.1f,h + .34f*grain));
                c = Color.Lerp(c, new Color(.93f,.95f,1), Ramp(2.13f,2.52f,h + .34f*strata));
                c *= .79f + .4f * grain;
                float channel = Mathf.Abs(x - River(z) - .11f * Mathf.Sin(3.4f*z));
                c = Color.Lerp(c, new Color(.68f,.62f,.48f), .68f * (1 - Ramp(.09f,.20f,channel)) * (1-Ramp(6,9,z)));
                c = Color.Lerp(c, new Color(.18f,.46f,.57f), (1 - Ramp(.04f,.093f,channel)) * (1-Ramp(6,9,z)));
                c.a = 1;
                pixels[j*size+i] = c;
            }
            var tex = new Texture2D(size,size,TextureFormat.RGB24,true) { wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            return tex;
        }

        static Texture2D Terrain(bool fog)
        {
            const int side = 24;
            var tex = new Texture2D(side,side,TextureFormat.RGBA32,false,true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
            {
                float x = (i - 11.5f) * 1.25f, z = (j - 11.5f) * 1.25f;
                float h = Relief(x,z);
                float sill = Mathf.Min(Relief(x-3.75f,z), Relief(x+3.75f,z));
                float shelter = Mathf.InverseLerp(.055f,.48f,sill-h) * (1-Ramp(.09f,.24f,h));
                tex.SetPixel(i,j,new Color(h/6,h/6,(128-(fog ? 127*shelter : 0))/255f,0));
            }
            tex.Apply(false, true);
            return tex;
        }

        static AtmosphereMedium Medium(bool earth)
        {
            float hr = earth ? 8 : 5.6f, hm = earth ? 1.2f : .84f, ow = earth ? 15 : 16.1f;
            return new AtmosphereMedium
            {
                GroundRadius = earth ? 6371 : 600, Height = earth ? 125 : 70, LimbHaze = earth ? 0 : .021f,
                RayleighScaleHeight = hr, MieScaleHeight = hm,
                RayleighScattering = new Vector3(.0464f,.1085f,.2648f) / hr,
                MieScattering = Vector3.one * ((earth ? .013f : .0048f) / hm),
                MieExtinction = Vector3.one * ((earth ? .015f : .01008f) / hm),
                Absorption = (earth ? new Vector3(.00975f,.0282f,.0013f) : new Vector3(.00975f,.0175f,.0026f)) / ow,
                AbsorptionCenter = earth ? 25 : 17.5f, AbsorptionHalfWidth = ow
            };
        }

        static int Changed(Color32[] a, Color32[] b, int start, int end, int threshold)
        {
            int count = 0;
            for (int i = start*Width; i < end*Width; i++)
                if (Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b) > threshold) count++;
            return count;
        }

        public static void Run()
        {
            var objects = new List<Object>();
            T Keep<T>(T item) where T : Object { objects.Add(item); return item; }
            Material Mat(string name)
            {
                var shader = Shader.Find(name);
                if (!shader || !shader.isSupported) throw new Exception("Unavailable shader " + name);
                return Keep(new Material(shader));
            }
            var cb = new CommandBuffer { name = "Basin landscape regression" };
            var previous = RenderTexture.active;
            var ambient = RenderSettings.ambientMode;
            var sky = RenderSettings.ambientLight;
            var oldLights = Object.FindObjectsOfType<Light>();
            var disabled = new List<Light>();
            bool ok = false;
            try
            {
                string output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output = Path.Combine(Application.dataPath, "../../build/render-test");
                Directory.CreateDirectory(output);
                var atmosphere = Mat(PlanetPasses.AtmosphereShader);
                var volume = Mat(VolumeCloudPass.ShaderName);
                var lutMat = Mat(AtmosphereLuts.ShaderName);
                CloudNoise.Build(Mat(CloudNoise.ShaderName));
                var ground = Keep(new GameObject("Basin and enclosing ridges"));
                ground.layer = Layer;
                var filter = ground.AddComponent<MeshFilter>();
                var rock = Mat("Standard");
                rock.mainTexture = Keep(Albedo());
                rock.SetFloat("_Glossiness", .11f);
                ground.AddComponent<MeshRenderer>().sharedMaterial = rock;
                foreach (var other in oldLights)
                    if (other.enabled) { disabled.Add(other); other.enabled = false; }
                var light = Keep(new GameObject("Alpine sunrise")).AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.42f;
                light.color = new Color(1,.78f,.56f);
                light.shadows = LightShadows.None;
                Vector3 sun = new Vector3(.82f,.115f,.55f).normalized;
                light.transform.rotation = Quaternion.LookRotation(-sun);
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.32f,.37f,.47f);

                var cam = Keep(new GameObject("Basin landscape camera")).AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.cullingMask = 1 << Layer;
                cam.nearClipPlane = .12f;
                cam.farClipPlane = 300000;
                cam.fieldOfView = 48;
                cam.allowHDR = cam.allowMSAA = false;
                cam.renderingPath = RenderingPath.Forward;
                cam.depthTextureMode = DepthTextureMode.Depth;
                var rt = Keep(new RenderTexture(Width,Height,24,RenderTextureFormat.ARGB32));
                cam.targetTexture = rt;
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                var pixels = Keep(new Texture2D(Width,Height,TextureFormat.RGBA32,false));
                var map = Keep(Terrain(false));
                var fogMap = Keep(Terrain(true));
                var coverage = Keep(new Texture2D(4,4,TextureFormat.RGBA32,false,true));
                for (int i = 0; i < 16; i++) coverage.SetPixel(i%4,i/4,new Color(.67f,.5f,0,1));
                coverage.Apply(false, true);
                var settings = new PassSettings { Steps = 28, Exposure = 10, ExactComposite = true,
                    GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma };
                var vs = new VolumeSettings { Downscale = 2, Steps = 64, StepLength = 18,
                    LightSteps = 4, Detail = true, NearDetail = true, CoverageSize = 512, DisableShafts = true };

                foreach (bool earth in new[] { false, true })
                {
                    var medium = Medium(earth);
                    float radius = medium.GroundRadius, floor = earth ? 4.2f : 2.4f;
                    filter.sharedMesh = Keep(Mountains(radius, floor));
                    var luts = new AtmosphereLuts();
                    var deck = new VolumeCloudLayer
                    {
                        BottomKm = floor + .90f, ThicknessKm = 1.72f, ShapeSizeKm = 5.4f,
                        DetailSizeKm = .42f, Density = 3.7f, Erosion = .43f, ShadowStrength = 0,
                        Flat = new FlatCloudLayer { Name = "Ridge cumulus", AltitudeKm = floor + 1.76f,
                            ShellRadiusM = (radius + floor + 1.76f)*1000, ThicknessKm = 1.72f,
                            CoverageMap = coverage, Coverage = .55f, WindSpeed = 0, Evolution = .4f }
                    };
                    try
                    {
                        luts.Build(lutMat,medium);
                        var v = new PlanetView { Name = earth ? "Earth" : "Kerbin", RadiusKm = radius,
                            Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = true, Time = 286,
                            SunDir = sun, RadiationFog = .60f, Terrain = map, TerrainShadows = true,
                            TerrainRelief = new Vector4(6,floor,floor+.24f,0) };
                        v.Volumes.Add(deck);
                        VolumeCloudPass.EnsureCoverage(volume,deck,v.Time,512);
                        void Look(Vector3 pos, Vector3 target)
                        {
                            cam.transform.position = pos * 1000;
                            cam.transform.rotation = Quaternion.LookRotation(target - pos);
                            v.CameraPosKm = Vector3.up * (radius + floor) + pos;
                            v.TerrainEast = new Vector4(1f/30,0,0,.5f + pos.x/30);
                            v.TerrainNorth = new Vector4(0,0,1f/30,.5f + pos.z/30);
                        }
                        Color32[] Capture(string suffix, bool fog, bool clouds = true)
                        {
                            cb.Clear();
                            v.FogTerrain = fog ? fogMap : null;
                            v.TerrainRelief.w = fog ? 1 : 0;
                            PlanetPasses.SetCamera(cb,cam,settings);
                            if (clouds && !VolumeCloudPass.Draw(cb,volume,v,cam,settings,vs))
                                throw new Exception("Volume pass unavailable");
                            PlanetPasses.DrawAtmosphere(cb,atmosphere,v,cam,settings);
                            cam.Render();
                            RenderTexture.active = rt;
                            pixels.ReadPixels(new Rect(0,0,Width,Height),0,0,false);
                            pixels.Apply();
                            File.WriteAllBytes(Path.Combine(output,"basin-landscape-"+v.Name+"-"+suffix+".png"),pixels.EncodeToPNG());
                            return pixels.GetPixels32();
                        }

                        Look(new Vector3(-.52f,.147f,-4.3f),new Vector3(.31f,.63f,4.4f));
                        var bare = Capture("valley-no-cloud",false,false);
                        var clear = Capture("valley-clear",false);
                        int upper = Changed(bare,clear,Height/2,Height,12);
                        int lower = Changed(bare,clear,0,Height/8,15);
                        int valley = Changed(clear,Capture("valley-fog",true),0,Height,4);
                        Look(new Vector3(-2.9f,2.52f,-5.3f),new Vector3(.25f,.62f,3.1f));
                        Capture("ridge-fog",true);
                        Look(new Vector3(1.6f,10,-4.3f),new Vector3(0,.05f,1.2f));
                        int aerial = Changed(Capture("aerial-clear",false),Capture("aerial-fog",true),0,Height,2);
                        Debug.Log($"[ReAtmoTest] {v.Name} valley fog={valley}, aerial fog={aerial}, upper cloud={upper}, foreground changes={lower}");
                        if (valley < 200 || aerial < 40 || upper < 120 || lower > Width*Height/160)
                            throw new Exception("Basin fog, cloud visibility or foreground occlusion failed on " + v.Name);
                    }
                    finally { cb.Clear(); deck.Release(); luts.Release(); }
                }
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                cam.targetTexture = null;
                Debug.Log("[ReAtmoTest] Basin landscapes passed");
                ok = true;
            }
            catch (Exception e) { Debug.LogException(e); }
            finally
            {
                RenderTexture.active = previous;
                RenderSettings.ambientMode = ambient;
                RenderSettings.ambientLight = sky;
                foreach (var light in disabled) if (light != null) light.enabled = true;
                foreach (var obj in objects) Object.DestroyImmediate(obj);
                cb.Release();
                CloudNoise.Release();
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
