using System;
using System.Collections.Generic;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine;

namespace ReAtmo
{
    // Active-craft overrides belong to the flight instance only. The editor
    // and in-flight tunnel have independent state and never modify a part.
    internal sealed class Aerodynamics
    {
        sealed class Station
        {
            public Part Part;
            public ModuleParachute Chute;
            public Vector3 Size;
            public float HalfDiagonal;
            // Scratch for the two passes of Project or Rasterise. Each invocation
            // writes its own coordinates before the bounds-dependent second pass.
            public Vector3 Projected;
            public float Exposed=1, BodyLift;
            public Part.DragModel Drag;
            public bool Replaced, Shielded;
            public float CellX, CellY;
            public Vector3 Flow=Vector3.right;
            public Vector4 FlightSample;
            public Vector3 Box, VolumeCentre;
            public ModuleLiftingSurface[] Wings;
            public float[] Lift;
            public bool[] InternalDrag;
            public Transform[] Foils;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;

            public void Replace()
            {
                if (Replaced) return;
                Drag=Part.dragModel;
                BodyLift=Part.bodyLiftMultiplier;
                Replaced=true;
                Part.dragModel=Part.DragModel.NONE;
                Part.bodyLiftMultiplier=0;
                for(int i=0;i<Wings.Length;i++)
                {
                    if(Wings[i]==null) continue;
                    Lift[i]=Wings[i].deflectionLiftCoeff;
                    InternalDrag[i]=Wings[i].useInternalDragModel;
                    Wings[i].useInternalDragModel=false;
                    Wings[i].deflectionLiftCoeff=0;
                }
            }

            public void Restore()
            {
                if (!Replaced) return;
                if (Part!=null)
                {
                    Part.dragModel=Drag;
                    Part.bodyLiftMultiplier=BodyLift;
                }
                for(int i=0;i<Wings.Length;i++)
                    if(Wings[i]!=null)
                    {
                        Wings[i].deflectionLiftCoeff=Lift[i];
                        Wings[i].useInternalDragModel=InternalDrag[i];
                    }
                Replaced=false;
            }

            public Vector3 Normal(int i,Transform frame)
            {
                Transform axis = Foils[i]!=null ? Foils[i] : frame;
                return Wings[i].transformDir==ModuleLiftingSurface.TransformDir.X ? axis.right :
                    Wings[i].transformDir==ModuleLiftingSurface.TransformDir.Z ? axis.forward : axis.up;
            }

            public float Extent(Transform frame,Vector3 direction)
            {
                Vector3 q=frame.InverseTransformDirection(direction);
                return Mathf.Abs(q.x)*Size.x+Mathf.Abs(q.y)*Size.y+Mathf.Abs(q.z)*Size.z;
            }
        }

        readonly List<Station> stations=new List<Station>();
        readonly ExposureGrid exposure=new ExposureGrid();
        Vessel vessel;
        Part root;
        float angle=5, speed=55, lastAngle=999, lastSpeed;
        bool tunnel, tunnelTogglePending;
        private static readonly GUILayoutOption[] TunnelImageLayout = { GUILayout.Width(400), GUILayout.Height(200) };
        TunnelGrid grid;
        int iterations, replaced, consumed, precision = 1;
        GpuTunnel gpu;
        FlightFlow volume;
        Vector3 sampledDirection;
        float volumeTime, nextShapeCheck, cellMetres;
        Transform volumeAxes;
        int sampledSteps;
        bool volumeFailed;

        void ResetVolume()
        {
            // A previous worker owns only its arrays. Dropping the reference
            // invalidates its result without waiting on the physics thread.
            volume=null;
            volumeAxes=null;
            volumeTime=0;
            sampledSteps=0;
            sampledDirection=Vector3.zero;
        }
        bool cpuOnly;
        Vector2[] probes;
        float nextImage, nextRead;
        int generation;
        void Fallback(Exception error)
        {
            gpu?.Dispose();
            gpu=null;
            cpuOnly=true;
            lastAngle=999;
            Log.Warn("GPU airflow unavailable, switching to CPU: "+error.Message);
        }
        Texture2D image;
        float nextPaint, refreshEditor, nextProjection, accumulator;
        Vector3 lastDirection;
        int previewMode;
        Vector2 previewLoads;
        Vector3 lastForce;
        float lastMach;

