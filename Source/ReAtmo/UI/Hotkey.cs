using System;
using UnityEngine;

namespace ReAtmo.UI
{
    /// <summary>A key with exact modifiers, written like "Ctrl+F8" or "Alt+Shift+K".</summary>
    public struct Hotkey
    {
        public KeyCode Key;
        public bool Ctrl, Alt, Shift;

        public bool IsSet { get { return Key != KeyCode.None; } }

        /// <summary>True on the frame the key goes down with exactly these modifiers held.</summary>
        public bool Pressed()
        {
            if (Key == KeyCode.None || !Input.GetKeyDown(Key)) return false;
            return CtrlHeld == Ctrl && AltHeld == Alt && ShiftHeld == Shift;
        }

        public static bool CtrlHeld { get { return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl); } }
        public static bool AltHeld { get { return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt); } }
        public static bool ShiftHeld { get { return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift); } }

        public static bool IsModifier(KeyCode k)
        {
            return k == KeyCode.LeftControl || k == KeyCode.RightControl || k == KeyCode.LeftAlt || k == KeyCode.RightAlt
                || k == KeyCode.LeftShift || k == KeyCode.RightShift || k == KeyCode.AltGr
                || k == KeyCode.LeftCommand || k == KeyCode.RightCommand || k == KeyCode.LeftWindows || k == KeyCode.RightWindows;
        }

        public static Hotkey Parse(string text, Hotkey fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            var result = new Hotkey();
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) result.Ctrl = true;
                else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) result.Alt = true;
                else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) result.Shift = true;
                else
                {
                    try { result.Key = (KeyCode)Enum.Parse(typeof(KeyCode), part, true); }
                    catch (ArgumentException) { return fallback; }
                }
            }
            return result.Key != KeyCode.None ? result : fallback;
        }

        public override string ToString()
        {
            if (Key == KeyCode.None) return "-";
            return (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + Key;
        }
    }
}
