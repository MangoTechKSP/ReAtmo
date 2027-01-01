using System;
using ReAtmo;
using ReAtmo.Clouds;
using ReAtmo.Config;
using ReAtmo.RenderCore;

// Offline test using the real layer builders and the game's ConfigNode parser.
internal static class CloudAltitudeTest
{
    private delegate bool SubmitLight(UnityEngine.Transform anchor, int slot, UnityEngine.Vector3 position,
        UnityEngine.Vector3 direction, UnityEngine.Color colour, float intensity, float range, float cone);

    private static void CheckCloudLightBinding()
    {
        // Use the same optional public binding as a producer, without invoking Unity.
        var api = typeof(CloudLightApi).Assembly.GetType("ReAtmo.CloudLightApi", true);
        var submit = api.GetMethod("SubmitV1", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        if (!api.IsPublic || submit == null || Delegate.CreateDelegate(typeof(SubmitLight), submit, false) == null)
            throw new InvalidOperationException("The aircraft cloud light contract has changed.");
        Console.WriteLine("PASS public aircraft cloud light delegate binding");
    }

    static int failures;

    static void CloudFamilies()
    {
        string[] names = { "Cirrus", "Cirrostratus", "Cirrocumulus", "Altocumulus", "Altostratus",
            "Stratocumulus", "Stratus", "Nimbostratus", "Cumulus", "Cumulonimbus" };
        for (int i = 0; i < names.Length; ++i)
        {
            var node = new ConfigNode("CLOUD_LAYER");
            node.AddNode("PROCEDURAL");
            node.AddValue("form", names[i]);
            var cfg = new CloudLayerConfig { Name = names[i], Node = node, Volumetric = true };
            var v = VolumeLayerBuilder.Build(cfg, "Earth@Test", 6371000, 140000);
            if (v == null || !v.Flat.WeatherTypes || v.Flat.Cirrus != (i < 3) || v.Regime.w != 1 ||
                !v.Regime.Equals(CloudForms.Regime(names[i].ToLowerInvariant())))
                throw new Exception("Incorrect cloud form " + names[i]);
        }
        if (CloudForms.Regime("auto").w != 0 || CloudForms.Regime("unknown").w != 0)
            throw new Exception("Automatic cloud forms changed");
        Console.WriteLine("PASS ten tropospheric genera and automatic fallback");

        var north = CloudForms.PolarLayers("Earth", 6371, 140, 172.0 / 365.2422);
        var south = CloudForms.PolarLayers("Earth", 6371, 140, 172.0 / 365.2422 + 0.5);
        var kerbin = CloudForms.PolarLayers("Kerbin", 600, 70, 0);
        var laythe = CloudForms.PolarLayers("Laythe", 500, 50, 0);
        if (north.x != 6394 || north.y != 6454 || north.z < 0.999 || south.z > -0.999 ||
            !(kerbin.x > 620 && kerbin.y > 660 && kerbin.y < 670) ||
            !(laythe.x > 510 && laythe.x < laythe.y && laythe.y < 550) ||
            !CloudForms.PolarLayers("Earth", 6371, 140, -0.25).Equals(CloudForms.PolarLayers("Earth", 6371, 140, 0.75)))
            throw new Exception("Polar cloud season or shell height");
        foreach (string body in new[] { "Duna", "Eve", "Mars", "Venus", "Jupiter", "Titan", "Jool", "Neptune" })
            if (CloudForms.PolarLayers(body, 5000, 90, 0).x != 0)
                throw new Exception("Unexpected terrestrial ice on " + body);
        Console.WriteLine("PASS nacreous and noctilucent shells, seasons, year wrap and body isolation");
    }

    static void CycloneCalendar()
    {
        int peaks = 0, north = 0, south = 0;
        float smallest = 100, largest = 0, minSize = 1, maxSize = 0;
        for (int day = 0; day < 366; ++day)
        {
            double time = day * 86400.0;
            int count = EarthWeather.CycloneCount(time);
            for (int i = 0; i < count; ++i)
            {
                var c = EarthWeather.Cyclone(time, i, out var data);
                if (Math.Abs(data.y - .5f) > 1e-5f) continue;
                ++peaks;
                if (c.y > 0) ++north;
                else ++south;
                float km = 6371 * data.x;
                smallest = Math.Min(smallest, km);
                largest = Math.Max(largest, km);
                minSize = Math.Min(minSize, data.z);
                maxSize = Math.Max(maxSize, data.z);
                if (data.w != Math.Sign(c.y) || Math.Abs(c.y) < .087 || km < 22 || km > 78)
                    throw new Exception("Invalid cyclone latitude, spin or radius");
                var repeat = EarthWeather.Cyclone(time - EarthWeather.Year, i, out var previous);
                if ((repeat - c).sqrMagnitude > 1e-6f || (previous - data).sqrMagnitude > 1e-8f)
                    throw new Exception("Storm changed after time reversal");

                // Sample actual near-surface winds around the eyewall. Average
                // opposing sides to cancel the steering flow and trade winds.
                UnityEngine.Vector3 axis = c;
                var east = new UnityEngine.Vector3(-c.z, 0, c.x).normalized;
                var pole = UnityEngine.Vector3.Cross(east, axis);
                double circulation = 0, inflow = 0;
                for (int j = 0; j < 12; j++)
                {
                    double t = j * Math.PI / 6;
                    var offset = east * (float)Math.Cos(t) + pole * (float)Math.Sin(t);
                    var p = (axis + data.x * offset).normalized;
                    var wind = EarthWeather.Sample(p, time);
                    circulation += UnityEngine.Vector3.Dot(wind, UnityEngine.Vector3.Cross(offset, axis));
                    inflow -= UnityEngine.Vector3.Dot(wind, offset);
                }
                if (circulation * data.w <= 0 || inflow <= 0)
                    throw new Exception("Reversed circulation or outflow on day " + day);
            }
        }
        if (peaks != 97 || north != 62 || south != 35 || largest - smallest < 48 || maxSize - minSize < .90f)
            throw new Exception("Cyclone count or size distribution");
        Console.WriteLine("PASS {0} cyclone peaks, both hemispheres, inflow, replay and wind radii {1:F1}-{2:F1} km",
            peaks, smallest, largest);
    }

    static void WeatherContinuity()
    {
        if (default(WeatherInterval).Mix(42) != 0) throw new Exception("Single chart channel");
        foreach (double radius in new[] { 6371000.0, 1592750.0, 600000.0, 12000.0 })
        {
            double step = new WeatherInterval(0, radius).Step;
            foreach (int n in new[] { -3, -2, -1, 0, 1, 20000000 })
            {
                var a = new WeatherInterval((n + .25) * step, radius);
                var b = new WeatherInterval((n + 1.25) * step, radius);
                var skip = new WeatherInterval((n + 3.25) * step, radius);
                if (!b.Continues(a) || a.Continues(b) || skip.Continues(a) ||
                    Math.Abs(a.Mix(b.Start) - b.Mix(b.Start)) > 1e-5 ||
                    a.Mix(a.Start - step) != a.Mix(a.Start) || a.Mix(b.Start + step) != b.Mix(b.Start))
                    throw new Exception("Weather interval rollover or seek");
                for (int i = 0; i <= 120; i++)
                {
                    float mix = a.Mix(a.Start + step * i / 120);
                    if (Math.Abs((a.Reversed ? 1 - mix : mix) - i / 120.0) > 1e-5)
                        throw new Exception("Uneven weather motion");
                }
            }
        }
        Console.WriteLine("PASS weather interpolation, rollover, seeks and planet rescaling");
    }

    static void InlandWater()
    {
        const int n=InlandIce.Side, middle=n/2, centre=middle*(n+1);
        var mask=new InlandIce.BasinMask();
        var survey=new float[n*n];
        void Survey(Func<int,int,float> sample,int inset=0)
        {
            for(int i=0;i<survey.Length;i++) survey[i]=sample(i%n-middle,i/n-middle);
            mask.Begin(survey,inset);
            int steps=0;
            while(!mask.Step()) if(++steps>n*n) throw new Exception("Inland survey stalled");
        }
        Survey((x,y)=>-120);
        if(mask.HasIce) throw new Exception("Froze open sea");
        Survey((x,y)=>x<4 ? -3 : 2);
        if(mask.HasIce) throw new Exception("Froze a beach");
        Survey((x,y)=>x*x+y*y<49 ? -3 : 2,n/4);
        if(!mask.HasIce || mask.Pixels[centre].r!=255 || mask.Pixels[centre].g!=0 ||
            mask.Pixels[centre+9].r!=0) throw new Exception("Inland lake or dry ground");
        Survey((x,y)=>Math.Abs(x)<3 ? -5-y*.1f : 3);
        if(!mask.HasIce || mask.Pixels[centre].g!=255 || mask.Pixels[centre].a<250 ||
            Math.Abs(mask.Pixels[centre].b-128)>1) throw new Exception("River direction");
        Survey((x,y)=>Math.Abs(x-y)<3 ? -5+y*.1f : 3);
        if(!mask.HasIce || mask.Pixels[centre].g!=255 ||
            mask.Pixels[centre].a>50 || mask.Pixels[centre].b>50) throw new Exception("Diagonal river");
        Survey((x,y)=>x==1 && y==1 ? float.NaN : x*x+y*y<49 ? -3 : 2);
        if(mask.HasIce) throw new Exception("Invalid terrain");
        InlandIce.Phase(265,268,out var pack,out var breakup);
        if(pack!=1 || breakup!=0) throw new Exception("Frozen river");
        InlandIce.Phase(273,267,out pack,out breakup);
        if(pack<=0 || breakup<.8f) throw new Exception("Spring breakup");
        InlandIce.Phase(273,278,out pack,out breakup);
        if(breakup!=0) throw new Exception("Unexpected autumn breakup");
        InlandIce.Phase(280,270,out pack,out breakup);
        if(pack!=0 || breakup!=0) throw new Exception("Warm summer water");
        Console.WriteLine("PASS inland lake, river, coast and ocean masks, freeze and spring-only breakup");
    }

    static void Seasons()
    {
        const float latitude=0.78801f, tilt=0.39778f; // 52 degrees, 23.44 degrees
        foreach(float y in new[] {-1f,-latitude,0f,latitude,1f})
        foreach(float d in new[] {-1f,-tilt,0f,tilt,1f})
        {
            float t=SeasonalClimate.SeaLevelKelvin(y,d);
            if(!(t>200 && t<320) || Math.Abs(t-SeasonalClimate.SeaLevelKelvin(-y,-d))>0.0001f)
                throw new Exception("Solar climate symmetry or polar day/night");
        }
        float summer=SeasonalClimate.SeaLevelKelvin(latitude,tilt);
        float winter=SeasonalClimate.SeaLevelKelvin(latitude,-tilt);
        if(SeasonalClimate.Frozen(summer)!=0 || SeasonalClimate.Frozen(winter)!=1 ||
            SeasonalClimate.Frozen(272)!=0.5f ||
            SeasonalClimate.Frozen(SeasonalClimate.SurfaceKelvin(latitude,tilt,2))!=1)
            throw new Exception("Seasonal rain, snow or mountain temperature");
        Console.WriteLine("PASS hemisphere reversal, polar day/night, snow line and thaw ({0:F1} K to {1:F1} K)",winter,summer);
    }

    static void Check(string name, double radius, double height, string altitude, string thickness,
        double expectedBase, double expectedThickness, bool types = false)
    {
        var node = new ConfigNode("CLOUD_LAYER");
        node.AddNode("PROCEDURAL").AddValue("featureSize", "0.2R");
        if (altitude != null) node.AddValue("altitude", altitude);
        if (types)
        {
            var type = node.AddNode("TYPES").AddNode("TYPE");
            type.AddValue("bottom", "4200m");
            type.AddValue("top", "4220m");
        }
        else node.AddValue("thickness", thickness);
        var cfg = new CloudLayerConfig { Name = name, Volumetric = true, Node = node };
        var volume = VolumeLayerBuilder.Build(cfg, name + "@Test", radius, height);
        var shell = volume.Flat;
        double center = expectedBase + expectedThickness * 0.5;
        double expectedRadius = radius + center;
        bool ok = Math.Abs(volume.BottomKm * 1000 - expectedBase) < 0.01 &&
            Math.Abs(volume.ThicknessKm * 1000 - expectedThickness) < 0.01 &&
            Math.Abs(shell.AltitudeKm * 1000 - center) < 0.01 &&
            Math.Abs(shell.ShellRadiusM - expectedRadius) <= 0.5 &&
            Math.Abs(shell.BaseFrequency - expectedRadius / (0.2 * radius)) < 1e-6 &&
            shell.ThicknessKm == volume.ThicknessKm;
        Console.WriteLine("{0} {1}: base {2} m, thickness {3} m, proxy {4} m",
            ok ? "PASS" : "FAIL", name, volume.BottomKm * 1000, volume.ThicknessKm * 1000, shell.AltitudeKm * 1000);
        if (!ok) failures++;
    }

    static void IceBounds(float radiusKm, FlatCloudLayer ice, FlatCloudLayer liquid)
    {
        var view = new PlanetView { RadiusKm = radiusKm };
        view.Clouds.Add(liquid);
        if (view.OuterRadiusKm != radiusKm + liquid.AltitudeKm)
            throw new Exception("Liquid proxy should still intersect its centre sphere");
        view.Clouds.Add(ice);
        view.SunOccluders.Add(ice);
        float centre = radiusKm + ice.AltitudeKm, half = 0.5f * ice.ThicknessKm;
        if (view.OuterRadiusKm != centre + half)
            throw new Exception("Ice top clipped by planet bounds");
        // Both the distant Sun and a nearby light can be obscured in the
        // upper half of the layer, where a zero-thickness shell misses both.
        var up = UnityEngine.Vector3.up;
        view.CameraPosKm = up * (centre + 0.5f * half);
        if (!SunFlarePass.CloudsInRange(view, up, 0, 0) || !SunFlarePass.CloudsInRange(view, up, 2, 0))
            throw new Exception("Light mask clipped inside upper ice");
        view.CameraPosKm = up * (centre + 2 * half);
        if (SunFlarePass.CloudsInRange(view, up, 0, 0) || SunFlarePass.CloudsInRange(view, up, 2, 0))
            throw new Exception("Light mask retained above ice");
    }

    static void AtlasScale(string body, double reference, double height, bool embedded)
    {
        foreach (double scale in new[] { 1, 0.25, 2 })
        {
            double radius = reference * scale;
            double atmosphere = height * Math.Sqrt(scale);
            var node = new ConfigNode("CLOUD_LAYER");
            node.AddNode("PROCEDURAL");
            node.AddValue("altitude",embedded ? "0.02H" : "1500m");
            node.AddValue("thickness",embedded ? "0.05H" : "4000m");
            var config = new CloudLayerConfig { Name = "Test", Volumetric = true, Node = node };
            var volume = VolumeLayerBuilder.Build(config,body+"@Test",radius,atmosphere);
            var ice = volume.ApplyAtlas(body,null,radius,atmosphere,1234567,embedded);
            IceBounds((float)(radius * 0.001), ice, volume.Flat);
            double altitude = (embedded ? 0.02 * height : 1500) * scale;
            double depth = (embedded ? 0.05 * height : 4000) * scale;
            double crown = body == "Earth" ? Math.Min(1.8 * scale, 0.22 * depth / 1000) : 0;
            if (Math.Abs(volume.AtlasCrownKm - crown)>1e-5 ||
                ice.AltitudeKm + 1e-5 < volume.BottomKm + volume.ThicknessKm + crown + 0.65 * scale)
                throw new Exception("Atlas crown or ice clearance mismatch " + body + " " + scale);
            if (Math.Abs(volume.BottomKm*1000-altitude)>0.01 || Math.Abs(volume.ThicknessKm*1000-depth)>0.01 ||
                Math.Abs(volume.Density*scale-9)>0.001 || !ice.Cirrus || ice.VolumeProxy ||
                ice.AltitudeKm < volume.BottomKm+volume.ThicknessKm || !volume.Flat.NativeAtlas ||
                Math.Abs(ice.YearPhase(-10)-ice.YearPhase(1234557))>1e-12 ||
                ice.ForecastTime(1234567)!=0 || volume.Flat.YearSeconds!=ice.YearSeconds)
                throw new Exception("Atlas scale mismatch "+body+" "+scale);
        }
        Console.WriteLine("PASS {0} {1} atlas at 1x, 1/4x and 2x",body,embedded ? "embedded" : "default");
    }

    static void WeatherMotion()
    {
        bool enabled = WindField.Enabled;
        try
        {
            foreach (double scale in new[] { 1d, 0.25d, 2d })
            {
                double year = EarthWeather.Year * Math.Pow(scale, 1.5);
                double radius = 6371000d * scale;
                int count = (int)Math.Round(year / (21600d * scale));
                WindField.Enabled = true;
                EarthWeather.AirMasses(0, year, radius, out var start, out var next);
                EarthWeather.AirMasses(1, year, radius, out var end, out var repeat);
                EarthWeather.AirMasses(-1e-7 / count, year, radius, out var prior, out var last);
                EarthWeather.AirMasses(0.5 / count, year, radius, out var mid, out var midNext);
                EarthWeather.AirMasses(1.0000001 / count, year, radius, out var joined, out var successor);
                if (start.sqrMagnitude != 0 || end.sqrMagnitude != 0 || (next-repeat).sqrMagnitude > 1e-12f ||
                    (last-start).sqrMagnitude - last.w*last.w > 1e-10f || prior.w < 0.99999f ||
                    Math.Abs(mid.w - 0.5f)>1e-5f || (midNext-next).sqrMagnitude>1e-10f ||
                    Math.Abs(next.w * radius - year/count)>0.01 || joined.sqrMagnitude<1e-6f ||
                    Math.Abs(joined.x-next.x)+Math.Abs(joined.y-next.y)+Math.Abs(joined.z-next.z)>1e-5f ||
                    (successor-next).sqrMagnitude<1e-6f)
                    throw new Exception("Air mass trajectory or annual seam mismatch at " + scale);
                WindField.Enabled = false;
                EarthWeather.AirMasses(0.17, year, radius, out var a, out var b);
                if (a.sqrMagnitude != 0 || b.sqrMagnitude != 0) throw new Exception("Disabled atlas wind");
            }
        }
        finally { WindField.Enabled = enabled; }
        Console.WriteLine("PASS advancing air masses, forecast joins, wind switch and year seam at 1x, 1/4x and 2x");
    }

    static void Daylight()
    {
        var up = new UnityEngine.Vector3(0, 1, 0);
        foreach (float scale in new[] { 1f, 0.25f, 2f })
        {
            var m = new AtmosphereMedium { GroundRadius = 6371f * scale };
            var cruise = up * (6382f * scale);
            if (m.DaylightGain(cruise, up) != 1) throw new Exception("Default profile exposure");
            if (m.SurfaceLift(6416f*scale)!=0) throw new Exception("Uncalibrated terrain changed");
            m.HighSurfaceGain=2.85f;
            if (m.SurfaceLift(6374f*scale)!=0 || m.SurfaceLift(6771f*scale)!=0 ||
                Math.Abs(m.SurfaceLift(6416f*scale)-1.85f)>0.001 ||
                !(m.SurfaceLift(6382f*scale)>0 && m.SurfaceLift(6382f*scale)<1.85f) ||
                !(m.SurfaceLift(6550f*scale)>0 && m.SurfaceLift(6550f*scale)<1.85f))
                throw new Exception("High surface exposure at scale "+scale);
            m.HdrDaylightGain = 5.6f;
            float dusk = m.DaylightGain(cruise, new UnityEngine.Vector3(0.99277f, 0.12f, 0));
            float limb = m.DaylightGain(up * (6416f * scale), up);
            if (Math.Abs(m.DaylightGain(cruise, up) - 5.6f) > 0.001 ||
                m.DaylightGain(cruise, -up) != 1 || m.DaylightGain(up * (6771f * scale), up) != 1 ||
                Math.Abs(dusk - 3.3f) > 0.001 || limb <= 1 || limb >= 5.6f)
                throw new Exception("Flight daylight mismatch at scale " + scale);
        }
        foreach (var body in new[]{"Earth","Kerbin"})
        foreach (float scale in new[]{1f,0.25f,2f})
        {
            float radius=(body=="Earth" ? 6371 : 600)*scale;
            var pv=new PlanetView {Name=body,RadiusKm=radius,FlightView=true};
            float previous=0;
            for (int i=0;i<=200;i++)
            {
                pv.CameraPosKm=up*(radius*(1+i*0.001f));
                float weight=pv.OrbitalLightWeight();
                if(weight<previous || weight>1 || (i<=2 && weight!=0))
                    throw new Exception("Orbital light discontinuity");
                previous=weight;
            }
            if(previous!=1) throw new Exception("Missing orbital light");
            pv.MapView=true;
            if(pv.OrbitalLightWeight()!=0) throw new Exception("Double map lighting");
            pv.MapView=false; pv.FlightView=false;
            if(pv.OrbitalLightWeight()!=0) throw new Exception("Menu lighting changed");
        }
        Console.WriteLine("PASS orbital light handoff, map and menu isolation");
        Console.WriteLine("PASS high surface exposure at 1x, 1/4x and 2x");
        Console.WriteLine("PASS flight, sunset, night and orbit daylight at 1x, 1/4x and 2x");
    }

    static void Lightning()
    {
        var method=typeof(VolumeCloudLayer).Assembly.GetType("ReAtmo.EnvironmentFeature")
            .GetMethod("HasStrike",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var strike=(Func<double,float,bool,bool,bool>)Delegate.CreateDelegate(typeof(Func<double,float,bool,bool,bool>),method);
        foreach (float liquid in new[]{ 0f,0.45f,0.55f,0.7f,0.8f,1f })
        for (int kind=0;kind<3;kind++)
        {
            int count=0;
            for (int slot=0;slot<120000;slot++)
                if(strike(1e9+slot,liquid,kind!=0,kind==2)) count++;
            double rate=count/12000d;
            double limit=kind==2 ? 0.16 : kind==1 ? 0.8 : 2.2;
            double target=limit*Math.Pow(Math.Max(0,liquid-0.55)/0.45,2);
            if(Math.Abs(rate-target)>0.04 || target==0 && count!=0) throw new Exception("Unexpected local flash rate");
            Console.WriteLine("PASS liquid={0} region={1} flashes/min={2:F3}",liquid,kind,rate);
        }
    }

    static void Contrails()
    {
        if (!JetContrail.CanForm(218,24500,0.38f,1.15f,235,225) ||
             JetContrail.CanForm(273,24500,0.38f,1.15f,235,225) ||
             JetContrail.CanForm(218,0,0,1.15f,235,225) ||
             JetContrail.CanForm(218,24500,0.38f,1.15f,0,85) ||
             JetContrail.CanForm(218,24500,0.38f,1.15f,90,0))
            throw new Exception("Contrail temperature, vacuum or speed gate");
        Console.WriteLine("PASS contrail formation, warm air, vacuum and stationary aircraft");
        var idle = new JetContrail(0,225,1.15f,218);
        var light = new JetContrail(6,225,1.15f,218);
        var full = new JetContrail(98,225,1.15f,218);
        var dry = new JetContrail(98,225,0.6f,218);
        var fast = new JetContrail(98,625,1.15f,218);
        if (idle.Opacity != 0 || light.Opacity <= 0 || light.Opacity >= full.Opacity ||
            light.Radius >= full.Radius || full.Gap <= full.Radius ||
            dry.Lifetime >= full.Lifetime || full.Lifetime > 420 ||
            fast.Interval >= full.Interval || fast.Opacity >= full.Opacity ||
            JetContrail.Spread(0) != 0 || JetContrail.Spread(20) <= JetContrail.Spread(2))
            throw new Exception("Contrail plume response");
        Console.WriteLine("PASS per-nozzle thrust, ice persistence, spacing and spreading");
    }

    static void JetPlumes()
    {
        var method = typeof(VolumeCloudLayer).Assembly.GetType("ReAtmo.EngineWind")
            .GetMethod("AirBreathing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var jet = (Func<EngineType, bool, bool>)Delegate.CreateDelegate(typeof(Func<EngineType, bool, bool>), method);
        if (!jet(EngineType.Turbine, false) || !jet(EngineType.ScramJet, false) ||
            !jet(EngineType.Generic, true) || !jet(EngineType.LiquidFuel, true) ||
            jet(EngineType.LiquidFuel, false) || jet(EngineType.SolidBooster, false) ||
            jet(EngineType.Generic, false) || jet(EngineType.Nuclear, false))
            throw new Exception("Jet and rocket plume classification");
        Console.WriteLine("PASS air-breathing and closed-cycle plume classification");
    }

    static void WingVapour()
    {
        float rising=WingVortices.SheetResponse(0,1,0.064f);
        float falling=WingVortices.SheetResponse(1,0,0.10f);
        float half=WingVortices.SheetResponse(0,1,0.032f);
        if (rising<0.89f || rising>=1 || falling<0.09f || falling>0.11f ||
            Math.Abs(rising-WingVortices.SheetResponse(half,1,0.032f))>1e-5f)
            throw new Exception("Wing sheet response time or timestep dependence");
        Console.WriteLine("PASS wing sheet onset, release and split timestep");
        var pull = WingVortices.Strength(181,14500,21,4.7f,0.77f,282);
        var turn = WingVortices.Strength(181,14500,7,5.5f,0.77f,282);
        var light = WingVortices.Strength(181,14500,7,1,0.77f,282);
        if (pull.x < 0.9f || pull.y < 0.9f || turn.x <= light.x || light.y <= light.x ||
            WingVortices.Strength(181,14500,2,1,0.77f,282).sqrMagnitude > 0 ||
            WingVortices.Strength(181,14500,21,5,0.12f,282).sqrMagnitude > 0 ||
            WingVortices.Strength(181,0,21,5,0.77f,282).sqrMagnitude > 0 ||
            WingVortices.Strength(0,14500,21,5,0.77f,282).sqrMagnitude > 0)
            throw new Exception("Wing condensation load, incidence or moisture gate");
        Console.WriteLine("PASS wing sheet, wingtip-only activation, dry air, vacuum and parked craft");
        var trails = new TrailSegments();
        var a = UnityEngine.Vector3.forward;
        var b = UnityEngine.Vector3.right;
        for (int i=0;i<TrailSegments.Capacity-TrailSegments.WingReserve;i++)
            trails.Add(a,b,0.001f,0.001f,1,true,0,0);
        trails.WingSheets(a,a,b,0.0065f,pull.x);
        for (int i=0;i<26;i++)
            trails.AddVapour(a,b,0.0001f,0.0002f,pull.y,false,i*0.05f,1);
        int sheets=0, tips=0;
        for (int i=0;i<trails.Count;i++)
        {
            if (trails.Look[i].y==3) sheets++;
            if (trails.Look[i].y==2) tips++;
        }
        if (trails.Count != TrailSegments.Capacity || sheets != 6 || tips != 26 ||
            trails.WingNormal.y < 0.99f) throw new Exception("Wing span budget or frame");
        Console.WriteLine("PASS 6 wing clouds and 26 tip spans beside engine and vent trails");
    }

    static void DistrictLights()
    {
        const int side=CityLighting.Pixels;
        var pixels=new UnityEngine.Color32[side*side];
        if (CityLighting.AddDistrict(pixels,0,0,1,0,0) ||
            CityLighting.AddDistrict(pixels,50,0,1,300,200) ||
            CityLighting.AddDistrict(pixels,0,0,0,300,200))
            throw new Exception("Empty or off-map district lit the grid");
        int centre=side*(side/2)+side/2;
        CityLighting.AddDistrict(pixels,0,0,2,200,0);
        byte lamps=pixels[centre].r;
        if (lamps==0 || pixels[centre].g!=0 || pixels[0].r!=0 ||
            pixels[centre+10].r>=lamps || pixels[centre-1].r!=lamps)
            throw new Exception("Road lighting footprint");
        CityLighting.AddDistrict(pixels,0,0,2,0,500);
        if (pixels[centre].g==0 || pixels[centre].r!=lamps)
            throw new Exception("Building and road lights mixed");
        for (int i=0;i<16;i++) CityLighting.AddDistrict(pixels,0,0,2,480,600);
        if (pixels[centre].r!=255 || pixels[centre].g!=255)
            throw new Exception("District overflow");
        Console.WriteLine("PASS independent road/window lighting, distance and overlap limits");
    }

    static void CloudLimits()
    {
        var steps = new[] { 128, 72, 52, 36 };
        var light = new[] { 6, 3, 2, 1 };
        for (int tier = 0; tier <= 3; tier++)
        {
            var s = new VolumeSettings { Downscale=1, Steps=128, LightSteps=6, NearDetail=true, GroundShadow=true };
            CloudStepPlan.LimitCost(ref s, tier);
            if (s.Downscale != tier+1 || s.Steps != steps[tier] || s.LightSteps != light[tier] ||
                s.DisableShafts != (tier==3) || s.NearDetail != (tier!=3) || !s.GroundShadow)
                throw new Exception("Unexpected cloud cost limit at tier " + tier);
            var low = new VolumeSettings { Downscale=4, Steps=19, LightSteps=1, DisableShafts=true };
            CloudStepPlan.LimitCost(ref low, tier);
            if (low.Downscale != 4 || low.Steps != 19 || low.LightSteps != 1 || !low.DisableShafts || low.NearDetail)
                throw new Exception("Cloud limit raised a lower setting");
        }
        Console.WriteLine("PASS cloud cost limits and lower manual settings");
    }

    static void BodyProfiles()
    {
        var names=new System.Collections.Generic.HashSet<string>();
        using (var stream=typeof(CloudStepPlan).Assembly.GetManifestResourceStream("ReAtmo.SolarSystem.cfg"))
        using (var reader=new System.IO.StreamReader(stream))
        {
            var root=ConfigNode.Parse(reader.ReadToEnd());
            var colours=root.GetNode("REATMO_REFLECTORS");
            foreach (string name in "Moho Eve Gilly Kerbin Mun Minmus Duna Ike Dres Jool Laythe Vall Tylo Bop Pol Eeloo Mercury Venus Earth Moon Mars Jupiter Saturn Uranus Neptune".Split(' '))
            {
                var rgb=ReAtmo.Atmosphere.MediumBuilder.Vec3(colours.GetValue(name),UnityEngine.Vector3.zero);
                if (!(rgb.x>0 && rgb.y>0 && rgb.z>0 && rgb.x<=1 && rgb.y<=1 && rgb.z<=1))
                    throw new Exception("Invalid reflector tint for "+name);
            }
            foreach (var body in root.GetNodes("REATMO_BODY"))
            {
                string name=body.GetValue("name");
                if (!names.Add(name)) throw new Exception("Duplicate "+name);
                CheckProfile(body);
            }
        }
        foreach (string name in "Venus Earth Mars Jupiter Saturn Titan Uranus Neptune Triton Pluto Kerbin Eve Duna Jool Laythe".Split(' '))
            if (!names.Contains(name)) throw new Exception("Missing "+name);
        const string folder="GameData/ReAtmo/Configs/Bodies";
        if (System.IO.Directory.Exists(folder))
            foreach (string name in "Kerbin Laythe Earth Duna Eve Jool".Split(' '))
                CheckProfile(ConfigNode.Parse(System.IO.File.ReadAllText(folder+"/"+name+".cfg")).GetNode("REATMO_BODY"));
        Console.WriteLine("PASS atmospheric profiles, cloud geometry and reflector colours");
        Console.WriteLine("PASS Mars slant opacity and four map-only giants at three scales and 21 scattering angles");
    }

    static void CheckProfile(ConfigNode body)
    {
        string name=body.GetValue("name");
        var layers=body.GetNodes("CLOUD_LAYER");
        if (layers.Length==0) throw new Exception("No clouds for "+name);
        foreach (double scale in new[]{0.25,1,2})
        {
            bool relative=body.HasValue("profile");
            double radius=600000*scale, depth=relative ? 70000*scale : 140000;
            if (name=="Mars") { radius=3389500*scale; depth=125000*scale; }
            if (name=="Jupiter") { radius=69911000*scale; depth=1550000*scale; }
            if (name=="Saturn") { radius=58232000*scale; depth=2000000*scale; }
            if (name=="Uranus") { radius=25362000*scale; depth=1400000*scale; }
            if (name=="Neptune") { radius=24622000*scale; depth=1250000*scale; }
            var medium=ReAtmo.Atmosphere.MediumBuilder.Build(body.GetNode("ATMOSPHERE"),radius,depth,null);
            if (!(medium.LimbHaze>0 && medium.LimbHaze<=0.08f)) throw new Exception("Limb haze for "+name);
            foreach (var layer in layers)
            {
                var cfg=new CloudLayerConfig {Name=layer.GetValue("name"),Node=layer,Volumetric=layer.GetValue("type")=="Volumetric"};
                var flat=cfg.Volumetric ? VolumeLayerBuilder.Build(cfg,name+"@Test",radius,depth).Flat :
                    FlatLayerBuilder.Build(cfg,name+"@Test",radius,depth);
                if (!(flat.ThicknessKm>0 && flat.AltitudeKm>0 && flat.AltitudeKm<depth/1000 &&
                      flat.BaseFrequency>0 && flat.DetailFrequency>0 && flat.Opacity>0 && flat.WindSpeed!=0))
                    throw new Exception("Cloud parameters for "+name);
                if (name=="Mars")
                {
                    // FlatClouds.SlantAlpha bounds a fully covered grazing ray.
                    if (!flat.Cirrus || cfg.Volumetric || flat.AnnualWeather || flat.Coverage>0.16f ||
                        flat.BaseFrequency<20 || 1-Math.Pow(1-flat.Opacity,5)>0.37 || flat.ShadowStrength>0.015f)
                        throw new Exception("Mars ice veil too broad or opaque");
                }
                bool giant=name=="Jupiter" || name=="Saturn" || name=="Uranus" || name=="Neptune";
                if (giant)
                {
                    if (cfg.Volumetric || layer.GetNode("PROCEDURAL")!=null || !flat.RequiresScaledMap ||
                        flat.HasCoverage || flat.Jets>0.5f || flat.Erosion!=0 || flat.MapChannel.w!=0 ||
                        flat.Opacity>0.2f || flat.ThicknessKm>=2*flat.AltitudeKm)
                        throw new Exception("Missing map, shadow or Jool tint guard for "+name);
                    var ray=medium.RayleighScattering*medium.RayleighScaleHeight;
                    var mie=medium.MieScattering*medium.MieScaleHeight;
                    // Vertical single scattering with the same Rayleigh and
                    // Cornette-Shanks factors as AtmosphereCommon, up to 4 pi.
                    double g=medium.MieAnisotropy;
                    for (int i=-10;i<=10;i++)
                    {
                        double mu=i*0.1;
                        var rgb=ray*(float)(0.75*(1+mu*mu)) +
                            mie*(float)(1.5*(1-g*g)*(1+mu*mu)/((2+g*g)*Math.Pow(1+g*g-2*g*mu,1.5)));
                        bool warm=name=="Jupiter" || name=="Saturn";
                        if (warm ? !(rgb.x>rgb.y && rgb.y>rgb.z && flat.Tint.r>flat.Tint.b) :
                            !(rgb.z>rgb.y && rgb.y>rgb.x && flat.Tint.b>flat.Tint.r))
                            throw new Exception("Giant scattering colour for "+name+" at "+mu);
                    }
                }
                else if (flat.RequiresScaledMap || !flat.HasCoverage) throw new Exception("Unrelated map gate for "+name);
            }
        }
    }

    static void FlightVolume()
    {
        if (CloudStepPlan.BufferSize(1920,1.5f)!=1280 || CloudStepPlan.BufferSize(1080,1.25f)!=864 ||
            CloudStepPlan.BufferSize(1919,2)!=959 || CloudStepPlan.BufferSize(1,4)!=8)
            throw new Exception("Fractional cloud buffer dimensions");
        var view=new PlanetView { RadiusKm=6371, CameraPosKm=UnityEngine.Vector3.up*6389 };
        var low=new VolumeCloudLayer { BottomKm=1, ThicknessKm=8, Flat=new FlatCloudLayer {NativeAtlas=true,AnnualWeather=true} };
        view.Volumes.Add(low);
        var up=UnityEngine.Vector3.up;
        if (VolumeCloudPass.AboveVisibleDecks(view,up,1,1)) throw new Exception("Culled a cyclone tower");
        view.CameraPosKm=up*6400;
        if (!VolumeCloudPass.AboveVisibleDecks(view,up,1,1) ||
            VolumeCloudPass.AboveVisibleDecks(view,-up,1,1) ||
            VolumeCloudPass.AboveVisibleDecks(view,(up+UnityEngine.Vector3.right).normalized,1,1))
            throw new Exception("Cloud frustum or grazing ray");
        view.Volumes.Add(new VolumeCloudLayer { BottomKm=28, ThicknessKm=2, Flat=new FlatCloudLayer() });
        if (VolumeCloudPass.AboveVisibleDecks(view,up,1,1)) throw new Exception("Culled an upper layer");
        var side=UnityEngine.Vector3.forward;
        var ahead=UnityEngine.Vector3.right;
        for (int quality=0;quality<3;quality++)
        {
            var solver=new FlightFlow(quality,1);
            var centre=new UnityEngine.Vector3(solver.Width/2,solver.Height/2,solver.Depth/2);
            solver.Advance(side,5);
            var free=solver.Probe(centre);
            if (Math.Abs(free.z-1)>0.001f || Math.Abs(free.w)>0.001f || Math.Abs(free.x)>0.001f)
                throw new Exception("Lateral free stream changed");
            solver.Clear();
            solver.Obstacle(0,centre,UnityEngine.Vector3.one*3);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            solver.Advance(ahead,60);
            watch.Stop();
            var wake=solver.Probe(centre+ahead*3);
            var outside=solver.Probe(centre+ahead*3+side*5);
            var left=solver.Probe(centre-ahead*2-side*2);
            var right=solver.Probe(centre-ahead*2+side*2);
            Console.WriteLine($"3D tier {quality}: wake {wake.x:F3}, outside {outside.x:F3}, lateral {left.z:F3}/{right.z:F3}, {watch.Elapsed.TotalMilliseconds/60:F2} ms/step");
            if (!(wake.x+0.1f<outside.x && left.z< -0.01f && right.z>0.01f && solver.Results[0].w>0))
                throw new Exception("Missing wake, lateral displacement or stagnation pressure");
            solver.Queue(side,2);
            if (!System.Threading.SpinWait.SpinUntil(()=>!solver.Busy,5000) || solver.Failure!=null ||
                solver.Steps!=2 || !(solver.Results[0].sqrMagnitude<10))
                throw new Exception("Async sideslip reset",solver.Failure);
        }
        var velocity=ahead*100;
        float cp=AirLoads.ApplyFlight(ref velocity,ahead,100,340,ahead+side*0.15f,1,1);
        if (!(velocity.z>14 && cp>0)) throw new Exception("Missing spanwise correction");
        velocity=ahead*400;
        cp=AirLoads.ApplyFlight(ref velocity,ahead,400,340,ahead+side*0.15f,1,1);
        if (velocity.z!=0 || cp!=0) throw new Exception("Supersonic correction");
        Console.WriteLine("PASS fractional buffers and 3D flight airflow");
    }

    static int Main()
    {
        FlightViewTest.Run();
        CheckCloudLightBinding();
        CloudFamilies();
        FlightVolume();
        BodyProfiles();
        CloudLimits();
        DistrictLights();
        var reuse = typeof(CloudHistory).GetMethod("ReuseSolar",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        bool CanReuse(int age, double elapsed, float shift, float oldY, float newY)
        {
            return (bool)reuse.Invoke(null, new object[] { age, elapsed, shift*shift,
                new UnityEngine.Vector3(0,oldY,0), new UnityEngine.Vector3(0,newY,0) });
        }
        if (!CanReuse(2,.05,.007f,.4f,.40001f) || CanReuse(3,.06,0,0,0) ||
            CanReuse(0,-.081,0,0,0) || CanReuse(0,.01,.011f,0,0) || CanReuse(0,.01,0,0,.001f) ||
            CanReuse(0,.01,0,.94999f,.95001f) || CanReuse(0,.01,0,-.95001f,-.94999f))
            throw new Exception("Solar shadow history crossed a refresh boundary");
        Console.WriteLine("PASS solar history age, time, travel, sun direction and projection changes");
        var flight = new VolumeSettings { Downscale=4, Steps=36, StepLength=32, LightSteps=1, GroundShadow=true };
        var air = new PassSettings { WorkFraction=0.5f, Steps=12, Exposure=9 };
        flight.Adaptive = new UnityEngine.Vector4(0.2f, 0.45f, 0.25f, 0.91f);
        var still = flight;
        var photo = air;
        CloudStepPlan.CaptureClouds(ref still);
        CloudStepPlan.CaptureAtmosphere(ref photo);
        if (still.CoverageSize!=16384 || still.WeatherSize!=65536 || still.Steps!=640 || still.Downscale!=1 || still.StepLength!=0.5f || still.LightSteps!=8 ||
            !still.NearDetail || !still.Detail || !still.GroundShadow || photo.WorkFraction!=1 ||
            photo.Steps!=64 || !photo.ExactComposite || photo.Exposure!=9 ||
            flight.Steps!=36 || flight.Downscale!=4 || flight.Detail || air.Steps!=12 || air.WorkFraction!=0.5f)
            throw new Exception("Stock capture quality or frame isolation");
        still.Steps=850;
        CloudStepPlan.CaptureClouds(ref still);
        if (still.Steps!=850) throw new Exception("Capture reduced custom sampling");
        if (still.Adaptive != UnityEngine.Vector4.zero || flight.Adaptive.x!=0.2f)
            throw new Exception("Capture changed flight sampling or kept reduced adaptive settings");
        Console.WriteLine("PASS capture and flight sampling isolation");
        Console.WriteLine("PASS screenshot overrides are local to a single frame");
        SettingsWeatherTest.Run();
        WeatherContinuity();
        CycloneCalendar();
        InlandWater();
        Seasons();
        foreach (bool builtIn in new[]{false,true})
        {
            AtlasScale("Earth",6371000,140000,builtIn);
            AtlasScale("Kerbin",600000,70000,builtIn);
            AtlasScale("Laythe",500000,50000,builtIn);
        }
        Daylight();
        WeatherMotion();
        Lightning();
        Contrails();
        WingVapour();
        JetPlumes();
        Check("Kerbin", 600000, 70000, "0m", "200m", 0, 200);
        Check("Earth", 6371000, 140000, "0H", "1km", 0, 1000);
        Check("Scaled", 1500000, 90000, "0R", "0.0002H", 0, 50);
        Check("Mountain", 6371000, 140000, "1km", null, 4200, 50, true);
        Check("Automatic", 24000, 500, "0.025H", "0.071H", 12.5, 50);
        Check("Default", 600000, 70000, null, "500m", 1400, 500);
        Check("Invalid", 600000, 70000, "-10m", "500m", 1400, 500);
        Check("Stock", 600000, 70000, "0.021428571H", "0.088571429H", 1500, 6200);
        Check("RSS", 6371000, 140000, "0.0082142857H", "0.071428571H", 1150, 10000);
        var flat = new ConfigNode("CLOUD_LAYER");
        flat.AddNode("PROCEDURAL");
        flat.AddValue("altitude", "0m");
        flat.AddValue("thickness", "20m");
        var shell = FlatLayerBuilder.Build(new CloudLayerConfig { Node = flat }, "Flat", 600000, 70000);
        if (Math.Abs(shell.AltitudeKm - 4.9f) > 0.00001f || shell.ThicknessKm != 0.02f)
            throw new Exception("Flat-only layer changed");
        return failures;
    }
}