        public void Clear()
        {
            foreach (var station in stations) station.Restore();
            if (image!=null) UnityEngine.Object.Destroy(image);
            image=null;
            gpu?.Dispose();
            gpu=null;
            grid=null;
            ResetVolume();
            accumulator=0; replaced=iterations=0; lastMach=0;
            root=null;
            vessel=null;
            stations.Clear();
            tunnel = tunnelTogglePending = false;
            previewLoads = Vector2.zero;
            lastForce=Vector3.zero;
        }

        bool Matches(List<Part> parts,Vessel craft)
        {
            if(vessel!=craft || stations.Count!=parts.Count || root==null) return false;
            for(int i=0;i<parts.Count;i++)
                if(!ReferenceEquals(stations[i].Part,parts[i]) || stations[i].Shielded!=parts[i].ShieldedFromAirstream) return false;
            if(HighLogic.LoadedSceneIsEditor && Time.unscaledTime>=refreshEditor)
            {
                refreshEditor=Time.unscaledTime+0.35f;
                foreach(var s in stations)
                    if(s.Part==null || s.Part.transform.localPosition!=s.LocalPosition ||
                        s.Part.transform.localRotation!=s.LocalRotation) return false;
            }
            return true;
        }

        void Bind(List<Part> parts,Vessel craft,Aerodynamics current=null)
        {
            if(Matches(parts,craft)) return;
            foreach(var station in stations) station.Restore();
            stations.Clear();
            refreshEditor=Time.unscaledTime+1;
            vessel=craft;
            root=parts[0];
            lastAngle=999;
            iterations=0;
            nextProjection=0;
            lastDirection=Vector3.zero;
            ResetVolume();
            for(int i=0;i<parts.Count;i++)
            {
                Part part=parts[i];
                Vector3 size=part.DragCubes!=null ? part.DragCubes.WeightedSize : Vector3.zero;
                if(size.sqrMagnitude<0.001f) size=Vector3.one*0.5f;
                var wings=part.FindModulesImplementing<ModuleLiftingSurface>().ToArray();
                var s=new Station {
                    Part=part, Size=size, HalfDiagonal=0.5f*size.magnitude,
                    Shielded=part.ShieldedFromAirstream, Wings=wings, Lift=new float[wings.Length], Foils=new Transform[wings.Length],
                    InternalDrag=new bool[wings.Length], LocalPosition=part.transform.localPosition,
                    LocalRotation=part.transform.localRotation,
                    Chute=part.FindModuleImplementing<ModuleParachute>()
                };
                for(int j=0;j<wings.Length;j++)
                {
                    var wing=wings[j];
                    string modelName=(wing as ModuleControlSurface)?.transformName ?? wing.transformName;
                    s.Foils[j]=string.IsNullOrEmpty(modelName) ? null : part.FindModelTransform(modelName);
                    s.Lift[j]=wing.deflectionLiftCoeff;
                    if(current!=null && i<current.stations.Count)
                    {
                        Station live=current.stations[i];
                        if(live.Part==part && live.Replaced && j<live.Wings.Length && live.Wings[j]==wing)
                            s.Lift[j]=live.Lift[j];
                    }
                }
                stations.Add(s);
            }
        }

        void Project(Vector3 velocity,Vector3 up)
        {
            Vector3 forward=velocity.normalized;
            Transform rootFrame=root.transform;
            Vector3 local=rootFrame.InverseTransformDirection(forward);
            if(Time.unscaledTime<nextProjection && Vector3.Dot(lastDirection,local)>0.9986f) return;
            lastDirection=local;
            nextProjection=Time.unscaledTime+0.24f;
            Vector3 side=Vector3.Cross(up,forward);
            if(side.sqrMagnitude<0.001f) side=Vector3.Cross(rootFrame.right,forward);
            if(side.sqrMagnitude<0.001f) side=Vector3.Cross(rootFrame.up,forward);
            side.Normalize();
            up=Vector3.Cross(forward,side);
            Vector3 origin=rootFrame.position;
            float extent=0;
            foreach(var s in stations)
            {
                Vector3 p=s.Part.transform.position-origin;
                Vector3 center=new Vector3(Vector3.Dot(p,side),Vector3.Dot(p,up),Vector3.Dot(p,forward));
                s.Projected=center;
                extent=Mathf.Max(extent,Mathf.Max(Mathf.Abs(center.x),Mathf.Abs(center.y))+s.HalfDiagonal);
            }
            exposure.Begin(stations.Count,extent);
            for(int i=0;i<stations.Count;i++)
            {
                Station s=stations[i];
                if(s.Part.ShieldedFromAirstream) continue;
                Transform frame=s.Part.transform;
                exposure.Project(i,s.Projected,new Vector3(s.Extent(frame,side),s.Extent(frame,up),s.Extent(frame,forward)));
            }
            for(int i=0;i<stations.Count;i++) stations[i].Exposed=exposure.Fraction(i);
        }

