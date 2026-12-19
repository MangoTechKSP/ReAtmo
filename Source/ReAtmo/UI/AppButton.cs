using KSP.UI.Screens;
using UnityEngine;

namespace ReAtmo.UI
{
    /// <summary>
    /// The ReAtmo button on the stock application bar; opens and closes the settings window.
    /// The main menu has no application bar, so a small button is drawn in the corner there instead.
    /// </summary>
    public sealed class AppButton : MonoBehaviour
    {
        private static AppButton instance;

        private ApplicationLauncherButton button;
        private Texture2D icon;
        private GUIStyle menuStyle;

        public static void Init(GameObject host)
        {
            if (instance == null) instance = host.AddComponent<AppButton>();
        }

        // The game's event system records the object a handler belongs to, so handlers must be instance
        // methods; a static method makes the registration itself throw.
        private void Awake()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnLauncherDestroyed);
            if (ApplicationLauncher.Ready) AddButton();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnLauncherDestroyed);
            RemoveButton();
            if (instance == this) instance = null;
        }

        private void AddButton()
        {
            if (button != null || ApplicationLauncher.Instance == null) return;
            if (icon == null) icon = BuildIcon();
            button = ApplicationLauncher.Instance.AddModApplication(
                OnOpen, OnClose, null, null, null, null,
                ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT
                    | ApplicationLauncher.AppScenes.MAPVIEW | ApplicationLauncher.AppScenes.TRACKSTATION
                    | ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                icon);
            if (button != null && SettingsWindow.Visible) button.SetTrue(false);
            Log.Info("application bar button " + (button != null ? "added" : "could not be added"));
        }

        private void RemoveButton()
        {
            if (button != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
        }

        private void OnOpen() { SettingsWindow.Visible = true; }
        private void OnClose() { SettingsWindow.Visible = false; }
        private void OnLauncherDestroyed() { button = null; }

        /// <summary>Keeps the button's pressed state in step when the window is opened or closed some other way.</summary>
        public static void SyncState(bool windowVisible)
        {
            if (instance == null || instance.button == null) return;
            if (windowVisible) instance.button.SetTrue(false);
            else instance.button.SetFalse(false);
        }

        private void OnGUI()
        {
            if (HighLogic.LoadedScene != GameScenes.MAINMENU || !ReAtmoLoader.Ready) return;
            if (menuStyle == null) menuStyle = new GUIStyle(HighLogic.Skin.button) { fontSize = 13 };
            var r = new Rect(Screen.width - 104f, 10f, 94f, 28f);
            if (GUI.Button(r, "ReAtmo", menuStyle)) SettingsWindow.Visible = !SettingsWindow.Visible;
        }

        /// <summary>A planet limb with a glowing atmosphere, drawn in code so the mod ships no icon file.</summary>
        private static Texture2D BuildIcon()
        {
            const int size = 38;
            var tex = new Texture2D(size, size, TextureFormat.ARGB32, false) { wrapMode = TextureWrapMode.Clamp };
            var px = new Color[size * size];
            var centre = new Vector2(size * 0.5f, -size * 0.55f);
            float planet = size * 1.05f, atmo = size * 1.42f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), centre);
                    Color c;
                    if (d < planet) c = Color.Lerp(new Color(0.10f, 0.22f, 0.36f, 1f), new Color(0.22f, 0.45f, 0.60f, 1f), Mathf.InverseLerp(planet * 0.7f, planet, d));
                    else if (d < atmo)
                    {
                        float t = Mathf.InverseLerp(planet, atmo, d);
                        c = new Color(0.45f, 0.72f, 1f, Mathf.Pow(1f - t, 1.6f));
                    }
                    else c = new Color(0f, 0f, 0f, 0f);
                    // A cloud band hugging the limb.
                    if (d > planet * 1.04f && d < planet * 1.11f && Mathf.Sin(x * 0.9f) > -0.3f) c = Color.Lerp(c, Color.white, 0.75f);
                    px[y * size + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            return tex;
        }
    }
}
