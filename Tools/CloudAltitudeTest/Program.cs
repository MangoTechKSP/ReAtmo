using System;
using ReAtmo.Clouds;
using ReAtmo.Config;
using ReAtmo.RenderCore;

// Offline test using the real layer builders and the game's ConfigNode parser.
internal static class CloudAltitudeTest
{
    static int failures;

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
            double altitude = (embedded ? 0.02 * height : 1500) * scale;
            double depth = (embedded ? 0.05 * height : 4000) * scale;
            if (Math.Abs(volume.BottomKm*1000-altitude)>0.01 || Math.Abs(volume.ThicknessKm*1000-depth)>0.01 ||
                Math.Abs(volume.Density*scale-9)>0.001 || !ice.Cirrus || ice.VolumeProxy ||
                ice.AltitudeKm < volume.BottomKm+volume.ThicknessKm || !volume.Flat.NativeAtlas ||
                Math.Abs(ice.YearPhase(-10)-ice.YearPhase(1234557))>1e-12 ||
                ice.ForecastTime(1234567)!=0 || volume.Flat.YearSeconds!=ice.YearSeconds)
                throw new Exception("Atlas scale mismatch "+body+" "+scale);
        }
        Console.WriteLine("PASS {0} {1} atlas at 1x, 1/4x and 2x",body,embedded ? "embedded" : "default");
    }

    static void Lightning()
    {
        var method=typeof(VolumeCloudLayer).Assembly.GetType("ReAtmo.EnvironmentFeature")
            .GetMethod("HasStrike",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var strike=(Func<double,float,bool>)Delegate.CreateDelegate(typeof(Func<double,float,bool>),method);
        foreach (float liquid in new[]{ 0f,0.45f,0.5f,0.7f,0.8f,1f })
        {
            int count=0;
            for (int slot=0;slot<60000;slot++)
                if(strike(1e9+slot,liquid)) count++;
            double rate=count/6000d;
            double target=liquid<=0.45f ? 0 : 1+9*Math.Pow((liquid-0.45)/0.55,2);
            if(Math.Abs(rate-target)>0.08) throw new Exception("Unexpected local flash rate");
            Console.WriteLine("PASS liquid={0} flashes/min={1:F2}",liquid,rate);
        }
    }

    static int Main()
    {
        foreach (bool builtIn in new[]{false,true})
        {
            AtlasScale("Earth",6371000,140000,builtIn);
            AtlasScale("Kerbin",600000,70000,builtIn);
            AtlasScale("Laythe",500000,50000,builtIn);
        }
        Lightning();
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
