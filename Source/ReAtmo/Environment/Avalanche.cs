using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // One trial per approach, with spatial hysteresis even when a trial fails.
    internal sealed class Avalanche : AlpineSlide.ITerrain
    {
        CelestialBody body;
        AlpineSlide slide;
        System.Random random;
        double last = double.NegativeInfinity, nextCheck, retry;
        Vector3d anchor, attempted, probed;
        Vector3 east, north, up;
        QuaternionD rotation;
        bool latched;

        internal void Clear()
        {
            body = null;
            slide = null;
            latched = false;
            last = double.NegativeInfinity;
            nextCheck = retry = 0;
        }

        public float Height(float x, float z)
        {
            Vector3d at = body.position + rotation * (anchor + (Vector3d)(east*x + north*z));
            return (float)body.TerrainAltitude(body.GetLatitude(at), body.GetLongitude(at), true);
        }

        internal void Populate(PlanetView view, CelestialBody planet, Vector3 camera, Vessel craft)
        {
            double now = view.Time;
            if (body != planet)
            {
                Clear();
                body = planet;
            }
            else if (now < last)
            {
                // Drop future geometry but do not reroll an occupied slope.
                slide = null;
                nextCheck = retry = now;
            }
            if (now != last)
            {
                last = now;
                if (slide != null && slide.Active)
                {
                    rotation = Rotation(body);
                    slide.Advance(this, now);
                }
                else if (now >= nextCheck)
                {
                    nextCheck = now + 0.35;
                    CheckApproach(view, craft);
                }
            }
            if (slide == null || !slide.Active) return;
            var q = Rotation(body);
            Vector3 origin = (Vector3)(body.position + q * anchor - (Vector3d)camera);
            if (origin.sqrMagnitude > 2200*2200) return;
            slide.Fill(view, origin, (Vector3)(q*(Vector3d)east), (Vector3)(q*(Vector3d)up), (Vector3)(q*(Vector3d)north));
        }

        static QuaternionD Rotation(CelestialBody b) =>
            b.scaledBody != null ? b.scaledBody.transform.rotation : b.transform.rotation;

        void CheckApproach(PlanetView view, Vessel craft)
        {
            if (craft == null || craft.mainBody != body || craft.packed || !craft.loaded ||
                craft.isEVA || craft.Landed || craft.Splashed || body.pqsController == null) return;
            if (craft.radarAltitude > 630) { latched = false; retry = 0; }
            if (!(craft.radarAltitude > 2 && craft.radarAltitude < 420) ||
                (body.ocean && craft.terrainAltitude <= 0) || craft.srf_velocity.sqrMagnitude < 36) return;
            rotation = Rotation(body);
            QuaternionD inverse = QuaternionD.Inverse(rotation);
            Vector3d position = craft.GetWorldPos3D() - body.position;
            Vector3d local = inverse * position;
            if (latched)
            {
                if ((local - attempted).sqrMagnitude < 760*760) return;
                latched = false;
            }
            // Only inspect fresh, snow-covered patches in front of the craft.
            // No new GPU readback and no PQS work over dry or warm lowlands.
            Vector3d target = local + (inverse * craft.srf_velocity).normalized * 125;
            Vector3 point = (Vector3)(target*0.001);
            if (view.Storm == null || !view.Storm.Recent(view.StormLayer, view.Time, Time.realtimeSinceStartup, point)) return;
            float snow = view.Storm.Sample(point).z;
            if (!(snow >= 0.42f)) return;
            Vector3d ground = target.normalized * body.Radius;
            if (view.Time < retry && (ground - probed).sqrMagnitude < 15*15) return;
            probed = ground;
            retry = view.Time + 2;
            up = (Vector3)target.normalized;
            east = Vector3.Cross(Mathf.Abs(up.y)<0.97f ? Vector3.up : Vector3.right,up).normalized;
            north = Vector3.Cross(up,east);
            anchor = ground;
            float height = Height(0,0);
            if (!(height > 3)) return;
            anchor = target.normalized * (body.Radius+height);
            Vector3d approach = anchor-local;
            if (approach.sqrMagnitude > 480*480 ||
                Vector3d.Dot(approach.normalized,inverse*craft.srf_velocity) < 3) return;
            float kelvin = (float)BodyRegistry.Temperature(body, body.position+rotation*anchor);
            if (!(kelvin > 0 && kelvin < 274)) return;
            float x = Height(9,0) - height, z = Height(0,9) - height;
            float grade = Mathf.Sqrt(x*x+z*z)/9;
            if (!AlpineSlide.Eligible(grade,snow,kelvin,height)) return;
            attempted = local;
            latched = true;
            if (random == null) random = new System.Random();
            if (random.NextDouble() >= AlpineSlide.Chance(grade,snow)) return;
            if (slide == null) slide = new AlpineSlide();
            float gravity = (float)(body.gravParameter/anchor.sqrMagnitude);
            slide.Begin(this,new Vector3(0,height,0),gravity,snow,view.Time);
        }
    }
}