        static Vector3 Force(Station s, Transform frame, Vector3 velocity, Vector3 up, float rho, float sound, float fluid, Vector3 inlet, Transform axes=null)
        {
            float magnitude=velocity.magnitude;
            if(magnitude<0.01f) return Vector3.zero;
            Vector3 axis=velocity/magnitude;
            float pressure=0;
            if (fluid>0)
            {
                if (axes==null) pressure=AirLoads.ApplyTunnel(ref velocity,inlet,up,magnitude,sound,s.Flow,fluid);
                else
                {
                    Vector4 q=s.FlightSample;
                    Vector3 relative=axes.TransformDirection(new Vector3(-q.z,q.x,q.y));
                    pressure=AirLoads.ApplyFlight(ref velocity,inlet,magnitude,sound,relative,q.w,fluid);
                }
                pressure*=s.Exposed;
            }
            if (pressure!=0) pressure=AirLoads.LocalPressureCoefficient(pressure,magnitude,velocity);
            Vector3 n=frame.InverseTransformDirection(axis);
            Vector3 a=s.Size;
            float area=Mathf.Abs(n.x)*a.y*a.z+Mathf.Abs(n.y)*a.x*a.z+Mathf.Abs(n.z)*a.x*a.y;
            if(s.Wings.Length>0) area*=0.17f;
            Vector3 load=AirLoads.Evaluate(velocity,rho,sound,area,s.Exposed,Vector3.zero,0,pressure);
            for(int j=0;j<s.Wings.Length;j++)
                if(s.Wings[j]!=null)
                    load+=AirLoads.Evaluate(velocity,rho,sound,0,1,s.Normal(j,frame),3.52f*Mathf.Abs(s.Lift[j]),0);
            return load;
        }

        private void Rasterise(Vector3 forward, Vector3 up, float pitch)
        {
            if (grid == null) grid=new TunnelGrid(precision);
            if(!cpuOnly && gpu==null && GpuTunnel.Supported)
            {
                var shader=ShaderLibrary.FindCompute("Airflow");
                if(shader!=null) gpu=new GpuTunnel(shader);
            }
            if(probes==null || probes.Length!=stations.Count) probes=new Vector2[stations.Count];
            grid.Clear(lastSpeed,gpu==null);
            iterations=consumed=0;
            accumulator=0;
            nextRead=0;
            lastAngle=pitch;
            Vector3 anchor=((Part)root).transform.position;
            float min=0,max=0,bottom=0,top=0;
            foreach (var s in stations)
            {
                if (s.Part == null) continue;
                Vector3 p=s.Part.transform.position-anchor;
                float r=s.HalfDiagonal, x=-Vector3.Dot(forward,p), y=Vector3.Dot(up,p);
                s.Projected=new Vector3(x,y,0);
                min=Mathf.Min(min,x-r); max=Mathf.Max(max,x+r);
                bottom=Mathf.Min(bottom,y-r); top=Mathf.Max(top,y+r);
            }
            float resolution = grid.Columns/(float)TunnelGrid.Width;
            float scale=resolution*Mathf.Min(33f/Mathf.Max(0.1f,max-min),18f/Mathf.Max(0.1f,top-bottom));
            float angleRad=-pitch*Mathf.Deg2Rad, sn=Mathf.Sin(angleRad), cs=Mathf.Cos(angleRad);
            for (int i=0; i<stations.Count; ++i)
            {
                var s=stations[i];
                s.Flow=Vector3.right;
                if (s.Part==null || s.Part.ShieldedFromAirstream) continue;
                float x=(s.Projected.x-(min+max)*0.5f)*scale;
                float y=(s.Projected.y-(bottom+top)*0.5f)*scale;
                float cx=grid.Columns*0.4f+x*cs-y*sn,cy=grid.Rows*0.5f+y*cs+x*sn;
                Transform frame=s.Part.transform;
                float w=s.Extent(frame,forward)*scale, h=s.Extent(frame,up)*scale;
                grid.Obstacle(cx,cy,w,h,angleRad);
                s.CellX=cx-(Mathf.Abs(cs)*w+Mathf.Abs(sn)*h)*0.5f-Mathf.Max(1.25f, 1.4f*resolution); s.CellY=cy;
                probes[i]=new Vector2(s.CellX,s.CellY);
            }
            gpu?.Reset(grid,probes,tunnel);
        }

