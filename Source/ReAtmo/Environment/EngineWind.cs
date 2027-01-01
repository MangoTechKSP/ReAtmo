using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // One snapshot per physics tick. All positions are relative to the
    // active craft, so a floating-origin shift cannot move a jet between ticks.
    internal sealed class EngineWind
    {
        readonly List<ModuleEngines> engines=new List<ModuleEngines>();
        internal const int Capacity = 48;
        internal enum PlumeFuel : byte { Liquid, Solid, Jet, Hydrogen, Methane, Ion }
        internal struct PlumePort
        {
            public Transform Transform;
            public float Thrust;
            public PlumeFuel Fuel;
        }
        // Separate from the smoke/contrail classification and from the
        // thrust-weighted centre used by surface effects.
        internal readonly PlumePort[] Plumes = new PlumePort[Capacity];
        readonly Part[] sources=new Part[Capacity];
        public readonly ExhaustJet[] Jets=new ExhaustJet[Capacity];
        public readonly int[] PortIds = new int[Capacity];
        public readonly byte[] Fuels = new byte[Capacity];
        public int Count {get; private set;}
        public Vessel Owner {get; private set;}
        public Vector3 Nozzle, Direction, Up;
        public float Thrust;
        int partCount;
        float refresh;
        bool nearby;

        public void Clear()
        {
            engines.Clear();
            System.Array.Clear(sources,0,Count);
            System.Array.Clear(Plumes,0,Count);
            Count=partCount=0;
            Owner=null;
            Thrust=0;
            refresh=0;
        }

        void Collect(Vessel craft)
        {
            foreach(var part in craft.parts)
                if(part!=null)
                    for(int i=0;i<part.Modules.Count;i++)
                        if(part.Modules[i] is ModuleEngines e) engines.Add(e);
        }

        public bool IsOwnerPort(int index) => sources[index] != null && sources[index].vessel == Owner;

        internal Part Source(int index) => sources[index];

        // The compact list can move when a different motor cuts off.
        // Never attach an old trail to the new occupant of its slot.
        internal int TrailPort(int hint, int id, byte fuel)
        {
            bool Matches(int i) => PortIds[i] == id && Fuels[i] == fuel &&
                IsOwnerPort(i) && Plumes[i].Transform != null;
            if ((uint)hint < (uint)Count && Matches(hint)) return hint;
            for (int i = 0; i < Count; i++)
                if (Matches(i)) return i;
            return -1;
        }

        // Use the firing module, not the whole part. A dual-mode engine
        // can switch from an air-breathing jet to a closed-cycle rocket.
        internal static bool AirBreathing(EngineType type, bool hasIntake) =>
            hasIntake || type == EngineType.Turbine || type == EngineType.ScramJet;

        public bool HasTrailSource(bool smoke, bool contrails)
        {
            for (int i = 0; i < Count; i++)
            {
                byte fuel = Fuels[i];
                if ((fuel == 1 && smoke || fuel == 2 && contrails) && IsOwnerPort(i)) return true;
            }
            return false;
        }

        public void Update(Vessel vessel, bool includeNearby = true)
        {
            if(vessel!=Owner || partCount!=vessel.parts.Count || nearby!=includeNearby || Time.unscaledTime>=refresh)
            {
                Clear();
                Owner=vessel;
                partCount=vessel.parts.Count;
                refresh=Time.unscaledTime+0.6f;
                nearby = includeNearby;
                Collect(vessel);
                var loaded=FlightGlobals.VesselsLoaded;
                if(includeNearby && loaded!=null)
                    foreach(var other in loaded)
                        if(other!=null && other!=vessel && !other.packed && other.mainBody==vessel.mainBody &&
                            (other.GetWorldPos3D()-vessel.GetWorldPos3D()).sqrMagnitude<160*160)
                            Collect(other);
            }
            Up=vessel.upAxis;
            Vector3 center=vessel.GetWorldPos3D();
            double surface=vessel.mainBody.ocean ? System.Math.Max(0,vessel.terrainAltitude) : vessel.terrainAltitude;
            float altitude=(float)(vessel.altitude-surface);
            float density=(float)vessel.atmDensity;
            Nozzle=Direction=Vector3.zero;
            Thrust=0;
            int old=Count;
            Count=0;
            foreach(var engine in engines)
            {
                if(engine==null || !(engine.finalThrust>0) || engine.thrustTransforms==null ||
                    engine.vessel==null || engine.vessel.packed || engine.part==null) continue;
                var ports=engine.thrustTransforms;
                var weights=engine.thrustTransformMultipliers;
                byte fuel = 0;
                bool combustion = false;
                PlumeFuel plume = PlumeFuel.Liquid;
                if (engine.propellants != null)
                    foreach (var propellant in engine.propellants)
                    {
                        if (propellant.name == "IntakeAir" || propellant.name == "IntakeAtm" ||
                            propellant.name == "IntakeAtmosphere") { fuel = 2; continue; }
                        if (propellant.name != "ElectricCharge" && propellant.name != "IntakeLqd" &&
                            propellant.name != "Oxidizer" && propellant.name != "StoredCharge") combustion = true;
                        if (fuel == 0 && propellant.name == "SolidFuel") fuel = 1;
                        else if (propellant.name == "LqdHydrogen") plume = PlumeFuel.Hydrogen;
                        else if (propellant.name == "LqdMethane") plume = PlumeFuel.Methane;
                        else if (propellant.name == "XenonGas") plume = PlumeFuel.Ion;
                    }
                if (fuel == 1) plume = PlumeFuel.Solid;
                if (AirBreathing(engine.engineType, fuel == 2)) plume = PlumeFuel.Jet;
                // Electric fans can consume intake air without emitting water.
                if (fuel == 2 && !combustion) fuel = 0;
                bool needsTrailKey = fuel != 0;
                int trailKey = 0;
                for(int i=0;i<ports.Count;i++)
                {
                    Transform port=ports[i];
                    if(port==null) continue;
                    float w=engine.finalThrust*(weights!=null && weights.Count==ports.Count ? weights[i] : 1f/ports.Count);
                    Vector3 origin=port.position-center;
                    if(!(w>0) || origin.sqrMagnitude>160*160) continue;
                    Vector3 axis=port.forward;
                    if(engine.vessel==vessel)
                    {
                        Direction+=axis*w;
                        Nozzle+=origin*w;
                        Thrust+=w;
                    }
                    if(Count>=Jets.Length) continue;
                    float h=altitude>=0 ? altitude+Vector3.Dot(origin,Up) : -1;
                    sources[Count]=engine.part;
                    if (needsTrailKey)
                    {
                        trailKey = unchecked(engine.GetInstanceID() * 397);
                        needsTrailKey = false;
                    }
                    // Only solid and air-breathing exhaust produce tracked trails.
                    PortIds[Count] = fuel != 0 ? trailKey ^ port.GetInstanceID() : 0;
                    Fuels[Count] = fuel;
                    Plumes[Count] = new PlumePort { Transform = port, Thrust = w, Fuel = plume };
                    Jets[Count++]=new ExhaustJet(origin,axis,w,density,Up,h);
                }
            }
            if (old > Count)
            {
                System.Array.Clear(sources, Count, old - Count);
                System.Array.Clear(Plumes, Count, old - Count);
            }
            if(Thrust>0) Nozzle/=Thrust;
            Direction=Direction.sqrMagnitude>0.001f ? Direction.normalized : -vessel.ReferenceTransform.up;
        }

        public Vector3 Sample(Vector3 offset,Part exclude)
        {
            Vector3 wind=Vector3.zero;
            for(int j=0;j<Count;j++)
                if(!ReferenceEquals(exclude,sources[j])) wind+=Jets[j].Sample(offset,Up);
            return Vector3.ClampMagnitude(wind,115);
        }

        public void Precipitation(PlanetView view,Vector3 offset)
        {
            view.JetCount=0;
            for(int j=0;j<Count && view.JetCount<view.JetStart.Length;j++)
            {
                var jet=Jets[j];
                Vector3 p=offset*1000+jet.Origin;
                if(p.sqrMagnitude>145*145) continue;
                int k=view.JetCount++;
                view.JetStart[k]=new Vector4(p.x,p.y,p.z,jet.Width);
                view.JetVector[k]=new Vector4(jet.Axis.x,jet.Axis.y,jet.Axis.z,jet.Momentum);
            }
        }

        public void SurfaceWash(PlanetView view,Vector3 offset,bool sea)
        {
            for(int j=0;j<Count && view.WashCount<view.WashCenter.Length;j++)
            {
                var jet=Jets[j];
                if(jet.GroundSpeed<3) continue;
                Vector3 p=offset*1000+jet.Ground;
                if(p.sqrMagnitude>240*240) continue;
                float strength=Mathf.InverseLerp(3,56,jet.GroundSpeed);
                view.WashCenter[view.WashCount++]=new Vector4(p.x,p.y,p.z,sea ? -strength : strength);
            }
        }
    }
}
