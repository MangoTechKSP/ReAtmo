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
    // -executeMethod ReAtmo.EditorTools.AlpineSlideTest.Run
    public static class AlpineSlideTest
    {
        sealed class Mountain : AlpineSlide.ITerrain
        {
            public float Height(float x, float z) => Mathf.Max(8, 100 - 0.74f*x);
        }

        sealed class Chute : AlpineSlide.ITerrain
        {
            public float Height(float x,float z)
            {
                float bank=Mathf.Min(1,Mathf.Abs(z)/38);
                float wall=(Mathf.PerlinNoise(x*.039f,z*.048f)-.5f)*27
                    +(Mathf.PerlinNoise(x*.135f,z*.18f)-.5f)*8+16;
                return Mathf.Max(8,100-.74f*x+.7f*Mathf.Sin(x*.13f)+bank*bank*wall);
            }
        }

        public static void Run()
        {
            const int width=480, height=270, layer=29;
            var output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
            if (string.IsNullOrEmpty(output)) output=Path.Combine(Application.dataPath,"../../build/render-test");
            var resources=new List<Object>();
            var old=RenderTexture.active;
            var cb=new CommandBuffer { name="Avalanche depth and motion" };
            bool ok=false;
            T Keep<T>(T item) where T:Object { resources.Add(item); return item; }
            try
            {
                Directory.CreateDirectory(output);
                var cam=Keep(new GameObject("Alpine camera")).AddComponent<Camera>();
                cam.enabled=false;
                cam.allowMSAA=false;
                cam.allowHDR=false;
                cam.renderingPath=RenderingPath.Forward;
                cam.cullingMask=1<<layer;
                cam.nearClipPlane=0.15f;
                cam.farClipPlane=900;
                cam.depthTextureMode=DepthTextureMode.Depth;
                cam.fieldOfView=43;
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=new Color(.08f,.15f,.25f);
                cam.targetTexture=Keep(new RenderTexture(width,height,24,RenderTextureFormat.ARGB32));
                cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha,cb);
                cam.transform.position=new Vector3(60,76,-166);
                cam.transform.LookAt(new Vector3(60,55,0));
                var sun=Keep(new GameObject("Alpine light")).AddComponent<Light>();
                sun.type=LightType.Directional;
                sun.cullingMask=1<<layer;
                sun.transform.rotation=Quaternion.LookRotation(new Vector3(-.3f,-1,.3f));
                sun.intensity=.7f;
                var rock=Keep(new Material(Shader.Find("Standard")));
                rock.color=new Color(.34f,.43f,.52f);
                rock.SetFloat("_Glossiness",0);
                var mat=Keep(new Material(Shader.Find(FlightTrailPass.ShaderName)));
                if (!mat.shader.isSupported) throw new Exception("Flight trail shader unavailable");
                GameObject Slab(Vector3 top, Vector3 size, float roll)
                {
                    var part=Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
                    part.layer=layer;
                    part.GetComponent<Renderer>().sharedMaterial=rock;
                    part.transform.localScale=size;
                    part.transform.rotation=Quaternion.Euler(0,0,roll);
                    part.transform.position=top-part.transform.up*(size.y*.5f);
                    return part;
                }
                var start=new Vector3(0,100,0);
                var slope=Slab(start,new Vector3(450,10,83),-Mathf.Atan(.74f)*Mathf.Rad2Deg);
                var bed=Slab(new Vector3(0,8,0),new Vector3(420,12,150),0);
                var wall=Slab(new Vector3(60,165,-70),new Vector3(340,220,3),0);
                wall.SetActive(false);
                var pixels=Keep(new Texture2D(width,height,TextureFormat.RGB24,false));
                var settings=new PassSettings{Exposure=10,GammaTarget=QualitySettings.activeColorSpace==ColorSpace.Gamma};
                var view=new PlanetView { CameraPosKm=new Vector3(0,600.076f,0),RadiusKm=600,UseDepth=true,
                    SunDir=new Vector3(.3f,1,-.3f).normalized,FlightTrails=new TrailSegments() };
                var terrain=new Mountain();
                var slide=new AlpineSlide();
                slide.Begin(terrain,start,9.81f,.94f,0);
                Color32[] Frame(string file,bool draw)
                {
                    cb.Clear();
                    PlanetPasses.SetCamera(cb,cam,settings);
                    if(draw) FlightTrailPass.Draw(cb,mat,view,cam,settings);
                    cam.Render();
                    RenderTexture.active=cam.targetTexture;
                    pixels.ReadPixels(new Rect(0,0,width,height),0,0);
                    pixels.Apply(false);
                    if(file!=null) File.WriteAllBytes(Path.Combine(output,"avalanche-"+file+".png"),pixels.EncodeToPNG());
                    return pixels.GetPixels32();
                }
                int Delta(Color32[] a,Color32[] b)
                {
                    int changed=0;
                    for(int i=0;i<a.Length;i++)
                        if(Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>12) changed++;
                    return changed;
                }
                var baseline=Frame("clear",false);
                var metrics=new List<string>{"t_s,x_m,y_m,spans,changed_pixels"};
                for(int i=1;i<=260;i++)
                {
                    view.Time=i*.1;
                    slide.Advance(terrain,view.Time);
                    if(i!=30 && i!=60 && i!=90 && i!=120 && i!=160 && i!=260) continue;
                    view.FlightTrails.Clear();
                    slide.Fill(view,start-cam.transform.position,Vector3.right,Vector3.up,Vector3.forward);
                    var frame=Frame((i/10).ToString("D2"),true);
                    int changed=Delta(baseline,frame);
                    metrics.Add(FormattableString.Invariant($"{view.Time:F1},{slide.Front.x:F2},{slide.Front.y:F2},{view.FlightTrails.Count},{changed}"));
                    if(i<=120 && changed<8) throw new Exception("No visible powder at "+i);
                    if(i==90)
                    {
                        if(Delta(frame,Frame(null,true))!=0) throw new Exception("Pause changed the slide");
                        wall.SetActive(true);
                        int leak=Delta(Frame(null,false),Frame("blocked",true));
                        wall.SetActive(false);
                        if(leak>2) throw new Exception("Dust leaked through ridge: "+leak);
                    }
                    if(i==260 && changed>2) throw new Exception("Stale powder");
                }
                // An oblique approach over a curved chute. The terrain mesh
                // and the CPU solver query exactly the same height function.
                slope.SetActive(false);
                bed.SetActive(false);
                var bowl=new Chute();
                var mountain=Keep(new GameObject("Snow bowl"));
                mountain.layer=layer;
                const int N=161;
                var mesh=Keep(new Mesh());
                mountain.AddComponent<MeshFilter>().sharedMesh=mesh;
                var skin=Keep(new Material(rock));
                mountain.AddComponent<MeshRenderer>().sharedMaterial=skin;
                var vertices=new Vector3[N*N];
                var uv=new Vector2[N*N];
                var triangles=new int[6*(N-1)*(N-1)];
                int cursor=0;
                for(int j=0;j<N;j++) for(int i=0;i<N;i++)
                {
                    int k=i+N*j;
                    float x=i*2.5f-118, z=j*2.5f-200;
                    vertices[k]=new Vector3(x,bowl.Height(x,z),z);
                    uv[k]=new Vector2(i,j)/(N-1);
                    if(i==0 || j==0) continue;
                    triangles[cursor++]=k-N-1; triangles[cursor++]=k-1; triangles[cursor++]=k;
                    triangles[cursor++]=k-N-1; triangles[cursor++]=k; triangles[cursor++]=k-N;
                }
                mesh.vertices=vertices; mesh.uv=uv; mesh.triangles=triangles; mesh.RecalculateNormals();
                const int M=768;
                var tex=Keep(new Texture2D(M,M,TextureFormat.RGB24,true));
                var normals=mesh.normals;
                var map=new Color32[M*M];
                for(int j=0;j<M;j++) for(int i=0;i<M;i++)
                {
                    float x=i*(N-1f)/(M-1),z=j*(N-1f)/(M-1);
                    int k=Mathf.RoundToInt(x)+Mathf.RoundToInt(z)*N;
                    float noise=Mathf.PerlinNoise(x*.93f,z*.93f)-.5f;
                    float grain=Mathf.PerlinNoise(x*2.8f,z*2.8f)-.5f;
                    float patch=Mathf.PerlinNoise(x*.16f,z*.32f)-.5f;
                    float snow=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.61f,.88f,normals[k].y+.31f*noise+.25f*patch+.12f*grain));
                    map[i+j*M]=Color.Lerp(new Color(.25f,.23f,.22f),new Color(.66f,.73f,.8f),snow)
                        *(1+.20f*grain+.16f*noise);
                }
                tex.SetPixels32(map);
                tex.Apply();
                skin.mainTexture=tex;
                skin.color=Color.white;
                sun.transform.rotation=Quaternion.LookRotation(new Vector3(-.21f,-.46f,-.78f));
                sun.intensity=.99f;
                var sky=Keep(new GameObject("Alpine fill")).AddComponent<Light>();
                sky.type=LightType.Directional;
                sky.cullingMask=1<<layer;
                sky.color=new Color(.62f,.78f,1);
                sky.intensity=.54f;
                sky.transform.rotation=Quaternion.LookRotation(new Vector3(-.46f,-.5f,.72f));
                view.SunDir=-sun.transform.forward;
                view.WaterAxis=new Vector4(2,0,-8,0);
                slide.Begin(bowl,new Vector3(0,bowl.Height(0,0),0),9.81f,.98f,0);
                for(int i=1;i<=150;i++)
                {
                    view.Time=i*.1;
                    slide.Advance(bowl,view.Time);
                    if(i%15!=0) continue;
                    var camera=new Vector3(185+i*.09f,110-i*.235f,-106+i*.135f);
                    cam.transform.position=camera;
                    cam.transform.LookAt(Vector3.Lerp(new Vector3(63,56,0),slide.Front,.65f));
                    cam.fieldOfView=26+i*.074f;
                    view.CameraPosKm=Vector3.up*600+camera*.001f;
                    view.FlightTrails.Clear();
                    slide.Fill(view,new Vector3(0,bowl.Height(0,0),0)-camera,Vector3.right,Vector3.up,Vector3.forward);
                    var bare=Frame(null,false);
                    var active=Frame("approach-"+(i/15).ToString("D2"),true);
                    int change=Delta(bare,active);
                    if(i==75)
                    {
                        view.WaterAxis=Vector4.zero;
                        view.FlightTrails.Clear();
                        slide.Fill(view,new Vector3(0,bowl.Height(0,0),0)-camera,Vector3.right,Vector3.up,Vector3.forward);
                        if(Delta(active,Frame("calm",true))<10) throw new Exception("Missing powder drift");
                        view.WaterAxis=new Vector4(2,0,-8,0);
                    }
                    if(i<120 && change<10) throw new Exception("Missing snow on curved terrain at "+i);
                    metrics.Add(FormattableString.Invariant($"{view.Time:F1},{slide.Front.x:F2},{slide.Front.y:F2},{view.FlightTrails.Count},{change}"));
                }
                Debug.Log("[AlpineSlideTest] slope, depth, wind and ten approach views passed");
                File.WriteAllLines(Path.Combine(output,"avalanche.csv"),metrics);
                ok=true;
            }
            catch(Exception ex){Debug.LogException(ex);}
            finally
            {
                RenderTexture.active=old;
                foreach(var item in resources) if(item!=null) Object.DestroyImmediate(item);
                cb.Release();
                EditorApplication.Exit(ok?0:1);
            }
        }
    }
}