        void AdvanceGrid(Vector3 forward,Vector3 up,float pitch,float airspeed,float dt)
        {
            if(generation!=ShaderLibrary.Generation)
            {
                gpu?.Dispose(); gpu=null; cpuOnly=false;
                generation=ShaderLibrary.Generation; lastAngle=999;
            }
            try
            {
                if(gpu!=null && gpu.Failed) throw new InvalidOperationException("readback failed");
                if(grid==null || Mathf.Abs(Mathf.DeltaAngle(pitch,lastAngle))>(tunnel?0.4f:5f) ||
                    Mathf.Abs(airspeed-lastSpeed)>Mathf.Max(12f,0.25f*lastSpeed) || lastAngle==999)
                {
                    lastSpeed=airspeed;
                    Rasterise(forward,up,pitch);
                }
                if(gpu!=null && gpu.ReadySteps>consumed)
                {
                    consumed=iterations=gpu.ReadySteps;
                    for(int i=0;i<stations.Count;i++)
                        stations[i].Flow=Vector3.Lerp(stations[i].Flow,gpu.Flow[i],0.24f);
                }
                // Bound catch-up work and reduce the cadence after settling.
                float resolution = grid.Columns / (float)TunnelGrid.Width;
                float rate=iterations<100*resolution ? (gpu!=null ? 135f : 65f) : 18f;
                if (gpu!=null) rate*=resolution;
                accumulator=Mathf.Min(3,accumulator+dt*rate);
                int n=(int)accumulator;
                if(n==0) return;
                accumulator-=n;
                if(gpu!=null)
                {
                    bool paint=tunnel && Time.unscaledTime>=nextImage;
                    bool read=paint || Time.unscaledTime>=nextRead;
                    gpu.Advance(n,paint,read);
                    if(read) nextRead=Time.unscaledTime+(iterations<50 ? 0.022f : 0.045f);
                    if(paint) nextImage=Time.unscaledTime+0.12f;
                    return;
                }
                for(int i=0;i<n;i++) grid.Step(i==n-1);
                iterations+=n;
                foreach(var s in stations)
                    s.Flow=Vector3.Lerp(s.Flow,grid.Probe(s.CellX,s.CellY),0.24f);
            }
            catch(Exception e) when(!cpuOnly)
            {
                Fallback(e);
                Rasterise(forward,up,pitch);
            }
        }

        float FluidWeight(float mach)
        {
            // D2Q9 resolves low-speed flow. Fade its contribution through the
            // transonic range and retain compressible panel loads at high Mach.
            float resolution=grid==null ? 1f : grid.Columns/(float)TunnelGrid.Width;
            return Mathf.InverseLerp(5*resolution,50*resolution,iterations)*Mathf.InverseLerp(1.05f,0.6f,mach);
        }

        void SetPrecision(int quality)
        {
            if (precision==quality) return;
            precision=quality;
            grid=null;
            ResetVolume();
            accumulator=0;
            iterations=consumed=0;
            lastAngle=999;
            if(image!=null) UnityEngine.Object.Destroy(image);
            image=null;
        }

