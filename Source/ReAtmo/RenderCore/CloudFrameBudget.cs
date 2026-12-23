using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Whole-frame feedback. Ignore isolated loading stalls and respond to sustained pressure.
    // Never rebuild the weather map on a budget change.
    public sealed class CloudFrameBudget
    {
        public int Level { get; private set; }
        public float MeanMs { get; private set; }
        internal int ObservedFps => target;
        float pressure, recovery, cooldown;
        int target, slowFrames;

        public void Reset()
        {
            Level = target = slowFrames = 0;
            MeanMs = pressure = recovery = cooldown = 0;
        }

        public void Observe(float seconds, int fps)
        {
            if (target != fps) { Reset(); target = fps; }
            if (fps <= 0 || !(seconds > 0) || float.IsInfinity(seconds)) return;
            if (seconds > 0.25f)
            {
                // Two consecutive stalls may be a scene transition. A third indicates
                // sustained overload, so admit a capped sample into the usual feedback.
                if (slowFrames < 2)
                {
                    slowFrames++;
                    return;
                }
                seconds = 0.25f;
            }
            else slowFrames = 0;
            float ms = seconds * 1000;
            MeanMs = MeanMs == 0 ? ms : Mathf.Lerp(MeanMs, ms, 1 - Mathf.Exp(-seconds * 4));
            float load = MeanMs * fps / 1000;
            cooldown -= seconds;
            pressure = load > 1.09f ? pressure + seconds : 0;
            recovery = load < 1.015f ? recovery + seconds : 0;
            if (cooldown > 0) return;
            if (pressure >= 0.55f && Level < 3)
            {
                Level++;
                cooldown = 0.8f;
                pressure = recovery = 0;
            }
            else if (Level > 0 && recovery >= (load < 0.88f ? 3 : 12))
            {
                // A vsync-limited frame cannot show spare headroom. Probe
                // infrequently in that case, then measure again.
                Level--;
                cooldown = 0.7f;
                pressure = recovery = 0;
            }
        }

        public void Apply(ref VolumeSettings s)
        {
            Apply(ref s, false);
        }

        /// <summary>
        /// Lowers the march when frames are late. Graduated mode keeps more of a
        /// dense automatic march, and only falls to the economy floor under heavy load.
        /// </summary>
        public void Apply(ref VolumeSettings s, bool graduated)
        {
            if (Level == 0) return;
            if (graduated)
            {
                int cap = Level == 1 ? Mathf.Max(96, s.Steps * 2 / 3)
                    : Level == 2 ? Mathf.Max(88, s.Steps / 2)
                    : 80;
                s.Steps = Mathf.Min(s.Steps, cap);
            }
            else s.Steps = Mathf.Min(s.Steps, Level == 1 ? 96 : Level == 2 ? 72 : 56);
            s.LightSteps = Mathf.Min(s.LightSteps, Level == 1 ? 4 : Level == 2 ? 3 : 2);
        }
    }
}
