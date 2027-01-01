# Cloud families

The native Earth, Kerbin and Laythe weather system models the [ten cloud genera](https://cloudatlas.wmo.int/en/principles-of-cloud-classification-genera.html) and two polar cloud phenomena. This guide covers the visual families. Individual species, varieties and accessory clouds are outside the scope of this list.

## Where to look

Use the native weather atlas and volumetric clouds in a flight or surface view. The map controls where there is moisture. Development and a broad inversion field control the shape and altitude of the lower deck. Neighbouring regimes blend continuously. A given column can be clear. The upper ice field has separate motion and filtering. A tropical cyclone can suppress that overlay while its own towers rise through the middle levels.

| Family | Look for | Model control |
| --- | --- | --- |
| Stratus | A shallow blanket with a low, even base | Weak vertical growth and a low inversion |
| Stratocumulus | Broad rolls with shared bases and gaps | Moderate growth below a low inversion |
| Nimbostratus | A deep continuous rain sheet | High moisture with weak convection |
| Altostratus | A smoother elevated sheet with clear air underneath | Weak growth below a raised inversion |
| Altocumulus | Smaller broken rows with a higher base | Moderate growth below a raised inversion |
| Cumulus | Detached clouds with flatter bases and rounded rising heads | Local updrafts with room to grow |
| Cumulonimbus | A tall connected core with an upper spreading canopy | Strong, moist convection |
| Cirrus | Thin, wind-stretched fibres | Sparse upper ice |
| Cirrocumulus | Small clustered ripples | Cellular upper ice |
| Cirrostratus | A translucent, lightly textured veil | Broad ice cover |
| [Nacreous](https://cloudatlas.wmo.int/en/nacreous-clouds.html) | Pearly coloured bands toward the low Sun | High-latitude winter twilight |
| [Noctilucent](https://cloudatlas.wmo.int/en/noctilucent-clouds.html) | Silver-blue wave trains against a darkening sky | High-latitude summer twilight |

Polar clouds are thin scattering shells. On Earth at its reference radius they sit at 23 and 83 km respectively. ReAtmo scales their altitudes with the body radius and caps them inside shorter atmospheres. Latitude is evaluated at the cloud intersection, so an observer can see a bank closer to the pole. The upper air must still be lit while the observer is near twilight. The weather year supplies a seasonal proxy. This model does not simulate polar ice chemistry.

## Authoring

Leave `form` unset for the native seasonal mix. On a custom volumetric layer use a genus name such as `form = altocumulus` or `form = cirrostratus` at layer level to supply a fixed profile. Names are case-insensitive. Choose a suitable base altitude, thickness and coverage for that layer. The three cirrus-family names select ice. Polar clouds are automatic and require the native atlas, a ready coverage map, and a blended weather profile.

## Sampling controls

Under Volumetric clouds, each control has its own reset button. The percentages control sampling effort relative to the current quality budget. They do not scale the image dimensions. A value of 100 disables that reduction. Full captures bypass all three.

| Setting | Default | Behaviour |
| --- | --- | --- |
| Peripheral quality | 80% | Gradually reduces the view-ray budget outside the central cone. Protects thin layers and keeps the orbital budget floor. |
| Full quality half-angle | 24 degrees | Measured from the optical axis using the current camera projection. Zooming in with ReCam can bring the entire image inside this cone. |
| Obscured cloud quality | 55% | Increases the distance between samples when little light is transmitted or the far shell is obscured. The planetary surface still clips hidden geometry. |
| In-cloud quality | 75% | Increases spacing after a nearby cloud has built up optical depth. Clear air inside a layer and the first visible edge retain their sampling. |

The foreground and interior spacing adjustments use the stronger reduction. They preserve the integration distance for each sample and avoid coarsening nearby lamp intervals and wake refinements. The central cone only protects against the peripheral reduction. Other GPU budgets, temporal sampling and resolution settings remain independent. The primary cloud march runs over the viewport. Global coverage and shadow data can still affect visible rays from outside it.

## Checking the renderer

- `Tools/CloudAltitudeTest` checks named inputs, cloud heights and seasonal parameters.
- `python Tools/VesselShadowTest/verify.py` runs the cloud shader tests alongside the shadow tests on Windows with NumPy and Direct3D 11 WARP. Controlled air columns and reduced periodic noise textures check the visible and sunlight density paths, automatic layer selection, ice filtering, twilight, hemisphere and foreground occlusion.
- For visual review, compare the same weather from below, at cloud base and above the deck. For polar ice, follow the Sun through twilight, repeat in the opposite hemisphere half a weather year later, and check that nearby mountains and the aircraft block the light. Software probes cannot establish in-game frame times or final appearance.