        void BuildVolume(Transform axes)
        {
            if (volume==null) volume=new FlightFlow(precision,stations.Count);
            else volume.Clear();
            volumeAxes=axes;
            nextShapeCheck=Time.unscaledTime+0.5f;
            sampledSteps=0;
            sampledDirection=Vector3.zero;
            Vector3 origin=root.transform.position, lo=Vector3.zero, hi=Vector3.zero;
            foreach (var station in stations)
            {
                if (station.Shielded) continue;
                Transform frame=station.Part.transform;
                Vector3 p=axes.InverseTransformDirection(frame.position-origin);
                station.VolumeCentre=new Vector3(-p.y,-p.z,p.x);
                station.Box=new Vector3(station.Extent(frame,axes.up),station.Extent(frame,axes.forward),
                    station.Extent(frame,axes.right));
                lo=Vector3.Min(lo,station.VolumeCentre-station.Box*0.5f);
                hi=Vector3.Max(hi,station.VolumeCentre+station.Box*0.5f);
            }
            Vector3 span=Vector3.Max(hi-lo,Vector3.one*0.01f);
            Vector3 cells=new Vector3(volume.Width-1,volume.Height-1,volume.Depth-1);
            float scale=Mathf.Min(0.58f*cells.x/span.x,Mathf.Min(0.58f*cells.y/span.y,0.64f*cells.z/span.z));
            cellMetres=1/scale;
            Vector3 offset=(cells-(hi+lo)*scale)*0.5f;
            for (int i=0;i<stations.Count;i++)
            {
                var station=stations[i];
                if (station.Shielded) continue;
                volume.Obstacle(i,offset+station.VolumeCentre*scale,station.Box*scale);
            }
        }

        bool ShapeChanged(Transform axes)
        {
            if (axes!=volumeAxes) return true;
            if (Time.unscaledTime<nextShapeCheck) return false;
            nextShapeCheck=Time.unscaledTime+0.5f;
            Vector3 origin=root.transform.position;
            // Ignore subcell joint flex. Rebuild for hinges, swept wings and
            // docking changes that move a face by at least half a voxel.
            float limit=cellMetres*cellMetres;
            foreach (var station in stations)
            {
                if (station.Shielded) continue;
                Transform frame=station.Part.transform;
                Vector3 p=axes.InverseTransformDirection(frame.position-origin);
                if ((station.VolumeCentre-new Vector3(-p.y,-p.z,p.x)).sqrMagnitude>0.25f*limit) return true;
                Vector3 box=new Vector3(station.Extent(frame,axes.up),station.Extent(frame,axes.forward),
                    station.Extent(frame,axes.right));
                if ((box-station.Box).sqrMagnitude>limit) return true;
            }
            return false;
        }

        float AdvanceVolume(Transform axes, Vector3 inlet)
        {
            if (volumeFailed) return 0;
            if (volume==null || (!volume.Busy && ShapeChanged(axes))) BuildVolume(axes);
            if (axes!=volumeAxes) return 0;
            Vector3 local=axes.InverseTransformDirection(inlet);
            Vector3 direction=new Vector3(local.y,local.z,-local.x);
            // One pending job at most, including during physics time warp.
            volumeTime=Mathf.Min(2,volumeTime+TimeWarp.fixedDeltaTime*(sampledSteps<48 ? 48 : 18));
            if (!volume.Busy)
            {
                if (volume.Failure!=null)
                {
                    Log.Warn("3D airflow unavailable, using grid loads: "+volume.Failure.Message);
                    volumeFailed=true;
                    ResetVolume();
                    return 0;
                }
                if (volume.Steps>0 && (volume.Steps!=sampledSteps || sampledDirection!=volume.Direction))
                {
                    float blend=sampledSteps==0 || volume.Steps<=sampledSteps ? 1 : 0.32f;
                    for (int i=0;i<stations.Count;i++)
                        stations[i].FlightSample=Vector4.Lerp(stations[i].FlightSample,volume.Results[i],blend);
                    sampledSteps=volume.Steps;
                    sampledDirection=volume.Direction;
                }
                int count=(int)volumeTime;
                if (count>0)
                {
                    volumeTime-=count;
                    volume.Queue(direction,count);
                }
            }
            float alignment=Mathf.InverseLerp(0.90f,0.995f,Vector3.Dot(direction,sampledDirection));
            return alignment*Mathf.InverseLerp(4,32,sampledSteps)*Mathf.InverseLerp(1.05f,0.6f,lastMach);
        }

