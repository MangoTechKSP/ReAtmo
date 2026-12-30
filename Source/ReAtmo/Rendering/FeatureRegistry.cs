using System;
using System.Collections.Generic;
using ReAtmo.Settings;

namespace ReAtmo.Rendering
{
    /// <summary>Owns all render features. Features are singletons; their resources live per scene.</summary>
    public static class FeatureRegistry
    {
        private static readonly List<RenderFeature> features = new List<RenderFeature>();
        private static bool created;

        public static IList<RenderFeature> All { get { return features; } }

        /// <summary>Adds a feature. Also the extension point for other mods (see ReAtmoAPI).</summary>
        public static void Register(RenderFeature feature)
        {
            foreach (RenderFeature f in features)
            {
                if (f.Id == feature.Id)
                {
                    Log.Warn("feature id already registered, ignoring: " + feature.Id);
                    return;
                }
            }

            SettingsBuilder builder = SettingsRegistry.CreateGroup(feature.Id);
            feature.Enabled = builder.Bool("enabled", feature.EnabledByDefault);
            feature.Enabled.TitleKey = "feat_enabled";
            try { feature.DeclareSettings(builder); }
            catch (Exception e) { Log.Exception("DeclareSettings " + feature.Id, e); }

            features.Add(feature);
            features.Sort((a, b) => a.Order.CompareTo(b.Order));

            if (created) SafeCall(feature, "Create", feature.Create);
        }

        public static T Get<T>() where T : RenderFeature
        {
            foreach (RenderFeature f in features)
            {
                var t = f as T;
                if (t != null) return t;
            }
            return null;
        }

        public static void CreateAll()
        {
            if (created) return;
            created = true;
            foreach (RenderFeature f in features)
            {
                f.Faulted = false;
                SafeCall(f, "Create", f.Create);
            }
        }

        public static void DestroyAll()
        {
            if (!created) return;
            created = false;
            foreach (RenderFeature f in features) SafeCall(f, "Destroy", f.Destroy);
        }

        public static void ShadersReloaded()
        {
            if (!created) return;
            foreach (RenderFeature f in features) SafeCall(f, "OnShadersReloaded", f.OnShadersReloaded);
        }

        public static void FrameUpdate()
        {
            if (!created) return;
            for (int i = 0; i < features.Count; i++)
            {
                RenderFeature f = features[i];
                if (!f.IsRunning) continue;
                try { f.FrameUpdate(); }
                catch (Exception e) { Disable(f, "FrameUpdate", e); }
            }
        }

        public static void Render(RenderContext rc)
        {
            if (!created) return;
            for (int i = 0; i < features.Count; i++)
            {
                RenderFeature f = features[i];
                if (!f.IsRunning || !f.AcceptsCamera(rc.Kind)) continue;
                try { f.Render(rc); }
                catch (Exception e)
                {
                    // A partial command stream may still have a temporary
                    // colour/depth target or scissor bound. Drop this camera's
                    // frame and resume with the failed feature disabled.
                    rc.Hook.AbortFrame();
                    Disable(f, "Render", e);
                    return;
                }
            }
        }

        // A feature that throws every frame would flood the log and tank the frame rate, so it is switched off
        // for the rest of the scene. The player's saved setting is left alone.
        private static void Disable(RenderFeature f, string where, Exception e)
        {
            Log.Exception("feature '" + f.Id + "' failed in " + where + " and is off until the next scene", e);
            f.Faulted = true;
        }

        private static void SafeCall(RenderFeature f, string what, Action action)
        {
            try { action(); }
            catch (Exception e) { Log.Exception(what + " " + f.Id, e); }
        }
    }
}
