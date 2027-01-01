using System;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine;

namespace ReAtmo
{
    static class BoosterTest
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        static ModuleEngines Motor(Vessel vessel, string fuel)
        {
            var part = new Part { vessel = vessel };
            vessel.parts.Add(part);
            var motor = new ModuleEngines { part = part };
            part.Modules.Add(motor);
            motor.propellants.Add(new ModuleEngines.Fuel { name = fuel });
            return motor;
        }

        static void CheckMask(EngineWind engines, Part part, Part liquid, ulong ports)
        {
            var mask = new BoosterSmokeMask();
            var smoke = new ParticleSystem { name = "fx_smokeTrail_large(Clone)" };
            var flame = new ParticleSystem { name = "fx_exhaustFlame_yellow" };
            var hidden = new ParticleSystem { name = "fx_smokeTrail_medium (Keep Pos)" };
            var other = new ParticleSystem { name = smoke.name };
            hidden.renderer.forceRenderingOff = true;
            part.fxGroups.Add(new FXGroup { fxEmittersNewSystem = { smoke, flame, hidden } });
            liquid.fxGroups.Add(new FXGroup { fxEmittersNewSystem = { other } });
            var prefab = new PrefabMultiParticleFX { hostPart = part };
            var plume = new ModelMultiShurikenPersistFX { hostPart = part, instanceName = "Solid-Lower-smoke" };
            var slag = new ModelMultiShurikenPersistFX { hostPart = part, instanceName = "Solid-Lower-slag" };
            part.Effects.AddRange(new EffectBehaviour[] { prefab, plume, slag });
            for (int i = 0; i < 2; i++)
            {
                mask.Apply(engines, ports);
                Check(smoke.renderer.forceRenderingOff && prefab.Renderer.forceRenderingOff &&
                    plume.Renderer.forceRenderingOff, "Duplicate smoke still visible");
                Check(!flame.renderer.forceRenderingOff && !slag.Renderer.forceRenderingOff &&
                    !other.renderer.forceRenderingOff, "Unrelated effect was hidden");
                mask.Restore(i == 1);
                Check(!smoke.renderer.forceRenderingOff && !prefab.Renderer.forceRenderingOff &&
                    !plume.Renderer.forceRenderingOff && hidden.renderer.forceRenderingOff, "Restoration");
            }
            Check(part.Scans == 1 && liquid.Scans == 0, "Unexpected rescan");
            mask.Apply(engines, 0);
            Check(!smoke.renderer.forceRenderingOff, "No volume");
            // A shared part cannot safely distinguish an uncovered engine's smoke.
            var samePart = new ModuleEngines { part = part };
            samePart.propellants.Add(new ModuleEngines.Fuel { name = "LiquidFuel" });
            samePart.thrustTransforms[0].position = part.vessel.ReferenceTransform.position;
            part.Modules.Add(samePart);
            engines.Clear();
            engines.Update(part.vessel, false);
            mask.Apply(engines, ports);
            Check(!smoke.renderer.forceRenderingOff, "Mixed part");
            mask.Restore(true);
            part.Modules.Remove(samePart);
            engines.Clear();
            engines.Update(part.vessel, false);
            Console.WriteLine("PASS stock, prefab, persistent smoke, flame, slag, other motor and camera restore");
        }

        static int Main()
        {
            try { Run(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        static void Run()
        {
            var craft = new Vessel();
            var liquid = Motor(craft, "LiquidFuel");
            var motor = Motor(craft, "SolidFuel");
            var nozzle = motor.thrustTransforms[0];
            var engines = new EngineWind();
            var history = new FlightTrailHistory();
            var view = new PlanetView { FlightTrails = new TrailSegments() };
            var buffer = view.FlightTrails;
            var rotation = new QuaternionD(0, 0, 0, 1);
            double epoch = 1200.75;
            void Fill(bool smoke = true) => history.Fill(view, craft.mainBody, craft.GetWorldPos3D(),
                rotation, smoke, false, engines);
            float maxGap = 0;
            // One 20 ms physics tick, six ticks per stored smoke sample.
            for (int i = 0; i <= 800; i++)
            {
                Time.frameCount = i;
                view.Time = epoch + i * .02;
                nozzle.position = craft.ReferenceTransform.position = new Vector3(0, 16000 + i * 21, 0);
                liquid.thrustTransforms[0].position = nozzle.position + Vector3.right * 5;
                if (i == 31) liquid.finalThrust = 0; // compact the port table between samples
                engines.Update(craft, false);
                if (history.NeedsSample(craft, view.Time, engines))
                    history.Record(craft, engines, rotation, Vector3.zero, .8f, view.Time, true, false);
                Fill();
                if (i == 0) continue;
                Check(buffer.Count > 0 && buffer.Count <= 24, "Segment budget");
                Check(buffer.BoosterPorts == (i < 31 ? 2UL : 1UL), "Live port association");
                Vector3 tip = buffer.Start[buffer.Count - 1];
                float gap = (tip * 1000 - Vector3.down * 14).magnitude;
                maxGap = Mathf.Max(maxGap, gap);
                Check(gap < .05f, "Gap at tick " + i + " = " + gap);
                for (int k = buffer.Count - 1; k > 0; k--)
                    Check(buffer.End[k].Equals(buffer.Start[k-1]), "Position or width discontinuity");
                if (i == 12) CheckMask(engines, motor.part, liquid.part, buffer.BoosterPorts);
            }
            Console.WriteLine("PASS 800 ticks at 1050 m/s, maximum live endpoint error " + maxGap + " m");
            Fill(false);
            Check(buffer.Count == 0 && buffer.BoosterPorts == 0, "Disabled smoke");
            view.Surface = Vector4.one;
            view.OceanOrigin = new Vector4(0, 0, -20, 1);
            Fill();
            Check(buffer.Count == 0 && buffer.BoosterPorts == 0, "Submerged camera");
            view.OceanOrigin = Vector4.zero;
            view.Time += .4;
            Fill();
            Check(buffer.Count > 0 && buffer.BoosterPorts == 0, "Stale nozzle");
            view.Time -= .4;
            nozzle.position += Vector3.up * 4000;
            Fill();
            Check(buffer.BoosterPorts == 0, "Teleport");
            nozzle.position = craft.ReferenceTransform.position;
            motor.finalThrust = 0;
            engines.Update(craft, false);
            Fill();
            Check(buffer.Count > 0 && buffer.BoosterPorts == 0, "Shutdown");
            // A single missed physics tick must survive an immediate restart.
            view.Time += .02;
            history.NeedsSample(craft, view.Time, engines);
            motor.finalThrust = 12000;
            engines.Update(craft, false);
            view.Time += .02;
            history.NeedsSample(craft, view.Time, engines);
            Fill();
            Check(buffer.BoosterPorts == 0, "Bridged interrupted exhaust");
            motor.part.vessel = new Vessel();
            engines.Update(craft, false);
            Fill();
            Check(buffer.Count > 0 && buffer.BoosterPorts == 0, "Detached booster");
            history.NeedsSample(craft, epoch, engines);
            view.Time = epoch;
            Fill();
            Check(buffer.Count == 0 && buffer.BoosterPorts == 0, "Rewind");
            Console.WriteLine("PASS switch, water, timeout, teleport, shutdown, staging and rewind");
        }
    }
}