        public void FixedStep(Vessel craft,Vector3 air,int mode,int quality,EngineWind jets)
        {
            if(craft==null || craft.packed || !craft.loaded || craft.isEVA ||
               craft.atmDensity<0.0001 || craft.parts.Count==0 || craft.ReferenceTransform==null)
            {
                Clear();
                return;
            }
            foreach(var part in craft.parts)
                if(part==null) { Clear(); return; }
            Bind(craft.parts,craft);
            if(mode==2) SetPrecision(quality);
            var tr=craft.ReferenceTransform;
            Vector3 up=-tr.forward;
            Vector3 groundVelocity=(Vector3)craft.srf_velocity;
            Vector3 velocity=groundVelocity-air;
            float sound=Mathf.Max(1,(float)craft.speedOfSound);
            float rho=(float)craft.atmDensity;
            lastMach=velocity.magnitude/sound;
            if(float.IsNaN(lastMach) || float.IsInfinity(lastMach) || float.IsNaN(rho))
            {
                Clear();
                return;
            }
            float fluid=0;
            Vector3 inlet=Vector3.zero;
            if(velocity.sqrMagnitude>0.01f) Project(velocity,up);
            if(mode==2 && lastMach<1.05f && velocity.sqrMagnitude>4)
            {
                inlet=velocity.normalized;
                fluid=AdvanceVolume(tr,inlet);
            }
            else if (volume!=null)
            {
                // Keep the buffers through stalls or crossings of Mach 1.
                // An idle field is reinitialised before its next use.
                volumeAxes=null;
                sampledSteps=0;
                volumeTime=0;
            }
            lastForce=Vector3.zero;
            replaced=0;
            Vector3 center=craft.CoM;
            Vector3 origin=jets!=null ? (Vector3)craft.GetWorldPos3D() : center;
            foreach(var s in stations)
            {
                Part part=s.Part;
                Rigidbody rb=part.Rigidbody;
                // A deployed canopy and hydrodynamic drag have distinct force models.
                bool canopy=s.Chute!=null && (s.Chute.deploymentState==ModuleParachute.deploymentStates.DEPLOYED ||
                    s.Chute.deploymentState==ModuleParachute.deploymentStates.SEMIDEPLOYED);
                if(rb==null || rb.isKinematic || canopy || part.submergedPortion>0 || part.ShieldedFromAirstream)
                {
                    s.Restore();
                    continue;
                }
                Transform frame=part.transform;
                Vector3 position=frame.TransformPoint(s.Wings.Length>0 ? part.CoLOffset : part.CoPOffset);
                Vector3 rotation=Vector3.Cross(rb.angularVelocity,position-center);
                Vector3 local=velocity+rotation;
                if(jets!=null) local-=jets.Sample(position-origin,part);
                Vector3 force=Force(s,frame,local,up,rho,sound,fluid,inlet,tr);
                if(mode==0)
                {
                    // Stock KSP still supplies the still-air load. Only apply
                    // the difference due to wind, at the same centre of pressure.
                    s.Restore();
                    force-=Force(s,frame,groundVelocity+rotation,up,rho,sound,0,Vector3.zero);
                    force=AirLoads.LimitWindDelta(force,air,rb.mass,TimeWarp.fixedDeltaTime);
                }
                if(float.IsNaN(force.sqrMagnitude) || float.IsInfinity(force.sqrMagnitude))
                {
                    s.Restore();
                    continue;
                }
                if(mode!=0) { s.Replace(); replaced++; }
                // Limit the impulse to a fraction of local momentum at high time warp.
                float limit=rb.mass*0.40f*Mathf.Max(1,local.magnitude)/Mathf.Max(0.001f,TimeWarp.fixedDeltaTime);
                force=Vector3.ClampMagnitude(force,limit);
                lastForce+=force;
                rb.AddForceAtPosition(force,position,ForceMode.Force);
            }
        }

        public string Status
        {
            get
            {
                int stockSignals=0;
                foreach(var s in stations)
                {
                    if(!s.Replaced || s.Part==null) continue;
                    if(s.Part.dragModel!=Part.DragModel.NONE || s.Part.bodyLiftMultiplier!=0 ||
                        Mathf.Abs(s.Part.dragScalar)>0.001f || Mathf.Abs(s.Part.bodyLiftScalar)>0.001f) stockSignals++;
                    foreach(var w in s.Wings)
                        if(w!=null && (w.deflectionLiftCoeff!=0 || w.liftForce.sqrMagnitude+w.dragForce.sqrMagnitude>1e-6f))
                            stockSignals++;
                }
                return "overrides="+replaced+" solver="+(volume!=null ? "D3Q19" : gpu!=null ? "GPU" : grid==null ? "grid" : "CPU")+
                    " stations="+stations.Count+" mach="+lastMach.ToString("F2")+" forceKN="+lastForce.magnitude.ToString("F2")+
                    " flowSteps="+(volume!=null ? sampledSteps : iterations)+" stockSignals="+stockSignals;
            }
        }

