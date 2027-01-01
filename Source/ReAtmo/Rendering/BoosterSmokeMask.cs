using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ReAtmo.Rendering
{
    // Stock and SmokeScreen billboards can resolve into a dotted line at
    // launch speeds. Only mask a duplicate while drawing its replacement.
    // Never stop an emitter, change its material or disable a whole FX group.
    internal sealed class BoosterSmokeMask
    {
        readonly List<Part> parts = new List<Part>();
        readonly List<EffectBehaviour> effects = new List<EffectBehaviour>();
        readonly List<ParticleSystemRenderer> smoke = new List<ParticleSystemRenderer>();
        readonly List<ParticleSystemRenderer> hidden = new List<ParticleSystemRenderer>();
        float nextScan;
        int lastFrame;
        bool failed;

        static bool SmokeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
            int start = name.LastIndexOf('/') + 1;
            int end = name.IndexOf('(', start);
            name = name.Substring(start, (end < 0 ? name.Length : end) - start).Trim();
            return name.StartsWith("fx_smokeTrail_", cmp) || name.Equals("fx_smokeTrail", cmp) ||
                name.Equals("smokelaunch", cmp) || name.Equals("SolidSmoke", cmp) ||
                name.Equals("smoke", cmp) || name.EndsWith("-smoke", cmp);
        }

        void Add(ParticleSystem system)
        {
            if (system == null) return;
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && !smoke.Contains(renderer)) smoke.Add(renderer);
        }

        // EffectBehaviour exposes the configured names, but not the emitter
        // instances. Resolve only known layouts during discovery. An absent
        // field leaves the effect alone, including on other plugin versions.
        static object Field(object obj, string name) => obj?.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(obj);

        void AddEmitter(object emitter)
        {
            if (emitter is ParticleSystem ps) Add(ps);
            else if (emitter is KSPParticleEmitter ksp) { if (ksp != null) Add(ksp.ps); }
            else if (emitter?.GetType().Name == "PersistentKSPShurikenEmitter")
                Add(Field(emitter, "pe") as ParticleSystem);
        }

        void Collect(Part part)
        {
            if (part.fxGroups != null)
                foreach (var group in part.fxGroups)
                {
                    if (group?.fxEmittersNewSystem == null) continue;
                    foreach (var ps in group.fxEmittersNewSystem)
                        if (ps != null && SmokeName(ps.name)) Add(ps);
                }

            part.GetComponents(effects);
            foreach (var fx in effects)
            {
                if (fx == null || fx.hostPart != part) continue;
                bool persistent = fx.GetType().FullName == "ModelMultiShurikenPersistFX";
                bool prefab = fx is PrefabParticleFX || fx is PrefabMultiParticleFX;
                if (!persistent && !prefab && !(fx is ModelParticleFX) && !(fx is ModelMultiParticleFX)) continue;
                string model = Field(fx, prefab ? "prefabName" : "modelName") as string;
                if (!SmokeName(model) && !(persistent && SmokeName(fx.instanceName))) continue;
                if (Field(fx, persistent ? "persistentEmitters" : "emitters") is IList list)
                    for (int i = 0; i < list.Count; i++) AddEmitter(list[i]);
                else if (!persistent) AddEmitter(Field(fx, "emitter"));
            }
            effects.Clear();
        }

        internal void Apply(EngineWind engines, ulong ports)
        {
            if (failed || engines == null || ports == 0) return;
            try
            {
                lastFrame = Time.frameCount;
                int count = 0;
                bool refresh = Time.unscaledTime >= nextScan;
                // EngineWind visits all firing ports of a part together. FX
                // are part-scoped, so leave mixed or partially covered parts alone.
                for (int i = 0; i < engines.Count;)
                {
                    Part part = engines.Source(i);
                    bool covered = engines.IsOwnerPort(i);
                    do
                    {
                        covered &= (ports & (1UL << i)) != 0 && engines.Fuels[i] == 1;
                        i++;
                    } while (i < engines.Count && ReferenceEquals(engines.Source(i), part));
                    if (!covered) continue;
                    if (count == parts.Count) { parts.Add(part); refresh = true; }
                    else if (parts[count] != part) { parts[count] = part; refresh = true; }
                    count++;
                }
                if (refresh || parts.Count != count)
                {
                    if (count < parts.Count) parts.RemoveRange(count, parts.Count-count);
                    smoke.Clear();
                    foreach (var part in parts) Collect(part);
                    nextScan = Time.unscaledTime + 1;
                }

                foreach (var renderer in smoke)
                {
                    if (renderer == null || renderer.forceRenderingOff || !renderer.enabled) continue;
                    hidden.Add(renderer);
                    renderer.forceRenderingOff = true;
                }
            }
            catch (Exception ex)
            {
                failed = true;
                Restore(true);
                Log.Warn("Duplicate booster smoke filter unavailable: " + ex.Message);
            }
        }

        internal void Restore(bool release = false)
        {
            foreach (var renderer in hidden)
                if (renderer != null) renderer.forceRenderingOff = false;
            hidden.Clear();
            if (!release && Time.frameCount - lastFrame <= 1) return;
            parts.Clear();
            smoke.Clear();
            effects.Clear();
        }
    }
}
