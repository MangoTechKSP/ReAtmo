using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ReAtmo.Rendering;
using ReAtmo.UI;
using UnityEngine;

namespace ReAtmo.Diagnostics
{
    /// <summary>
    /// Produces a diagnostics bundle under PluginData/diag: a state report, a depth capture per camera and
    /// screenshots (the game without ReAtmo, with ReAtmo, depth overlay plus settings window).
    /// In development builds it runs once per scene type automatically.
    /// </summary>
    public sealed class DiagRunner : MonoBehaviour
    {
        private static readonly HashSet<string> autoDone = new HashSet<string>();

        public static bool Running { get; private set; }
        public static string LastOutput { get; private set; }

        private bool mapHooked;
        private bool mapPending;

        private void Start()
        {
            if (!DevConfig.AutoDiag) return;
            string label = HighLogic.LoadedScene.ToString();
            if (autoDone.Add(label)) StartCoroutine(AutoRun(label, 8f));

            if (HighLogic.LoadedSceneIsFlight)
            {
                GameEvents.OnMapEntered.Add(OnMapEntered);
                mapHooked = true;
            }
        }

        private void OnDestroy()
        {
            if (mapHooked) GameEvents.OnMapEntered.Remove(OnMapEntered);
            Running = false;
        }

        private void OnMapEntered()
        {
            if (mapPending || autoDone.Contains("FLIGHT-map")) return;
            mapPending = true;
            StartCoroutine(AutoRun("FLIGHT-map", 1f));
        }

        private IEnumerator AutoRun(string label, float delay)
        {
            if (HighLogic.LoadedSceneIsFlight)
            {
                // Wait for the vessel to exist and settle before measuring anything.
                float waited = 0f;
                while ((!FlightGlobals.ready || FlightGlobals.ActiveVessel == null) && waited < 60f)
                {
                    waited += Time.unscaledDeltaTime;
                    yield return null;
                }
            }
            yield return new WaitForSecondsRealtime(delay);
            while (Running) yield return null;
            if (label == "FLIGHT-map")
            {
                mapPending = false;
                if (MapView.fetch == null || !MapView.MapIsEnabled) yield break;
                autoDone.Add(label);
            }
            yield return Run(label);
        }

        public void RunManual()
        {
            if (!Running) StartCoroutine(Run(HighLogic.LoadedScene + (MapView.fetch != null && MapView.MapIsEnabled ? "-map" : "") + "-manual"));
        }

        private IEnumerator Run(string label)
        {
            if (Running) yield break;
            Running = true;

            string dir = Path.Combine(Paths.Diag, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + label);
            var log = new List<string>();
            DepthProbeFeature depth = FeatureRegistry.Get<DepthProbeFeature>();
            bool windowWas = SettingsWindow.Visible;

            Guard(log, "create output folder", () => Paths.EnsureDir(dir));
            if (!Directory.Exists(dir))
            {
                Running = false;
                yield break;
            }

            // Hide our own window so the plain screenshots show the game as the player sees it.
            SettingsWindow.Visible = false;

            // 1. Depth: request the depth texture for two frames, then capture on the third.
            if (depth != null && depth.IsRunning)
            {
                depth.Armed = true;
                yield return null;
                yield return null;
                depth.CaptureThisFrame = true;
                yield return new WaitForEndOfFrame();
                depth.CaptureThisFrame = false;
                Guard(log, "depth readback", () => File.WriteAllText(Path.Combine(dir, "depth.txt"), depth.ReadbackAndSave(dir)));
                depth.ReleaseCaptures();
            }
            else log.Add("depth probe feature not running");

            // 2. State report (after depth was requested, so camera depth modes show both before and after).
            Guard(log, "probe", () => File.WriteAllText(Path.Combine(dir, "probe.txt"), Probe.Build(label)));

            // 3. The game as it looks without ReAtmo: everything of ours off, everything stock restored.
            ReAtmoScene.ForceOff = true;
            yield return null;
            yield return null;
            yield return new WaitForEndOfFrame();
            Guard(log, "screenshot stock", () => SaveScreenshot(Path.Combine(dir, "1-stock.jpg")));

            // 4. Same view with ReAtmo drawing. A few frames pass first so the atmosphere tables exist.
            ReAtmoScene.ForceOff = false;
            for (int i = 0; i < 4; i++) yield return null;
            yield return new WaitForEndOfFrame();
            Guard(log, "screenshot reatmo", () => SaveScreenshot(Path.Combine(dir, "2-reatmo.jpg")));
            // 5. Depth overlay and the settings window: proves injection reaches the screen and the UI renders.
            if (depth != null) depth.ForceOverlay = true;
            SettingsWindow.Visible = true;
            yield return null;
            yield return new WaitForEndOfFrame();
            Guard(log, "screenshot overlay", () => SaveScreenshot(Path.Combine(dir, "3-overlay-and-window.jpg")));
            if (depth != null)
            {
                depth.ForceOverlay = false;
                depth.Armed = false;
            }
            SettingsWindow.Visible = windowWas;

            if (log.Count > 0) Guard(log, "notes", () => File.WriteAllLines(Path.Combine(dir, "notes.txt"), log.ToArray()));

            LastOutput = dir;
            Running = false;
            Log.Info("diagnostics written: " + dir);
            // Screen messages do not exist in every scene (main menu), so this is best effort.
            try { ScreenMessages.PostScreenMessage(Loc.T("dbg_done") + " " + label, 6f, ScreenMessageStyle.UPPER_CENTER); }
            catch (Exception) { }
        }

        private static void Guard(List<string> log, string what, Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                log.Add(what + " failed: " + e);
                Log.Exception("diagnostics " + what, e);
            }
        }

        /// <summary>Call at end of frame.</summary>
        private static void SaveScreenshot(string path)
        {
            Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
            try { File.WriteAllBytes(path, tex.EncodeToJPG(88)); }
            finally { Destroy(tex); }
        }
    }
}
