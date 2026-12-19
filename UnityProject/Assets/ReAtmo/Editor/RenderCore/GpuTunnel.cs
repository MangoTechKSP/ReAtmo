using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // Persistent buffers. Only one request may be in flight. The physics
    // loop always consumes the last completed snapshot, without a GPU fence.
    public sealed class GpuTunnel : IDisposable
    {
        const int N=TunnelGrid.Width*TunnelGrid.Height;
        readonly ComputeShader shader;
        readonly int init, step, sample;
        readonly Action<AsyncGPUReadbackRequest> callback;
        ComputeBuffer mask, a, b, field, points, result;
        TunnelGrid grid;
        int generation, sentGeneration, sentSteps, count, steps;
        bool pending, sentImage, disposed;
        public bool Failed {get; private set;}
        public int ReadySteps {get; private set;}
        public Vector3[] Flow {get; private set;}
        public static bool Supported => SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback;

        public GpuTunnel(ComputeShader shader)
        {
            this.shader=shader;
            init=shader.FindKernel("Initialise");
            step=shader.FindKernel("Advance");
            sample=shader.FindKernel("SampleFlow");
            callback=Complete;
        }

        public void Reset(TunnelGrid geometry,Vector2[] stations,bool preview)
        {
            generation++;
            steps=ReadySteps=0;
            grid=geometry;
            count=stations.Length;
            if(mask==null)
            {
                mask=new ComputeBuffer(N,4);
                a=new ComputeBuffer(9*N,4);
                b=new ComputeBuffer(9*N,4);
                field=new ComputeBuffer(N,16);
            }
            int size=count+(preview ? N : 0);
            if(points==null || points.count<count || result.count<size)
            {
                points?.Release(); result?.Release();
                points=new ComputeBuffer(count,8);
                result=new ComputeBuffer(size,16);
                Flow=new Vector3[count];
            }
            mask.SetData(grid.solid);
            points.SetData(stations);
            shader.SetFloat("Inlet",grid.Inlet);
            shader.SetBuffer(init,"Target",a);
            shader.Dispatch(init,TunnelGrid.Width/8,TunnelGrid.Height/8,1);
        }

        public void Advance(int n,bool paint)
        {
            // The asset can be shared by a flight and a preview in one frame.
            shader.SetFloat("Inlet",grid.Inlet);
            shader.SetBuffer(step,"Mask",mask);
            shader.SetBuffer(step,"Field",field);
            for(int i=0;i<n;i++)
            {
                shader.SetBuffer(step,"Source",a);
                shader.SetBuffer(step,"Target",b);
                shader.Dispatch(step,TunnelGrid.Width/8,TunnelGrid.Height/8,1);
                var swap=a; a=b; b=swap;
            }
            steps+=n;
            if(pending) return;
            shader.SetBuffer(sample,"Field",field);
            shader.SetBuffer(sample,"Points",points);
            shader.SetBuffer(sample,"Results",result);
            shader.SetInt("Count",count);
            shader.SetInt("Paint",paint ? 1 : 0);
            int total=count+(paint ? N : 0);
            shader.Dispatch(sample,(total+63)/64,1,1);
            sentGeneration=generation;
            sentImage=paint;
            sentSteps=steps;
            pending=true;
            AsyncGPUReadback.Request(result,total*16,0,callback);
        }

        void Complete(AsyncGPUReadbackRequest request)
        {
            pending=false;
            if(disposed || generation!=sentGeneration) return;
            if(request.hasError) { Failed=true; return; }
            var data=request.GetData<Vector4>();
            for(int i=0;i<count;i++)
            {
                Vector3 v=data[i];
                if(!(v.sqrMagnitude<100)) { Failed=true; return; }
                Flow[i]=v;
            }
            if(sentImage)
                for(int i=0;i<N;i++)
                {
                    Vector4 v=data[count+i];
                    grid.SetSpeed(i,Mathf.Sqrt(v.x*v.x+v.y*v.y));
                }
            ReadySteps=sentSteps;
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            mask?.Release(); a?.Release(); b?.Release(); field?.Release();
            points?.Release(); result?.Release();
        }
    }
}
