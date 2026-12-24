using System;
using System.Reflection;
using ReAtmo.RenderCore;
using UnityEngine;

// Offline Mono harness. Compile this file with WindField.cs and EarthWeather.cs,
// referencing UnityEngine.CoreModule.dll. No Unity player or graphics device.
namespace ReAtmo
{
    // AngleAxis normally calls the native engine. Count requests and return a
    // deterministic unit quaternion so the rest of the production path runs.
    static class Quaternion
    {
        internal static int Calls;
        public static UnityEngine.Quaternion AngleAxis(float degrees, Vector3 axis)
        {
            Calls++;
            double radians = degrees * Math.PI / 360;
            Vector3 v = axis * (float)Math.Sin(radians);
            return new UnityEngine.Quaternion(v.x, v.y, v.z, (float)Math.Cos(radians));
        }
    }

    static class WeatherCacheTest
    {
        static void Main()
        {
            var rotation = WindField.Rotation(10, 604600, 8);
            for (int i = 0; i < 100; i++)
                if (!rotation.Equals(WindField.Rotation(10, 604600, 8))) throw new Exception("Drift while paused");
            if (Quaternion.Calls != 2) throw new Exception("Repeated camera work");
            WindField.Enabled = false;
            if (!WindField.Rotation(10, 604600, 8).Equals(Matrix4x4.identity)) throw new Exception("Disabled wind");
            WindField.Enabled = true;
            if (!rotation.Equals(WindField.Rotation(10, 604600, 8)) ||
                rotation.Equals(WindField.Rotation(10, 604600, -8)) ||
                rotation.Equals(WindField.Rotation(10, 1209200, 8)) ||
                rotation.Equals(WindField.Rotation(11, 604600, 8))) throw new Exception("Stale rotation");

            var field = typeof(EarthWeather).GetField("wind", BindingFlags.NonPublic | BindingFlags.Static);
            double step = EarthWeather.Year / 1460;
            int cells = 0;
            foreach (int index in new[] { -1, 0, 1, 1, 2, 1, 0, -1, 715, 716, 715, 1459, 1460, 1459 })
            {
                double time = (index + 0.25) * step;
                var velocity = EarthWeather.Sample(new Vector3(1, 0.5f, -0.5f), time);
                var warm = (Vector4[])field.GetValue(null);
                EarthWeather.Release();
                var fresh = EarthWeather.Sample(new Vector3(1, 0.5f, -0.5f), time);
                var cold = (Vector4[])field.GetValue(null);
                if (!velocity.Equals(fresh)) throw new Exception("Changed wind velocity");
                for (int i = 0; i < cold.Length; i++)
                    if (!warm[i].Equals(cold[i])) throw new Exception("Changed wind pair " + index + "/" + i);
                cells += cold.Length;
            }
            Console.WriteLine("Camera reuse and {0} packed forecast cells passed", cells);
        }
    }
}
