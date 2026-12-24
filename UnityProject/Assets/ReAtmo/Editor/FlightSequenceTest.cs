using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    // Four shots per row. A camera cut and an illumination change exercise history rejection.
    public sealed class FlightSequenceTest
    {
        const int W = 320, H = 180, Layer = 29;
        readonly List<Object> owned = new List<Object>();
        readonly CloudHistory history = new CloudHistory();
        readonly AtmosphereLuts luts = new AtmosphereLuts();
        readonly StringBuilder metrics = new StringBuilder(
            "frame,shot,time_s,camera_altitude_m,range_m,fov_deg,history_reused,mean_luma,frame_mae,cold_mae,plasma_pixels,blocked_mae\n");
        readonly VolumeCloudLayer deck = new VolumeCloudLayer {
            Name = "Crossing", BottomKm = 1.5f, ThicknessKm = 1.2f, Density = 6, ShapeSizeKm = 1.8f,
            DetailSizeKm = 0.26f, MinTop = 0.78f, Shafts = 0, Flat = new FlatCloudLayer {
                Name = "Crossing", AltitudeKm = 2.1f, ThicknessKm = 1.2f, ShellRadiusM = 602100,
                Coverage = 0.89f, BaseFrequency = 7, Evolution = 0, WindSpeed = 6 }
        };
        Camera cam;
        Light sun;
        Transform craft;
        GameObject terrain, planet, pillar, windshield, glass;
        Material lut, air, volume, plasma;
        RenderTexture target;
        Texture2D read, sheet;
        string output;
        PlanetView view;
        Color32[] preceding;
        readonly List<string> failures = new List<string>();

        public static void Run() => Execute(false);
        public static void RunDitching() => Execute(true);

        static void Execute(bool ditching)
        {
            var test = new FlightSequenceTest();
            bool success = false;
            try
            {
                test.Sequence(ditching);
                success = true;
            }
            catch (Exception e) { Debug.LogException(e); }
            finally
            {
                if (test.cam != null) test.cam.targetTexture = null;
                test.history.Release();
                test.deck.Release();
                test.luts.Release();
                CloudNoise.Release();
                for (int i = test.owned.Count - 1; i >= 0; i--)
                    if (test.owned[i] != null) Object.DestroyImmediate(test.owned[i]);
            }
            if (Application.isBatchMode) EditorApplication.Exit(success ? 0 : 1);
            else if (!success) throw new Exception("Flight sequence failed. See the editor log.");
        }

        T Own<T>(T item) where T : Object
        {
            item.hideFlags = HideFlags.HideAndDontSave;
            owned.Add(item);
            return item;
        }

        Material Mat(string name)
        {
            Shader shader = Shader.Find(name);
            if (shader == null || !shader.isSupported) throw new Exception("Missing shader " + name);
            return Own(new Material(shader));
        }

        Material Paint(float r, float g, float b)
        {
            var m = Mat("Standard");
            m.color = new Color(r, g, b);
            m.SetFloat("_Glossiness", 0.28f);
            return m;
        }

        GameObject Node(string name, Transform parent = null)
        {
            var o = Own(new GameObject(name));
            o.layer = Layer;
            o.transform.SetParent(parent, false);
            return o;
        }

        GameObject Part(string name, Material m, Vector3 at, Vector3 size, bool round = false, Transform parent = null)
        {
            var o = Own(GameObject.CreatePrimitive(round ? PrimitiveType.Sphere : PrimitiveType.Cube));
            o.name = name;
            o.layer = Layer;
            o.transform.SetParent(parent, false);
            o.transform.localPosition = at;
            o.transform.localScale = size;
            o.GetComponent<Renderer>().sharedMaterial = m;
            return o;
        }

        GameObject Geometry(string name, Transform parent, Material material, Vector3[] points, int[] faces)
        {
            var o = Node(name, parent);
            var mesh = Own(new Mesh { name = name, vertices = points, triangles = faces });
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            o.AddComponent<MeshFilter>().sharedMesh = mesh;
            o.AddComponent<MeshRenderer>().sharedMaterial = material;
            return o;
        }

        void BuildPlane()
        {
            // Local +Z is the nose. 18 m long, 16 m span, twin swept fins.
            craft = Node("Survey aircraft").transform;
            var white = Paint(.88f,.92f,.96f);
            var ink = Paint(.065f,.095f,.14f);
            var orange = Paint(.98f,.28f,.045f);
            var canopy = Paint(.08f,.27f,.35f);
            Part("Body",white,Vector3.zero,new Vector3(3.2f,2.8f,18),true,craft);
            Part("Keel",ink,new Vector3(0,-.5f,-.15f),new Vector3(3.12f,2,16.7f),true,craft);
            glass = Part("Canopy",canopy,new Vector3(0,1.14f,2.65f),new Vector3(2,1.7f,5.8f),true,craft);
            windshield = Node("Cockpit",craft).gameObject;
            Part("Instrument cover",ink,new Vector3(0,1.34f,4.4f),new Vector3(2,.56f,.9f),false,windshield.transform);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float x = sign;
                // Two parallel trapezoids with a closed perimeter.
                Vector3[] points = new Vector3[8];
                for (int j = 0; j < 2; j++)
                {
                    float y = .26f*j-.16f;
                    points[4*j] = new Vector3(.75f*x,y,4.8f);
                    points[4*j+1] = new Vector3(8*x,y+.35f,-2.9f);
                    points[4*j+2] = new Vector3(8*x,y+.35f,-4.6f);
                    points[4*j+3] = new Vector3(.75f*x,y,-6);
                }
                int[] faces = {4,5,6,4,6,7,0,2,1,0,3,2,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
                if (sign < 0) Array.Reverse(faces);
                Geometry("Delta wing",craft,white,points,faces);
                Part("Tip",orange,new Vector3(7.8f*x,.32f,-3.65f),new Vector3(.47f,.31f,1.95f),false,craft);
                Part("Engine",ink,new Vector3(x,-.12f,-5.5f),new Vector3(1.5f,1.6f,6.4f),true,craft);
                var fin = Part("Fin",orange,new Vector3(1.6f*x,1.25f,-5.58f),new Vector3(.22f,3.3f,1.85f),false,craft);
                fin.transform.localRotation = Quaternion.Euler(-29,0,-19*x);
                var rib = Part("Windscreen rail",ink,new Vector3(.79f*x,1.93f,4.1f),new Vector3(.07f,1.7f,.08f),false,windshield.transform);
                rib.transform.localRotation = Quaternion.Euler(-27,0,17*x);
            }
            pillar = Part("Near depth witness",ink,Vector3.zero,new Vector3(.38f,4,.18f));
        }

        void BuildGround()
        {
            const int n = 92;
            var vertices = new Vector3[n*n];
            var faces = new int[6*(n-1)*(n-1)];
            int slot = 0;
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int k = i + n*j;
                float x = (i-n/2)*105, z = (j-n/2)*105;
                float ridge = Mathf.PerlinNoise(i*.112f,j*.112f)*370 + Mathf.PerlinNoise(i*.36f,j*.36f)*55;
                vertices[k] = new Vector3(x,15+ridge*Mathf.SmoothStep(.08f,1,Mathf.Abs(x)/1700),z);
                if (j == 0 || i == 0) continue;
                faces[slot++] = k-n-1; faces[slot++] = k-1; faces[slot++] = k;
                faces[slot++] = k-n-1; faces[slot++] = k; faces[slot++] = k-n;
            }
            terrain = Geometry("Valley",null,Paint(.27f,.39f,.23f),vertices,faces);
            planet = Part("Lower boundary",Paint(.045f,.15f,.26f),Vector3.zero,Vector3.one,true);
        }

        void Body(bool earth)
        {
            history.Release();
            luts.Release();
            float r = earth ? 6371 : 600, hr = earth ? 8 : 5.6f, hm = earth ? 1.2f : .84f;
            var medium = new AtmosphereMedium {
                GroundRadius = r, Height = earth ? 140 : 70, RayleighScaleHeight = hr, MieScaleHeight = hm,
                RayleighScattering = new Vector3(.0464f,.1085f,.2648f)/hr,
                MieScattering = Vector3.one*(earth ? .013f : .0048f)/hm,
                MieExtinction = Vector3.one*(earth ? .015f : .01008f)/hm,
                Absorption = earth ? new Vector3(.00975f,.0282f,.0013f)/15 : new Vector3(.00975f,.0175f,.0026f)/16.1f,
                AbsorptionCenter = earth ? 25 : 17.5f, AbsorptionHalfWidth = earth ? 15 : 16.1f,
                LimbHaze = earth ? 0 : .021f
            };
            luts.Build(lut,medium);
            view = new PlanetView { Name = earth ? "Earth" : "Kerbin", RadiusKm = r, Medium = medium,
                Luts = luts, UseDepth = true, UnitsToKm = .001f, SunDir = new Vector3(.46f,.71f,-.54f).normalized };
            if (!earth) view.Volumes.Add(deck);
            terrain.SetActive(!earth);
            planet.transform.position = Vector3.down*(r*1000);
            planet.transform.localScale = Vector3.one*(r*2000);
            cam.nearClipPlane = earth ? .35f : .09f;
            cam.farClipPlane = earth ? 1800000 : 65000;
            preceding = null;
        }

        void Sequence(bool ditching)
        {
            output = Path.GetFullPath(Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT") ??
                Path.Combine(Application.dataPath,"../../build/flight-sequence"));
            Directory.CreateDirectory(output);
            cam = Node("Flight sequence").AddComponent<Camera>();
            cam.enabled = false;
            cam.cullingMask = 1 << Layer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.allowHDR = cam.allowMSAA = false;
            cam.renderingPath = RenderingPath.Forward;
            cam.depthTextureMode = DepthTextureMode.Depth;
            int scale=ditching ? 2 : 1;
            target = Own(new RenderTexture(W*scale,H*scale,24,RenderTextureFormat.ARGB32));
            read = Own(new Texture2D(target.width,target.height,TextureFormat.RGB24,false));
            sheet = Own(new Texture2D(4*W,3*H,TextureFormat.RGB24,false));
            cam.targetTexture = target;
            sun = Node("Flight sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.cullingMask = cam.cullingMask;
            lut = Mat(AtmosphereLuts.ShaderName);
            air = Mat(PlanetPasses.AtmosphereShader);
            plasma = Mat(PlanetPasses.PlasmaShader);
            volume = Mat(VolumeCloudPass.ShaderName);
            CloudNoise.Build(Mat(CloudNoise.ShaderName));
            BuildPlane();
            BuildGround();
            if(ditching)
            {
                try { Ditching(false); Ditching(true); }
                finally { PlanetPasses.ReleaseWater(); }
                return;
            }
            Body(false);
            for (int i = 0; i < 12; i++)
            {
                if (i == 8) Body(true);
                Shot(i);
            }
            PlasmaDepth();
            sheet.Apply(false,false);
            File.WriteAllBytes(Path.Combine(output,"flight-contact.png"),sheet.EncodeToPNG());
            File.WriteAllText(Path.Combine(output,"flight-metrics.csv"),metrics.ToString());
            if (failures.Count != 0) throw new Exception(string.Join("\n",failures));
            Debug.Log("[FlightSequence] 12 frames, 8 controls and 10 entry views passed in " + output);
        }

        // A prescribed approach, impact, sinking and underwater camera cut.
        // A second exposure without the aircraft isolates its contribution
        // even when the sky and the water both change between frames.
        void Ditching(bool earth)
        {
            Body(earth);
            terrain.SetActive(false);
            planet.SetActive(false);
            pillar.SetActive(false);
            windshield.SetActive(false);
            view.Volumes.Clear();
            view.ApplyBackground=true;
            view.WaterEast=Vector3.right;
            view.SeaState=new Vector4(7,2,3.8f,2.1f);
            view.WaterAxis=new Vector4(7,0,-2,0);
            sun.transform.rotation=Quaternion.LookRotation(-view.SunDir);
            cam.nearClipPlane=.13f;
            cam.farClipPlane=100000;
            cam.fieldOfView=40;
            Vector2 previous=Vector2.zero;
            int minimum=target.width*target.height;
            for(int i=0;i<12;i++)
            {
                float t=i*.28f;
                float forward=24*(1-Mathf.Exp(-1.12f*t));
                float altitude=i<=4 ? 3.6f-3.1f*t : .13f-1.6f*(t-1.12f);
                craft.position=new Vector3(0,altitude,forward);
                craft.rotation=Quaternion.Euler(-5+Mathf.Min(13,t*5),0,5-4*t);
                float eye=i<8 ? 8.2f-.46f*i : i==8 ? 1.7f : -2.5f-.55f*(i-9);
                var pos=new Vector3(19-1.1f*i,eye,forward-16+i*.31f);
                cam.transform.position=pos;
                cam.transform.LookAt(craft.position);
                cam.fieldOfView=Mathf.Lerp(40,55,Mathf.InverseLerp(5,11,i));
                view.Time=34+t;
                view.CameraPosKm=Vector3.up*view.RadiusKm+pos*.001f;
                var at=new Vector2(pos.x,-pos.z);
                WindSwell.Advance(view.Swell,new Vector2(7,2),9.81f,at-previous,i>0?.28f:0);
                previous=at;
                view.Surface=new Vector4(1,0,0,(float)view.Time);
                view.OceanOrigin=new Vector4(at.x,at.y,eye,1);
                view.CacheClearance();
                if(view.BelowWater!=(i>=9)) throw new Exception("Unexpected camera immersion");
                view.WashCount=0;
                if(i>=3 && i<=6)
                    view.AddSpray(new Vector3(0,0,forward)-pos,Vector3.forward,Vector3.up,3.2f,1-.17f*(i-3),true,9.81f);
                string id="ditch-"+view.Name+"-"+i.ToString("D2");
                craft.gameObject.SetActive(false);
                var water=Capture(id+"-empty",false,false);
                craft.gameObject.SetActive(true);
                var plane=Capture(id,false,false);
                int visible=0;
                for(int k=0;k<plane.Length;k++)
                    if(Math.Abs(plane[k].r-water[k].r)+Math.Abs(plane[k].g-water[k].g)+
                       Math.Abs(plane[k].b-water[k].b)>15) visible++;
                Debug.Log($"[FlightSequence] {id} visible={visible} clearance={view.WaterClearance:F3}");
                minimum=Math.Min(visible,minimum);
            }
            if(minimum<80) throw new Exception("Aircraft lost at waterline on "+view.Name);
            Debug.Log($"[FlightSequence] {view.Name} ditching and empty controls passed, minimum={minimum}");
        }

        void Shot(int index)
        {
            int k = index % 4;
            bool earth = index >= 8, cabin = index >= 4 && !earth;
            bool blocked = index == 11;
            string shot = earth ? (blocked ? "depth" : "entry") : cabin ? "cockpit" : index == 3 ? "side" : "chase";
            string name = "flight-" + index.ToString("00") + "-" + shot;
            float dt = earth ? .12f : .36f;
            view.Time = (earth ? 810 : cabin ? 520 : 500) + dt*k;
            Vector3 velocity = earth ? new Vector3(0,-850,7320) : cabin ? new Vector3(0,79,204) : new Vector3(0,5,155);
            craft.position = new Vector3(0,earth ? 78000 : cabin ? 1460 : 152,0) + velocity*(k*dt);
            craft.rotation = Quaternion.Euler(earth ? -12 : cabin ? -21 : -3,0,earth ? -16+k*3 : -9+k*2);
            windshield.SetActive(cabin);
            glass.SetActive(!cabin);
            pillar.SetActive(blocked);
            cam.fieldOfView = cabin ? 75 : earth ? 48 : 55;
            if (cabin)
            {
                cam.transform.position = craft.TransformPoint(0,1.93f,3);
                cam.transform.rotation = craft.rotation*Quaternion.Euler(5,0,0);
            }
            else
            {
                Vector3 offset = earth ? new Vector3(35-k*2,13,-8+k*3) * (index == 10 ? 9.0f : 1)
                    : index == 3 ? new Vector3(-45,12,9) : new Vector3(7+k,7,-24-k);
                cam.transform.position = craft.position + offset;
                cam.transform.LookAt(craft.position + Vector3.forward*(index==10 ? -116 : earth ? -3 : 1));
            }
            if (blocked)
            {
                pillar.transform.rotation = cam.transform.rotation;
                pillar.transform.position = cam.transform.position + cam.transform.forward*3;
            }
            view.SunColor = index == 6 || index == 7 ? new Color(.56f,.53f,.5f) : Color.white;
            sun.transform.rotation = Quaternion.LookRotation(-view.SunDir);
            sun.color = view.SunColor;
            view.CameraPosKm = Vector3.up*view.RadiusKm + cam.transform.position*.001f;
            Vector3 relative = (craft.position - cam.transform.position)*.001f;
            if (earth)
            {
                float heat = PlanetPasses.PlasmaHeat(velocity.magnitude,23,.000072f+k*.000005f,1.65f);
                view.PlasmaCenter = new Vector4(relative.x,relative.y,relative.z,heat);
                view.PlasmaBounds = new Vector4(.008f,.0028f,.009f,0);
                Vector3 flow = velocity.normalized;
                view.PlasmaWind = new Vector4(flow.x,flow.y,flow.z,23);
                view.PlasmaFrame = Matrix4x4.Rotate(Quaternion.Inverse(craft.rotation));
                BowShockPass.Fit(view,relative,view.PlasmaBounds,view.PlasmaFrame,flow,23,heat);
            }
            else VolumeCloudPass.EnsureCoverage(volume,deck,view.Time,512);
            Color32[] frame = Capture(name,true,earth);
            if(earth)
            {
                Color32[] full=Capture(name+"-full",true,true,false);
                if(Difference(frame,full)>0.000001)failures.Add(name+" cropped plasma differs from full view");
            }
            bool reused = !earth && history.Reused;
            bool expected = index == 1 || index == 2 || index == 5 || index == 7;
            if (reused != expected) failures.Add(name+" unexpected temporal reuse "+reused);
            sheet.SetPixels32(k*W,(2-index/4)*H,W,H,frame);
            double luma = 0;
            int magenta = 0;
            foreach (Color32 p in frame)
            {
                luma += .2126*p.r+.7152*p.g+.0722*p.b;
                if (p.r > 245 && p.b > 245 && p.g < 8) magenta++;
            }
            luma /= frame.Length*255;
            if (luma < .003 || luma > .997 || magenta > frame.Length/100)
                failures.Add(name+" blank or shader error");
            double motion = preceding == null ? -1 : Difference(frame,preceding);
            if (motion == 0) failures.Add(name+" frozen image");
            preceding = frame;
            double cold = -1, blockedError = -1;
            int lit = -1;
            if (index == 2 || index == 6)
            {
                // A light cut should be equivalent to a fresh cloud march.
                cold = Difference(frame,Capture(name+"-fresh",false,false));
                if (cold > (index == 6 ? .025 : .14)) failures.Add(name+" excessive cloud history residual "+cold);
            }
            if (index == 8 || blocked)
            {
                Color32[] control = Capture(name+"-no-plasma",false,false);
                lit = 0;
                for (int j = 0; j < frame.Length; j++) if (Error(frame[j],control[j]) > 12) lit++;
                if (lit < 25) failures.Add(name+" missing plasma outside occluder");
                if (blocked)
                {
                    blockedError = Difference(frame,control,4);
                    if (blockedError > .01) failures.Add(name+" plasma leaked through foreground geometry");
                }
            }
            metrics.AppendFormat(CultureInfo.InvariantCulture,
                "{0},{1},{2:F3},{3:F2},{4:F2},{5:F1},{6},{7:F6},{8:F6},{9:F6},{10},{11:F6}\n",
                index,shot,view.Time,(view.CameraPosKm.magnitude-view.RadiusKm)*1000,relative.magnitude*1000,
                cam.fieldOfView,reused?1:0,luma,motion,cold,lit,blockedError);
        }

        Color32[] Capture(string name, bool temporal, bool entry, bool crop=true)
        {
            var settings = new PassSettings { Steps=20, Exposure=10, ExactComposite=true,
                GammaTarget=QualitySettings.activeColorSpace == ColorSpace.Gamma, CloudShadows=true, CloudDetail=true };
            var commands = new CommandBuffer { name = name };
            RenderTexture previous = RenderTexture.active;
            try
            {
                PlanetPasses.SetCamera(commands,cam,settings);
                if (view.Volumes.Count != 0)
                {
                    var quality = new VolumeSettings { Downscale=2, Steps=48, LightSteps=4, Detail=true,
                        NearDetail=true, GroundShadow=true, CoverageSize=512, History=temporal ? history : null };
                    if (!VolumeCloudPass.Draw(commands,volume,view,cam,settings,quality) ||
                        (temporal && !view.PersistentCloudBuffer)) throw new Exception("Volume unavailable for "+name);
                }
                var run=default(PlanetPasses.SceneCopyRun);
                PlanetPasses.DrawAtmosphere(commands,air,view,cam,settings,null,ref run,null,entry ? plasma : null);
                run.Close(commands);
                if (entry) PlanetPasses.DrawPlasma(commands,plasma,view,cam,settings,crop);
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,commands);
                cam.Render();
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0,0,target.width,target.height),0,0,false);
                read.Apply(false,false);
                File.WriteAllBytes(Path.Combine(output,name+".png"),read.EncodeToPNG());
                return read.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,commands);
                commands.Release();
            }
        }

        void PlasmaDepth()
        {
            var far=Node("Distant entry camera").AddComponent<Camera>();
            far.CopyFrom(cam);
            far.enabled=false;
            far.targetTexture=target;
            far.farClipPlane=8000;
            far.RemoveAllCommandBuffers();
            cam.transform.position=far.transform.position=new Vector3(0,78000,0);
            cam.transform.rotation=far.transform.rotation=Quaternion.identity;
            cam.fieldOfView=far.fieldOfView=47;
            craft.position=new Vector3(62,78000,280);
            craft.rotation=Quaternion.Euler(-12,90,-8);
            view.CameraPosKm=Vector3.up*(view.RadiusKm+78);
            view.PlasmaCenter=new Vector4(.062f,0,.28f,.88f);
            view.PlasmaFrame=Matrix4x4.Rotate(Quaternion.Inverse(craft.rotation));
            view.PlasmaWind=new Vector4(1,0,0,22);
            pillar.transform.rotation=Quaternion.identity;
            pillar.transform.localScale=new Vector3(820,720,1);
            var settings=new PassSettings { GammaTarget=QualitySettings.activeColorSpace==ColorSpace.Gamma };
            var cb=new CommandBuffer { name="Entry depth check" };
            RenderTexture previous=RenderTexture.active;
            void Layer(Camera camera, float start, float end, bool enabled)
            {
                view.TrailNearClipKm=start*.001f;
                view.TrailFarClipKm=end*.001f;
                cb.Clear();
                PlanetPasses.SetCamera(cb,camera,settings);
                if (enabled) PlanetPasses.DrawPlasma(cb,plasma,view,camera,settings);
                camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                try { camera.Render(); }
                finally { camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb); }
            }
            Color32[] Pair(string name,float split,float wall,bool enabled=true,bool nearOnly=false)
            {
                pillar.SetActive(wall>0);
                pillar.transform.position=cam.transform.position+Vector3.forward*wall;
                if (split>0)
                {
                    far.nearClipPlane=split;
                    Layer(far,split,0,enabled && !nearOnly);
                }
                cam.clearFlags=split>0 ? CameraClearFlags.Depth : CameraClearFlags.SolidColor;
                cam.farClipPlane=split>0 ? split : 8000;
                Layer(cam,0,nearOnly?0:split,enabled);
                RenderTexture.active=target;
                read.ReadPixels(new Rect(0,0,W,H),0,0,false);
                read.Apply(false,false);
                File.WriteAllBytes(Path.Combine(output,"entry-"+name+".png"),read.EncodeToPNG());
                return read.GetPixels32();
            }
            try
            {
                Vector4 startCenter=view.PlasmaCenter;
                void CheckRejected(float x,float y,float z,float near,float end)
                {
                    cb.Clear();
                    view.PlasmaCenter=new Vector4(x,y,z,.88f);
                    view.TrailNearClipKm=near;
                    view.TrailFarClipKm=end;
                    int before=cb.sizeInBytes;
                    PlanetPasses.DrawPlasma(cb,plasma,view,cam,settings);
                    if (cb.sizeInBytes!=before) failures.Add($"Unnecessary plasma draw {view.PlasmaCenter} {near} {end}");
                }
                CheckRejected(-5,0,.28f,0,0);
                CheckRejected(0,5,.28f,0,0);
                CheckRejected(0,0,.28f,0,.1f);
                CheckRejected(0,0,.28f,.55f,0);
                view.PlasmaCenter=startCenter;
                var single=Pair("single",0,0);
                var empty=Pair("cold",0,0,false);
                var open=Pair("far",100,0);
                var blocked=Pair("ridge",100,170);
                var bare=Pair("ridge-control",100,170,false);
                var legacy=Pair("near-only",100,170,true,true);
                var low=Pair("near",460,0);
                var cabin=Pair("cockpit",100,13);
                var cabinControl=Pair("cockpit-control",100,13,false);
                var cross=Pair("through",280,0);
                double miss=Difference(blocked,bare), visible=Difference(single,empty), old=Difference(legacy,bare);
                double err=Difference(single,open), err2=Difference(single,low), joint=Difference(single,cross);
                Debug.Log($"[FlightSequence] entry signal={visible} oldLeak={old} leak={miss} far={err} near={err2} crossing={joint}");
                if (miss!=0 || Difference(cabin,cabinControl)!=0 || visible<.001 || old<.001 ||
                    err>.0004 || err2>.0004 || joint>.00075) failures.Add("Split plasma depth mismatch");
            }
            finally
            {
                RenderTexture.active=previous;
                cb.Release();
                far.targetTexture=null;
            }
        }

        static int Error(Color32 a, Color32 b) => Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b);

        static double Difference(Color32[] a, Color32[] b, int radius = 0)
        {
            long total = 0;
            int x0 = radius == 0 ? 0 : W/2-radius, y0 = radius == 0 ? 0 : H/2-radius;
            for (int y=y0; y<H-y0; y++)
            for (int x=x0; x<W-x0; x++) total += Error(a[x+y*W],b[x+y*W]);
            return total/(765.0*(W-2*x0)*(H-2*y0));
        }
    }
}
