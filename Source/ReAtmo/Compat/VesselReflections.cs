using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Compat
{
    /// <summary>Lets eligible stock surfaces use KSP's flight reflection probe.</summary>
    internal sealed class VesselReflections : RenderFeature
    {
        private sealed class Surface
        {
            public Material[] Applied;
            public ReflectionProbeUsage OriginalProbeUsage;
            public bool ChangedProbeUsage;
        }

        private readonly Dictionary<Renderer, Surface> surfaces = new Dictionary<Renderer, Surface>();
        private readonly Dictionary<(Material, bool), Material> variants = new Dictionary<(Material, bool), Material>();
        private readonly Dictionary<Material, Material> originals = new Dictionary<Material, Material>();
        private readonly HashSet<Renderer> visited = new HashSet<Renderer>();
        private readonly List<Renderer> gone = new List<Renderer>();
        private readonly List<Material> current = new List<Material>();
        private Vessel owner;
        private Shader shader;
        private bool external;
        private float nextScan;

        public override string Id => "reflections";
        public override void Render(RenderContext rc) { }

        public override void Create()
        {
            string gameData = Path.Combine(KSPUtil.ApplicationRootPath, "GameData");
            external = ConflictDetector.Has("ShineFix") ||
                Directory.Exists(Path.Combine(gameData, "000_ShineFix")) ||
                Directory.Exists(Path.Combine(gameData, "000_ShineFixDynamic"));
            shader = Shader.Find("Standard (Specular setup)");
        }

        public void Sync(bool active)
        {
            Vessel vessel = active && IsRunning && !external && shader != null && shader.isSupported &&
                HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if (owner != vessel || vessel == null || vessel.packed || !vessel.loaded) Destroy();
            if (vessel == null || vessel.packed || !vessel.loaded || Time.unscaledTime < nextScan) return;

            owner = vessel;
            nextScan = Time.unscaledTime + 2f;
            visited.Clear();
            foreach (Part part in vessel.parts)
            {
                if (part == null) continue;
                foreach (Renderer renderer in part.FindModelComponents<Renderer>())
                {
                    if (renderer == null || !visited.Add(renderer)) continue;
                    renderer.GetSharedMaterials(current);
                    if (surfaces.TryGetValue(renderer, out var previous))
                    {
                        if (SameSlots(current, previous.Applied)) continue;
                        Restore(renderer, previous, current);
                        surfaces.Remove(renderer);
                    }

                    Material[] modified = null;
                    for (int i = 0; i < current.Count; i++)
                    {
                        Material material = current[i];
                        bool glass = material != null && (IsGlass(material.name) || IsGlass(renderer.name));
                        if (!Eligible(material, glass)) continue;
                        if (modified == null) modified = current.ToArray();
                        var key = (material, glass);
                        if (!variants.TryGetValue(key, out var replacement))
                        {
                            replacement = new Material(shader) { name = material.name + " (ReAtmo reflections)",
                                hideFlags = HideFlags.HideAndDontSave };
                            replacement.SetTexture("_MainTex", material.GetTexture("_MainTex"));
                            replacement.SetTextureScale("_MainTex", material.GetTextureScale("_MainTex"));
                            replacement.SetTextureOffset("_MainTex", material.GetTextureOffset("_MainTex"));
                            if (material.HasProperty("_Color")) replacement.SetColor("_Color", material.GetColor("_Color"));
                            if (material.HasProperty("_BumpMap") && material.GetTexture("_BumpMap") != null)
                            {
                                replacement.SetTexture("_BumpMap", material.GetTexture("_BumpMap"));
                                replacement.EnableKeyword("_NORMALMAP");
                            }
                            if (material.renderQueue >= (int)RenderQueue.Transparent)
                            {
                                replacement.SetOverrideTag("RenderType", "Transparent");
                                replacement.SetFloat("_Mode", 3f);
                                replacement.SetInt("_SrcBlend", (int)BlendMode.One);
                                replacement.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                                replacement.SetInt("_ZWrite", 0);
                                replacement.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                                replacement.renderQueue = material.renderQueue;
                            }
                            replacement.SetColor("_SpecColor", glass ? new Color(.12f, .12f, .12f) : new Color(.17f, .17f, .17f));
                            replacement.SetFloat("_Glossiness", glass ? 0.91f : 0.76f);
                            variants.Add(key, replacement);
                            originals.Add(replacement, material);
                        }
                        modified[i] = replacement;
                    }
                    if (modified == null) continue;
                    var usage = renderer.reflectionProbeUsage;
                    surfaces[renderer] = new Surface { Applied = modified, OriginalProbeUsage = usage,
                        ChangedProbeUsage = usage == ReflectionProbeUsage.Off };
                    renderer.sharedMaterials = modified;
                    if (usage == ReflectionProbeUsage.Off) renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                }
            }
            gone.Clear();
            foreach (var item in surfaces)
            {
                if (item.Key != null && visited.Contains(item.Key)) continue;
                Restore(item.Key, item.Value);
                gone.Add(item.Key);
            }
            foreach (var renderer in gone) surfaces.Remove(renderer);
            current.Clear();
        }

        private static bool Eligible(Material material, bool glass)
        {
            if (material == null || material.shader == null ||
                !material.HasProperty("_MainTex") || material.GetTexture("_MainTex") == null) return false;
            string shaderName = material.shader.name;
            if (material.renderQueue > (int)RenderQueue.GeometryLast)
                return glass && material.renderQueue >= (int)RenderQueue.Transparent &&
                    (shaderName == "KSP/Specular (Transparent)" || shaderName == "KSP/Alpha/Translucent");
            switch (shaderName)
            {
                case "KSP/Diffuse":
                case "KSP/Bumped":
                case "KSP/Specular":
                case "KSP/Bumped Specular":
                    string texture = material.GetTexture("_MainTex").name;
                    return glass || HasLabel(material.name, "solar") || HasLabel(texture, "solar") ||
                        HasLabel(material.name, "photovoltaic");
                default:
                    return false;
            }
        }

        private static bool IsGlass(string name) => HasLabel(name, "window") || HasLabel(name, "canopy") ||
            HasLabel(name, "visor") || HasLabel(name, "glass");
        private static bool HasLabel(string name, string label) => name.IndexOf(label, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool SameSlots(List<Material> a, Material[] b)
        {
            if (a.Count != b.Length) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private void Restore(Renderer renderer, Surface surface)
        {
            if (renderer == null) return;
            renderer.GetSharedMaterials(current);
            Restore(renderer, surface, current);
        }

        private void Restore(Renderer renderer, Surface surface, List<Material> current)
        {
            bool changed = false;
            // Part variants may reorder, duplicate or insert slots. Follow
            // our material instances and leave all third-party replacements alone.
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i] == null || !originals.TryGetValue(current[i], out var original)) continue;
                current[i] = original;
                changed = true;
            }
            if (changed) renderer.sharedMaterials = current.ToArray();
            if (surface.ChangedProbeUsage && renderer.reflectionProbeUsage == ReflectionProbeUsage.BlendProbes)
                renderer.reflectionProbeUsage = surface.OriginalProbeUsage;
        }

        public override void Destroy()
        {
            foreach (var item in surfaces) Restore(item.Key, item.Value);
            surfaces.Clear();
            foreach (var material in variants.Values)
                if (material != null) UnityEngine.Object.Destroy(material);
            variants.Clear();
            originals.Clear();
            visited.Clear();
            gone.Clear();
            current.Clear();
            owner = null;
            nextScan = 0;
        }
    }
}
