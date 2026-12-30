using System;
using ReAtmo;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine.Rendering;
using Mode = CameraManager.CameraMode;

internal static class FlightViewTest
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static void Run()
    {
        Check(VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.AfterOpaque) == InjectionPoint.VesselCoating &&
            VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.VesselCoating) == InjectionPoint.VesselLighting &&
            VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.VesselLighting) == InjectionPoint.VesselDepth &&
            !VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.VesselDepth).HasValue, "Vessel pass order");
        foreach (CameraKind kind in Enum.GetValues(typeof(CameraKind)))
            if (kind != CameraKind.Local)
                foreach (InjectionPoint point in Enum.GetValues(typeof(InjectionPoint)))
                    Check(!VesselSurface.Predecessor(kind, point).HasValue, "Vessel layer leaked to " + kind);
        Check(!VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.AfterTransparent).HasValue &&
            !VesselSurface.Predecessor(CameraKind.Local, InjectionPoint.BeforePost).HasValue,
            "Vessel layer displaced transparent objects or postprocessing");
        Check(VesselSurface.IsWindow(new UnityEngine.Color32(0x17,0x32,0x47,255)) &&
            !VesselSurface.IsWindow(new UnityEngine.Color32(0x10,0x27,0x43,255)) &&
            !VesselSurface.IsWindow(new UnityEngine.Color32(0x17,0x32,0x47,128)), "ReVehicles glazing selection");
        const int le = (int)CompareFunction.LessEqual;
        Check(VesselSurface.IsSolid(2000, "Opaque", true, le, false, false), "Solid fuselage rejected");
        Check(!VesselSurface.IsSolid(2000, "Transparent", true, le, false, false) &&
            !VesselSurface.IsSolid(2000, "TransparentCutout", true, le, false, false) &&
            !VesselSurface.IsSolid(3000, "", true, le, false, false) &&
            !VesselSurface.IsSolid(2000, "", true, le, true, false) &&
            !VesselSurface.IsSolid(2000, "", false, le, false, false) &&
            !VesselSurface.IsSolid(2000, "", true, le, false, true) &&
            !VesselSurface.IsSolid(2000, "", true, (int)CompareFunction.Always, false, false),
            "Window, decal or overlay treated as solid");
        Console.WriteLine("PASS vessel shadow ordering, camera isolation and material depth rules");

        object near = new object(), far = new object(), monitor = new object();
        var stack = new[] { near, far };
        Check(FlightViewState.OwnsLocal(near, near, null), "Single flight camera");
        Check(FlightViewState.OwnsLocal(far, near, stack), "Far camera missing from split view");
        Check(!FlightViewState.OwnsLocal(monitor, near, stack), "Instrument inherited the flight pass");
        Check(!FlightViewState.OwnsLocal(monitor, near, null), "Monitor replaced the main camera");

        var view = new FlightViewState();
        object ship = new object(), pilot = new object(), crew = new object(), window = new object();
        var configured = new FlareSettings
        {
            Intensity = 1.5f, GhostCount = 8, DepthTaps = 12, ResolveDisc = true,
            Spikes = true, Streak = true, Halo = true, Rays = true
        };
        view.Update(Mode.Flight, ship, null, null);
        Check(!view.Update(Mode.Flight, ship, pilot, window), "Exterior IVA overlay reset the sky");
        Check(view.Update(Mode.IVA, ship, pilot, window), "Missed cockpit entry");
        int first = view.Revision;
        for (int frame = 0; frame < 120; frame++)
            Check(!view.Update(Mode.IVA, ship, pilot, window), "Stable view discarded its history");
        Check(view.Revision == first && view.DropClearance == 1.5f, "Cabin precipitation clearance");
        Check(view.Update(Mode.IVA, ship, crew, window), "Seat swap");
        Check(view.Update(Mode.IVA, ship, crew, new object()), "Window swap");
        Check(view.Update(Mode.Internal, ship, null, window) && view.InCabin, "Internal camera");
        var lens = configured;
        view.FilterLens(ref lens);
        Check(lens.GhostCount == 0 && !lens.Spikes && !lens.Streak && !lens.Halo && !lens.Rays,
            "Exterior lens optics in cabin");
        Check(lens.ResolveDisc && lens.DepthTaps == 12 && lens.Intensity == configured.Intensity,
            "Cabin lost stellar disc or depth");
        Check(view.Update(Mode.Map, ship, null, null) && !view.InCabin, "Map transition");
        Check(view.Update(Mode.Flight, ship, null, null) && view.DropClearance == 0, "Exterior precipitation");
        lens = configured;
        view.FilterLens(ref lens);
        Check(lens.GhostCount == 8 && lens.Spikes && lens.Streak && lens.Halo && lens.Rays, "Exterior lens");
        Check(view.Update(Mode.Flight, new object(), null, null), "Vessel switch");
        Console.WriteLine("PASS IVA, internal views, window changes, flight camera ownership and lens isolation");
    }
}
