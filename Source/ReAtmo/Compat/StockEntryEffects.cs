using System.Collections.Generic;
using UnityEngine;

namespace ReAtmo.Compat
{
    /// <summary>Temporarily quiets stock heating light and airframe shake during ReAtmo plasma.</summary>
    internal sealed class StockEntryEffects
    {
        private readonly Dictionary<MinMaxFloat, Vector2> saved = new Dictionary<MinMaxFloat, Vector2>();
        private AerodynamicsFX effect;
        private float nextScan;

        public void Suppress()
        {
            if (effect == null && Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1f;
                effect = Object.FindObjectOfType<AerodynamicsFX>();
            }
            if (effect == null || effect.ReentryHeat == null) return;
            SetZero(effect.ReentryHeat.intensity);
            SetZero(effect.ReentryHeat.lightPower);
            SetZero(effect.cameraFXreentry?.amplitude);
            SetZero(effect.cameraFXmach?.amplitude);
        }

        private void SetZero(MinMaxFloat range)
        {
            if (range == null || range.min == 0 && range.max == 0) return;
            saved[range] = new Vector2(range.min, range.max);
            range.min = range.max = 0;
        }

        public void Restore()
        {
            foreach (var item in saved)
            {
                if (item.Key.min != 0 || item.Key.max != 0) continue;
                item.Key.min = item.Value.x;
                item.Key.max = item.Value.y;
            }
            saved.Clear();
        }
    }
}
