using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // Persistent buffers. Only one request may be in flight. The physics
    // loop always consumes the last completed snapshot, without a GPU fence.
    public sealed class GpuTunnel : IDisposable
    {

        readonly ComputeShader shader;
        readonly int init, step, sample;
        readonly Action<AsyncGPUReadbackRequest> callback;
        ComputeBuffer mask, a, b, field, points, result, sentResult;
        TunnelGrid grid;
        int generation, sentGeneration, sentSteps, count, steps, cells;
        bool pending, sentImage, disposed;
        public bool Failed {get; private set;}
        public int ReadySteps {get; private set;}
        public Vector3[] Flow {get; private set;}
        public static bool Supported => SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback;

        // Keep the original constructor and SampleFlow contract for mixed installs.
        readonly bool packedPreview;
        int PreviewRecords => packedPreview ? cells/4 : cells;

        public GpuTunnel(ComputeShader shader)
        {
            this.shader=shader;
            init=shader.FindKernel("Initialise");
            step=shader.FindKernel("Advance");
            packedPreview=shader.HasKernel("SampleFlowPacked");
            sample=shader.FindKernel(packedPreview ? "SampleFlowPacked" : "SampleFlow");
            callback=Complete;
        }

        public void Reset(TunnelGrid geometry,Vector2[] stations,bool preview)
        {
            generation++;
            steps=ReadySteps=0;
            grid=geometry;
            count=stations.Length;
            int requiredCells = grid.Columns * grid.Rows;
            if(mask==null || cells!=requiredCells)
            {
                mask?.Release(); a?.Release(); b?.Release(); field?.Release();
                cells = requiredCells;
                mask=new ComputeBuffer(cells,4);
                a=new ComputeBuffer(9*cells,4);
                b=new ComputeBuffer(9*cells,4);
                field=new ComputeBuffer(cells,16);
            }
            int size=count+(preview ? PreviewRecords : 0);
            if(points==null || points.count<count)
            {
                points?.Release();
                points=new ComputeBuffer(Mathf.Max(1,count),8);
                Flow=new Vector3[count];
            }
            if(result==null || result.count<size)
            {
                if(result != sentResult) result?.Release();
                result=new ComputeBuffer(Mathf.Max(1,size),16);
            }
            mask.SetData(grid.solid);
            points.SetData(stations);
            BindDimensions();
            shader.SetBuffer(init,"Target",a);
            shader.Dispatch(init,grid.Columns/8,grid.Rows/8,1);
        }

        void BindDimensions()
        {
            shader.SetInt("GridWidth",grid.Columns);
            shader.SetInt("GridHeight",grid.Rows);
            shader.SetInt("CellCount",cells);
            shader.SetFloat("Inlet",grid.Inlet);
        }

        public void Advance(int n,bool paint,bool read = true)
        {
            // Both flight and preview can dispatch against this asset in one frame.
            BindDimensions();
            shader.SetBuffer(step,"Mask",mask);
            shader.SetBuffer(step,"Field",field);
            bool sampleFlow = !pending && read;
            shader.SetInt("Capture",0);
            for(int i=0;i<n;i++)
            {
                if (sampleFlow && i==n-1) shader.SetInt("Capture",1);
                shader.SetBuffer(step,"Source",a);
                shader.SetBuffer(step,"Target",b);
                shader.Dispatch(step,grid.Columns/8,grid.Rows/8,1);
                var swap=a; a=b; b=swap;
            }
            steps+=n;
            if(!sampleFlow) return;
            shader.SetBuffer(sample,"Field",field);
            shader.SetBuffer(sample,"Points",points);
            shader.SetBuffer(sample,"Results",result);
            shader.SetInt("Count",count);
            shader.SetInt("Paint",paint ? 1 : 0);
            int total=count+(paint ? PreviewRecords : 0);
            shader.Dispatch(sample,(total+63)/64,1,1);
            sentGeneration=generation;
            sentImage=paint;
            sentSteps=steps;
            pending=true;
            sentResult=result;
            AsyncGPUReadback.Request(result,total*16,0,callback);
        }

        void Complete(AsyncGPUReadbackRequest request)
        {
            pending=false;
            ComputeBuffer completed = sentResult;
            sentResult = null;
            if(disposed || completed != result) completed?.Release();
            if(disposed || generation!=sentGeneration) return;
            if(request.hasError) { Failed=true; return; }
            var data=request.GetData<Vector4>();
            for(int i=0;i<count;i++)
            {
                Vector3 v=data[i];
                if(!(v.sqrMagnitude<100)) { Failed=true; return; }
                Flow[i]=v;
            }
            if(sentImage && packedPreview)
            {
                for(int i=0;i<PreviewRecords;i++)
                {
                    Vector4 speed=data[count+i];
                    int cell=i*4;
                    grid.SetSpeed(cell,speed.x);
                    grid.SetSpeed(cell+1,speed.y);
                    grid.SetSpeed(cell+2,speed.z);
                    grid.SetSpeed(cell+3,speed.w);
                }
            }
            else if(sentImage)
                for(int i=0;i<cells;i++)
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
            points?.Release();
            if (result != sentResult) result?.Release();
            result = null;
        }
    }
}
