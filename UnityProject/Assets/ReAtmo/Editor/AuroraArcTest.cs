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
    // -executeMethod ReAtmo.EditorTools.AuroraArcTest.Run
    public static class AuroraArcTest
    {
        sealed class Roll : System.Random
        {
            public int Count;
            public double Value;
            public override double NextDouble() { Count++; return Value; }
        }

        static void CheckCrossings()
        {
            var roll = new Roll();
            var gate = new AuroraCrossing();
            if (gate.Enter(0,1,roll) || gate.Enter(0.1,1,roll) || gate.Enter(0.2,0,roll) ||
                !gate.Enter(0.3,1,roll) || gate.Enter(0.3,1,roll) || gate.Enter(0.4,0,roll) ||
                gate.Enter(0.5,1,roll) || roll.Count!=1) throw new Exception("Repeated or missing arc");
            for (int t=1; t<=21; t++) if (gate.Enter(t,0,roll)) throw new Exception("Arc outside curtain");
            roll.Value=0.5;
            if (gate.Enter(21.1,1,roll) || gate.Enter(21.2,0.1f,roll) || gate.Enter(21.3,1,roll) ||
                roll.Count!=2 || gate.Enter(1,1,roll) || gate.Enter(10,1,roll) || roll.Count!=2)
                throw new Exception("Arc retried in same curtain or after a time jump");
            roll.Value=0.01;
            gate.Enter(10.1,0,roll);
            if (!gate.Enter(10.2,1,roll)) throw new Exception("Did not rearm after rewind");
        }

        static void CheckSampling()
        {
            foreach (string name in new[]{"Kerbin","Earth","Jool"})
            {
                var aurora = Aurora.For(name);
                var view = new PlanetView { RadiusKm=name=="Kerbin"?600:name=="Earth"?6371:6000 };
                Quaternion toWorld=Quaternion.FromToRotation(Vector3.up,aurora.Pole);
                view.SunDir=toWorld*Vector3.left;
                float r=view.RadiusKm+Mathf.Lerp(aurora.Bottom,aurora.Top,0.17f);
                Vector3 brightest=Vector3.zero;
                float peak=0;
                for (int i=100; i<=300; i++)
                {
                    Vector3 point=toWorld*(Quaternion.AngleAxis(-i*0.1f,Vector3.forward)*Vector3.up*r);
                    float flux=aurora.EmissionAt(view,point);
                    if (flux>peak) {peak=flux; brightest=point;}
                }
                if (peak<0.18f || aurora.EmissionAt(view,aurora.Pole*r)!=0 ||
                    aurora.EmissionAt(view,brightest.normalized*(view.RadiusKm+aurora.Top+1))!=0)
                    throw new Exception("Invalid local emission on "+name+" peak="+peak);
                view.CameraPosKm=Vector3.right*80000;
                if (aurora.EmissionAt(view,brightest)!=peak) throw new Exception("Camera-dependent emission");
                view.SunDir=brightest.normalized;
                if (aurora.EmissionAt(view,brightest)!=0) throw new Exception("Day-side arc");
            }
        }

        public static void Run()
        {
            var items=new List<Object>();
            var previous=RenderTexture.active;
            var cb=new CommandBuffer { name="Auroral hull arc" };
            bool ok=false;
            T Keep<T>(T value) where T:Object { items.Add(value); return value; }
            try
            {
                CheckCrossings();
                CheckSampling();
                const int w=640,h=360,layer=29;
                string output=Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output=Path.Combine(Application.dataPath,"../../build/render-test");
                Directory.CreateDirectory(output);
                var cam=Keep(new GameObject("Arc camera")).AddComponent<Camera>();
                cam.enabled=false;
                cam.allowMSAA=cam.allowHDR=false;
                cam.cullingMask=1<<layer;
                cam.renderingPath=RenderingPath.Forward;
                cam.depthTextureMode=DepthTextureMode.Depth;
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=Color.black;
                cam.targetTexture=Keep(new RenderTexture(w,h,24,RenderTextureFormat.ARGB32));
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                var tex=Keep(new Texture2D(w,h,TextureFormat.RGB24,false));
                var mat=Keep(new Material(Shader.Find(FlightTrailPass.ShaderName)));
                var hull=Keep(new Material(Shader.Find("Standard")) { color=new Color(0.1f,0.12f,0.14f) });
                var ship=Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
                ship.layer=layer;
                ship.transform.position=Vector3.forward*6;
                ship.transform.localScale=Vector3.one*2;
                ship.GetComponent<Renderer>().sharedMaterial=hull;
                Physics.SyncTransforms();
                var view=new PlanetView { UseDepth=true };
                var arc=new AuroraArc();
                if (!arc.Fit(ship.GetComponent<Collider>(),Vector3.zero,new System.Random(937)))
                    throw new Exception("No surface contacts");
                Color32[] Frame(string name,bool on)
                {
                    cb.Clear();
                    if (on) arc.Draw(cb,mat,cam,view,1);
                    cam.Render();
                    RenderTexture.active=cam.targetTexture;
                    tex.ReadPixels(new Rect(0,0,w,h),0,0);
                    tex.Apply();
                    if (name!=null) File.WriteAllBytes(Path.Combine(output,name+".png"),tex.EncodeToPNG());
                    return tex.GetPixels32();
                }
                int Delta(Color32[] a,Color32[] b)
                {
                    int n=0;
                    for (int i=0; i<a.Length; i++) if (Math.Abs(a[i].b-b[i].b)>5) n++;
                    return n;
                }
                var bare=Frame(null,false);
                int visible=Delta(bare,Frame("aurora-arc",true));
                if (visible<35 || visible>4000) throw new Exception("Unexpected arc coverage "+visible);
                view.TrailNearClipKm=0.008f;
                if (Delta(bare,Frame(null,true))!=0) throw new Exception("Arc crossed camera split");
                view.TrailNearClipKm=0;
                ship.transform.rotation=Quaternion.AngleAxis(180,Vector3.up);
                if (Delta(Frame(null,false),Frame("aurora-arc-hidden",true))!=0)
                    throw new Exception("Arc detached from hull or visible through ship");
                arc.Clear();
                cb.Clear();
                int bytes=cb.sizeInBytes;
                arc.Draw(cb,mat,cam,view,1);
                if (cb.sizeInBytes!=bytes) throw new Exception("Stale arc after reset");
                Debug.Log("[AuroraArcTest] sampling, crossings, cooldown, surface attachment and depth passed");
                ok=true;
            }
            catch (Exception ex) { Debug.LogException(ex); }
            finally
            {
                RenderTexture.active=previous;
                foreach (var item in items) if (item!=null) Object.DestroyImmediate(item);
                cb.Release();
                EditorApplication.Exit(ok?0:1);
            }
        }
    }
}
