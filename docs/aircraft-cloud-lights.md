# Aircraft lights in volumetric clouds

**Receiver implemented in ReAtmo 1.5.20.** Older releases have no aircraft cloud light bridge. The aircraft mod must submit its emitters. Bind only if the exact public static method exists. Absence is normal. Keep the aircraft's own Unity lights, lens materials and flash timing unchanged.

## Optional binding

Resolve assembly `ReAtmo`, type `ReAtmo.CloudLightApi`, method `SubmitV1`. All vector, colour and transform types are from UnityEngine. Cache a matching delegate when the flight scene starts. Avoid per-frame reflection, boxed arguments and scene-wide light searches.

```csharp
public static bool SubmitV1(Transform anchor, int slot,
    Vector3 localPosition, Vector3 localForward, Color linearColor,
    float intensity, float rangeMetres, float fullConeDegrees);
```

- Only the active, loaded, unpacked vessel submits. Call on the Unity main thread in LateUpdate after positioning lights and advancing flash timing, before the first flight camera cull. Submit each enabled emitter once per Unity frame, including while its state is unchanged. Do not submit per camera, physics step or cloud layer.
- The pair (anchor instance, slot) identifies one emitter. Repeating it in the same frame replaces its sample. Use stable nonnegative slots for several lenses on one transform. A zero intensity cancels the current sample. No submissions survive a frame, scene or vessel change. Ignore destroyed anchors. A true result means queued, with visibility and the render budget still to be evaluated. On false, skip the sample without retrying this frame.
- Use a local flight-space transform under a Part belonging to the active vessel. Position is a point in the anchor's local coordinates. Forward is the outgoing beam direction in that same frame. ReAtmo resolves TransformPoint and normalized TransformDirection at render time, subtracts the local camera position in metres, then multiplies by 0.001 for the camera-relative kilometre ray. This follows floating-origin corrections and wing flex. Never supply scaled-space, IVA, geographic or planet-centred coordinates.
- A zero cone angle denotes an omnidirectional point and ignores forward. A spot uses a nonzero direction and the full outer angle in degrees, strictly between 0 and 180. Range is a positive world-space cutoff in metres. Pass finite inputs and nonnegative RGB. Use linear RGB with alpha ignored. Convert an sRGB swatch once. Intensity is a separate nonnegative relative multiplier using the aircraft light's numeric setting, with 1 as the reference. It is not calibrated in lumens. Do not multiply colour by intensity again or bake in exposure.

## ReVehicles examples and limits

| Source | Anchor and local pose | Intensity | Range | Full angle |
| --- | --- | ---: | ---: | ---: |
| Landing, each side | Enabled light transform, zero, forward | 4.5 | 122 m | 24 deg |
| Taxi | Enabled nose light transform, zero, forward | 3.2 | 54 m | 41 deg |
| White strobe, each side | Wing or lens transform, actual lens point, zero direction | 3.1 during pulse | 40 m | 0 deg |

Read the live Unity spot values in preference to the examples. The strobe is an emissive lens in the inspected ReVehicles build. Its range and cloud intensity are starting values for visual tuning. Use the existing pulse state, including both flashes. Do not create a second Unity light or stretch the pulse.

The queue accepts six different emitters per frame. Each local view selects up to four lights, or two below a 70% GPU work budget. Point lights take priority for short flashes. Within each group the receiver favours the largest apparent range. Equal ranks retain submission order. A culled light can still return true from SubmitV1.

## Rendering and cost

The receiver in `Source/ReAtmo/Clouds/CloudLightApi.cs` resolves each pose at draw time. It checks deck height and camera side planes before sending a bounded set of vectors to the volume pass. The range spans for the selected lights limit work inside the cloud march. There is no scene scan, additional render target or per-light shadow map.

`UnityProject/Assets/ReAtmo/Shaders/Clouds/VolumeClouds.shader` clips each occupied march interval against the range sphere, forward half-space and cone. Five quadrature samples integrate the illuminated portion with a soft angular edge and smooth range cutoff. The volume pass supplies visible cloud density, extinction, foreground depth and near/far ownership. Opaque geometry occludes the camera ray. The lamp-to-cloud path does not trace separate object shadows.

The history buffers store combined radiance. While a light can reach the visible deck and on the first frame after removal, the affected history view refreshes all its tiles. This prevents delayed pulses and can cost more in native interleaved mode. With no applicable submissions, normal history reuse resumes. The bridge does not affect flat cloud proxies, scaled space, map views or lens flares.

## Verification

Run `python Tools/VesselShadowTest/verify.py` on Windows with NumPy for D3D11 WARP tests of the production shader helper. The test compares point lights and both cone orientations against a dense CPU reference. Flight validation still needs a producer build. Check both pulses from inside and outside a cloud, switch vessels, toggle map view and check a runway below the cloud base. Compare native interleave and reduced-resolution history, including the first dark frame.
