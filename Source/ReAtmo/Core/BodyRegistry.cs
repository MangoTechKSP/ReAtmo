using System.Collections.Generic;
using ReAtmo.Config;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>
    /// Runtime view of one celestial body. Radius and atmosphere depth always come from the game, never from
    /// config, so the same config works at any planet-pack scale.
    /// </summary>
    public sealed class BodyBinding
    {
        public CelestialBody Body;
        public string Name;
        public double Radius;
        internal Vector3 ReflectorTint;
        public double AtmosphereHeight;
        public bool HasStockAtmosphere;
        public Transform ScaledTransform;
        public Renderer ScaledRenderer;
        public AtmosphereFromGround Afg;
        public BodyConfig Config;
        internal Rendering.PlanetAssets AuroraOnly;

        public double ToMeters(Length length) { return length.ToMeters(Radius, AtmosphereHeight); }
    }

    public static class BodyRegistry
    {
        private static readonly List<BodyBinding> all = new List<BodyBinding>();
        private static readonly Dictionary<CelestialBody, BodyBinding> byBody = new Dictionary<CelestialBody, BodyBinding>();
        private static readonly Dictionary<string, BodyBinding> byName = new Dictionary<string, BodyBinding>();

        public static IList<BodyBinding> All { get { return all; } }

        public static BodyBinding Get(CelestialBody body)
        {
            BodyBinding b;
            return body != null && byBody.TryGetValue(body, out b) ? b : null;
        }

        public static BodyBinding Get(string name)
        {
            return name != null && byName.TryGetValue(name, out var body) ? body : null;
        }

        /// <summary>
        /// Air temperature in kelvin. KSP's own GetFullTemperature(Vector3d) returns only the sun offset, computed
        /// from an unnormalized sun vector: ten million kelvin at the KSC.
        /// </summary>
        internal static double Temperature(CelestialBody body, Vector3d position)
        {
            Vector3d up = FlightGlobals.getUpAxis(body, position);
            CelestialBody star = Planetarium.fetch.Sun;
            Vector3d sun = ((Vector3d)star.scaledBody.transform.position - ScaledSpace.LocalToScaledSpace(position)).normalized;
            double altitude = FlightGlobals.getAltitudeAtPos(position, body);
            body.GetAtmoThermalStats(false, star, sun, Vector3d.Dot(sun, up), up, altitude, out double offset, out _, out _);
            return body.GetFullTemperature(altitude, offset);
        }

        /// <summary>Rebuilds all bindings. Called on scene start and whenever configs or profile selection change.</summary>
        public static void Rebind()
        {
            all.Clear();
            byBody.Clear();
            byName.Clear();

            List<CelestialBody> bodies = FlightGlobals.fetch != null ? FlightGlobals.Bodies : null;
            if (bodies == null) return;

            var known = new HashSet<string>();
            int configured = 0;
            foreach (CelestialBody body in bodies)
            {
                if (body == null) continue;
                known.Add(body.bodyName);
                var b = new BodyBinding
                {
                    Body = body,
                    Name = body.bodyName,
                    Radius = body.Radius,
                    ReflectorTint = ConfigDatabase.ReflectorTint(body.bodyName),
                    HasStockAtmosphere = body.atmosphere,
                    AtmosphereHeight = body.atmosphere ? body.atmosphereDepth : 0.0,
                    ScaledTransform = body.scaledBody != null ? body.scaledBody.transform : null,
                    Afg = body.afg,
                    Config = ConfigDatabase.ResolveForBody(body)
                };
                if (b.Config != null) configured++;
                else if (b.HasStockAtmosphere && RenderCore.Aurora.For(b.Name).Top>0)
                    b.AuroraOnly = new Rendering.PlanetAssets { Body=b.Name, RadiusM=b.Radius, AtmosphereHeightM=b.AtmosphereHeight };
                if (b.ScaledTransform != null && (b.Config != null || b.AuroraOnly != null))
                    b.ScaledRenderer = b.ScaledTransform.GetComponent<Renderer>();
                all.Add(b);
                byBody[body] = b;
                byName[b.Name] = b;
            }

            var orphans = new List<string>();
            foreach (string name in ConfigDatabase.BodyNames)
                if (!known.Contains(name)) orphans.Add(name);

            Log.Info("bodies bound: " + all.Count + " total, " + configured + " with an active config"
                + (orphans.Count > 0 ? "; configs for bodies not in this system: " + string.Join(", ", orphans.ToArray()) : ""));
        }
    }
}
