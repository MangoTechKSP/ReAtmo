using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Cheap temperature and moisture budget for the surface layer. Vapour
    // stays invisible until mixing raises the relative humidity to saturation.
    public static class BoundaryAir
    {
        public static float Saturation(float kelvin)
        {
            float celsius=Mathf.Clamp(kelvin-273.15f,-70,70);
            return 0.6108f*Mathf.Exp(17.27f*celsius/(237.3f+celsius));
        }

        // Radiative ground cooling raises near-ground RH even without rain.
        // An opaque deck or turbulent mixing suppresses the inversion.
        public static float RadiationFog(float kelvin,float wind,float cloud,float sunElevation,float land,float moisture)
        {
            float calm = 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(1,6,wind));
            float night = 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(-0.16f,0.10f,sunElevation));
            float cooling = 8*calm*night*land*(1-cloud);
            float rh = Mathf.Min(1,0.66f+0.27f*cloud+0.24f*moisture);
            float saturation = rh*Saturation(kelvin)/Saturation(kelvin-cooling);
            return night*land*calm*Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.97f,1.14f,saturation));
        }

        public static Vector4 Climate(float airKelvin,float seaKelvin,float wind,float cloud,float land,
            float sunlight,float vapour,float particles,out float evaporation)
        {
            float relativeHumidity=Mathf.Lerp(0.46f,0.98f,Mathf.Clamp01(cloud));
            float pressure=relativeHumidity*Saturation(airKelvin);
            evaporation=(1-land)*Mathf.Max(0,Saturation(seaKelvin)-pressure)*(wind+0.6f)*0.068f;
            float surfaceHeat=land*Mathf.Max(0,airKelvin-259)*sunlight*(1-0.78f*cloud)/(1+wind*0.085f);
            float coolAir=Mathf.Max(0,seaKelvin-airKelvin);
            float fog=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.79f,1.16f,
                relativeHumidity+(vapour*(1.6f+coolAir*0.58f))/(0.3f+Saturation(airKelvin))));
            float dryHaze=particles*(0.22f+relativeHumidity*relativeHumidity*0.88f);
            return new Vector4(surfaceHeat, fog, dryHaze, relativeHumidity);
        }
    }
}
