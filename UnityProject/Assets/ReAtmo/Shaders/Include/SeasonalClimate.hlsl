#ifndef REATMO_SEASONAL_CLIMATE
#define REATMO_SEASONAL_CLIMATE

// Keep in step with SeasonalClimate.cs. The daily mean of positive
// solar elevation is the integral of max(0,a+b*cos(hour angle)).
// Both inputs are sines in the planet's own rotating frame.
float SeasonalKelvin(float sineLatitude, float sineDeclination)
{
    float y=clamp(sineLatitude,-1,1);
    float d=clamp(sineDeclination,-1,1);
    float a=y*d;
    float c=sqrt(saturate(1-y*y));
    float b=c*sqrt(saturate(1-d*d));
    float sunset=acos(clamp(-a/max(1e-6,b),-1,1));
    float mean=(a*sunset+sqrt(max(0,b*b-a*a)))*0.31830988618;
    // The equinoctial curve already contains the latitude gradient.
    // Only add the seasonal anomaly, including polar night and day.
    return 292-38*y*y+46*(mean-c*0.31830988618)+7*a;
}

float SeasonalFreeze(float kelvin)
{
    return saturate((275-kelvin)/6);
}
#endif
