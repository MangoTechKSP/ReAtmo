using System.Collections.Generic;
using UnityEngine;

// Deterministic stand-ins for the Unity scene. Geometry, plume physics,
// history, segment buffer, port discovery and camera mask use production code.
namespace ReAtmo
{
    static class Time
    {
        public static int frameCount;
        public static float unscaledTime => frameCount / 50f;
    }

    class Transform
    {
        public Vector3 position;
        public Vector3 forward = Vector3.down, up = Vector3.up;
        public int GetInstanceID() => GetHashCode();
    }

    static class FlightGlobals { public static List<Vessel> VesselsLoaded => null; }
    class CelestialBody
    {
        public Vector3d position => new Vector3d(0, -6371000, 0);
        public bool atmosphereContainsOxygen => true;
        public bool ocean => true;
        public double GeeASL => 1;
    }
    class Vessel
    {
        public CelestialBody mainBody = new CelestialBody();
        public List<Part> parts = new List<Part>();
        public Transform ReferenceTransform = new Transform();
        public Vector3d GetWorldPos3D() => ReferenceTransform.position;
        public Vector3 upAxis => Vector3.up;
        public Vector3d srf_velocity = new Vector3d(0, 1050, 0);
        public double atmDensity = 0.16, atmosphericTemperature = 217, staticPressurekPa = 10;
        public double altitude => ReferenceTransform.position.y;
        public double terrainAltitude => 0;
        public bool packed => false;
        public bool Landed => false;
        public bool Splashed => false;
    }

    class ModuleEngines
    {
        public Part part;
        public Vessel vessel => part.vessel;
        public int GetInstanceID() => GetHashCode();
        public float finalThrust = 12000;
        public List<Transform> thrustTransforms = new List<Transform> {new Transform()};
        public List<float> thrustTransformMultipliers => null;
        public EngineType engineType => default;
        public class Fuel { public string name; }
        public List<Fuel> propellants = new List<Fuel>();
    }

    class Part
    {
        public Vessel vessel;
        public List<ModuleEngines> Modules = new List<ModuleEngines>();
        public List<FXGroup> fxGroups = new List<FXGroup>();
        public List<EffectBehaviour> Effects = new List<EffectBehaviour>();
        public int Scans;
        public void GetComponents(List<EffectBehaviour> results)
        {
            Scans++;
            results.Clear();
            results.AddRange(Effects);
        }
    }

    class ParticleSystemRenderer { public bool forceRenderingOff, enabled = true; }
    class ParticleSystem
    {
        public string name;
        public ParticleSystemRenderer renderer = new ParticleSystemRenderer();
        public T GetComponent<T>() where T: class => renderer as T;
    }
    class FXGroup { public List<ParticleSystem> fxEmittersNewSystem = new List<ParticleSystem>(); }
    class KSPParticleEmitter { public ParticleSystem ps = new ParticleSystem(); }
    class EffectBehaviour { public Part hostPart; public string instanceName; }
    class ModelParticleFX : EffectBehaviour { }
    class ModelMultiParticleFX : EffectBehaviour { }
    class PrefabParticleFX : EffectBehaviour { }
    class PrefabMultiParticleFX : EffectBehaviour
    {
        public string prefabName = "fx_smokeTrail_medium_thin";
        readonly List<ParticleSystem> emitters = new List<ParticleSystem> {new ParticleSystem()};
        public ParticleSystemRenderer Renderer => emitters[0].renderer;
    }
}

class ModelMultiShurikenPersistFX : ReAtmo.EffectBehaviour
{
    readonly List<PersistentKSPShurikenEmitter> persistentEmitters =
        new List<PersistentKSPShurikenEmitter> {new PersistentKSPShurikenEmitter()};
    public ReAtmo.ParticleSystemRenderer Renderer => persistentEmitters[0].pe.renderer;
}
class PersistentKSPShurikenEmitter { public ReAtmo.ParticleSystem pe = new ReAtmo.ParticleSystem(); }