        public void Panel(int mode,int quality,Aerodynamics current)
        {
            bool editor = HighLogic.LoadedSceneIsEditor;
            Vessel craft = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if (!editor && craft == null) { Clear(); return; }
            var parts = editor ? EditorLogic.fetch?.ship?.parts : craft.parts;
            if (parts == null || parts.Count == 0) { Clear(); return; }

            EventType phase = Event.current.type;
            // Opening or closing changes the set of controls in the next layout.
            if (phase == EventType.Layout && tunnelTogglePending)
            {
                tunnelTogglePending = false;
                if (tunnel) Clear();
                else
                {
                    tunnel = true;
                    lastAngle = 999;
                }
            }
            if (GUILayout.Button(UI.Loc.T(tunnel ? "tunnel_close" : "tunnel_open")))
                tunnelTogglePending = true;
            if (!tunnel) return;

            previewMode = mode == 2 ? 2 : 1;
            GUILayout.Label(string.Format("{0}  {1:F1}°     {2:F0} m/s",UI.Loc.T("tunnel_aoa"),angle,speed));
            GUILayout.BeginHorizontal();
            angle = GUILayout.HorizontalSlider(angle,-22f,22f);
            if (Settings.ResetButton.Draw(angle != 5f)) angle = 5f;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            speed = GUILayout.HorizontalSlider(speed,5f,190f);
            if (Settings.ResetButton.Draw(speed != 55f)) speed = 55f;
            GUILayout.EndHorizontal();
            if (phase == EventType.Repaint) RepaintTunnel(parts,craft,current,editor,quality);

            GUILayout.Label(UI.Loc.T(previewMode==2 ? "opt_aero_fluid" : "opt_aero_grid")+(gpu!=null ? "  GPU" : "  CPU"));
            GUILayout.Label(grid != null ? $"{grid.Columns} × {grid.Rows}" : UI.Loc.T("tunnel_preparing"));
            if (image != null) GUILayout.Label(image,TunnelImageLayout);
            else GUILayout.Label(GUIContent.none,TunnelImageLayout);
            GUILayout.Label(string.Format(UI.Loc.T("tunnel_forces")+"  {0:F2} / {1:F2} kN",previewLoads.x,previewLoads.y));
            GUILayout.Label(UI.Loc.T("tunnel_hint"));
        }

        private void RepaintTunnel(List<Part> parts,Vessel craft,Aerodynamics current,bool editor,int quality)
        {
            foreach (var part in parts)
                if (part == null) return;
            Transform tr = editor ? parts[0].transform : craft.ReferenceTransform;
            if (tr == null) return;
            Bind(parts,craft,current);
            SetPrecision(quality);
            bool horizontal = editor && EditorDriver.editorFacility == EditorFacility.SPH;
            Vector3 forward = horizontal ? Vector3.forward : tr.up;
            Vector3 up = horizontal ? Vector3.up : -tr.forward;
            AdvanceGrid(forward,up,angle,speed,Time.unscaledDeltaTime);
            if (grid == null) return;
            if (image == null)
            {
                image = new Texture2D(grid.Columns,grid.Rows,TextureFormat.RGB24,false);
                image.filterMode = FilterMode.Point;
                nextPaint = 0;
            }
            float now = Time.realtimeSinceStartup;
            if (now >= nextPaint)
            {
                grid.Paint();
                image.SetPixels32(grid.Pixels);
                image.Apply(false,false);
                nextPaint = now + 0.15f;
            }

            Vector3 test = (forward*Mathf.Cos(angle*Mathf.Deg2Rad)-up*Mathf.Sin(angle*Mathf.Deg2Rad))*speed;
            Vector3 force = Vector3.zero;
            Project(test,up);
            Vector3 inlet = test/speed;
            float blend = previewMode == 2 ? FluidWeight(speed/340f) : 0;
            foreach (var station in stations)
                if (station.Part != null && !station.Part.ShieldedFromAirstream)
                    force += Force(station,station.Part.transform,test,up,1.225f,340f,blend,inlet);
            previewLoads = new Vector2(Vector3.Dot(force,Vector3.ProjectOnPlane(up,test).normalized),-Vector3.Dot(force,test.normalized));
        }
    }
}
