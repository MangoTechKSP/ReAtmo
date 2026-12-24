using System.Collections.Generic;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Atmosphere
{
    internal sealed class AuroraDischarge
    {
        readonly System.Random random = new System.Random();
        readonly List<Collider> candidates = new List<Collider>(16);
        AuroraCrossing crossing;
        AuroraArc arc;
        Vessel vessel;
        CelestialBody body;
        Part anchor;
        int frame = -1;
        double sampledAt = double.NegativeInfinity, started;

        internal void Clear()
        {
            vessel = null;
            body = null;
            anchor = null;
            arc?.Clear();
            crossing = default(AuroraCrossing);
            sampledAt = double.NegativeInfinity;
            frame = -1;
        }

        bool Attach(Vector3 camera)
        {
            int count = vessel.parts.Count;
            if (count==0) return false;
            int first = random.Next(count);
            if (arc==null) arc = new AuroraArc();
            for (int i=0; i<Mathf.Min(8,count); i++)
            {
                Part part = vessel.parts[(first+i)%count];
                if (part==null || part.vessel!=vessel) continue;
                part.GetComponentsInChildren(false,candidates);
                for (int j=0; j<candidates.Count; j++)
                {
                    Collider c = candidates[j];
                    if (c==null || c.GetComponentInParent<Part>()!=part || !arc.Fit(c,camera,random)) continue;
                    candidates.Clear();
                    anchor = part;
                    return true;
                }
                candidates.Clear();
            }
            return false;
        }

        internal void Render(RenderContext rc, CommandBuffer cb, Material material, PlanetView view, float gain)
        {
            Vessel craft = HighLogic.LoadedSceneIsFlight && FlightGlobals.ready ? FlightGlobals.ActiveVessel : null;
            if (craft==null || !craft.loaded || craft.packed || craft.isEVA || craft.mainBody==null ||
                craft.mainBody!=rc.Frame.MainBody || !rc.Frame.HasSun || !view.UseDepth || view.BelowWater ||
                view.Aurora.Top<=0 || gain<=0 || material==null || rc.Camera.orthographic)
            {
                Clear();
                return;
            }
            double now = view.Time;
            if (craft!=vessel || craft.mainBody!=body || now<sampledAt)
            {
                Clear();
                vessel = craft;
                body = craft.mainBody;
            }
            if (Time.timeScale<=0) return;
            // Near/far cameras submit the same geometry but never roll twice.
            if (frame!=rc.Frame.FrameIndex && now-sampledAt>=0.08)
            {
                frame = rc.Frame.FrameIndex;
                sampledAt = now;
                Vector3d rel = craft.GetWorldPos3D()-body.position;
                float flux = view.Aurora.EmissionAt(view,(Vector3)(rel*0.001));
                if (crossing.Enter(now,flux,random) && Attach(rc.Frame.WorldPosition)) started = now;
            }
            float age = (float)(now-started);
            if (anchor==null || anchor.vessel!=craft || age<0 || age>=0.16f)
            {
                anchor = null;
                arc?.Clear();
                return;
            }
            float flash = Mathf.Exp(-age*26f)+0.7f*Mathf.Exp(-Mathf.Pow((age-0.073f)*42f,2));
            arc.Draw(cb,material,rc.Camera,view,flash*Mathf.Min(gain,1.4f));
        }
    }
}
