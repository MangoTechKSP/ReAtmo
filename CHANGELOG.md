# Changelog

## 1.5.24

- Keep solid booster smoke connected to the moving nozzle between samples at high speed. Break the live segment on shutdown or staging and let the old trail drift away.
- Blend adjoining smoke segments without double-bright caps, including behind clouds. Keep clear-sky depth comparisons finite.
- Hide recognized duplicate stock and SmokeScreen smoke particles only while the local camera draws replacement smoke. Restore them after the camera pass. Leave flame, slag, mixed-engine parts and external trail providers alone.

## 1.5.23

- Shape cirrocumulus into short, bending rows of broken cloudlets with wispy edges. Give elevated altocumulus separate, broader ripples that fade with distance. Preserve the six depth samples through nearby ice.
- Skip detail reads outside the liquid cloud profile, inside saturated rain and at distances where the filtered mean takes over. Avoid sampling the ice shadow atlas and searching for cyclones where there is no high bank.
- Reuse the cloud shaft map for up to three more frames with compatible reduced-resolution history. Refresh on camera cuts, significant travel, changes in sunlight or weather, and full-quality captures. No resolution or detail defaults have changed.

## 1.5.22

- Fix flicker and intermittent holes in thin clouds when cloud resolution scaling is active. Keep the sampling pattern stable across frames and history resets. Temporal anti-aliasing still blends compatible samples.
- Align depth sampling with the actual cloud buffer dimensions at fractional divisors and odd viewport sizes. Test each neighboring cloud sample against nearby solid surfaces so a ridge or vessel cannot make a whole patch switch on and off.
- Keep the flight quality settings in effect during lighting changes and reserve the full-quality override for screenshots. The default divisor and cloud detail settings are unchanged.

## 1.5.21

- Guard nearby opaque geometry against the planet limb in high flight and orbit. Atmosphere, shell clouds, volume compositing and aurora also test the camera's live depth attachment when the sampled depth texture misses a solid surface. Mouse highlights are unchanged.
- Add separate peripheral, obscured and in-cloud quality controls plus an adjustable full-quality half-angle. The sampling budget follows the camera projection, including ReCam zoom. Set all three percentages to 100 to disable these reductions. Full captures retain the original budget.
- Allow stable midlatitude Earth fronts to form rain sheets without forcing strong vertical development. Keep the tropical belt and cyclone overrides.

- Give the native Earth, Kerbin and Laythe weather system distinct low sheets, rolls, rain layers, elevated sheets and cells, detached cumulus and deep storm towers. Use the same lower-cloud profiles for viewing and sunlight.
- Separate the cirrostratus veil from cirrus filaments and cirrocumulus patches. Keep distant ice detail filtered and preserve cyclone suppression of the separate ice layer.
- Add winter nacreous bands and summer noctilucent ripples at high latitudes. Both respond to twilight, sunlight at the cloud and foreground occlusion.
- Recognize all ten cloud genus names on custom volumetric layers, including cumulus. Keep authored ice profiles on the ice path.
- Add offline profile, season, noise and occlusion tests. See the [cloud guide](https://github.com/MangoTechKSP/ReAtmo/blob/1.5.21/docs/cloud-families.md) for viewing conditions and configuration.

## 1.5.20

- Add the optional ReAtmo.CloudLightApi.SubmitV1 receiver for landing lights, taxi beams and strobes from the active vessel. Aircraft mods must supply their light poses and pulse timing.
- Integrate soft-edged cones and point lights only in visible volumetric cloud samples. Clip short beams to their actual lit distance and retain foreground occlusion. Clear skies and flat map clouds receive no glow.
- Accept six submissions per frame and shade up to four sources per view, or two below a 70% GPU budget. Refresh cloud history while lights can reach a visible deck and once on removal to prevent stale flashes. This can increase native interleaved rendering cost in cloud.

## 1.5.19

- Enhance small sunlit gaps beneath nearby ReCivil trees using Unity's existing screen-space sun shadows and the depth of the visible surface. Overlapping crowns do not stack brightness. No duplicate tree geometry is drawn.
- Limit the effect to the current ReCivil specimen batch (up to three trees). Skip off-screen shadow volumes, maps, interiors, distant flight and unavailable shadow masks. Disable ReCivil dappled sunlight in Atmosphere to keep native shading only.
- Resolve tank frost and ice on the opaque camera target before clouds and haze. Match frost to the exact visible surface, preserve destination alpha and skip cutouts, detached parts and shadow-only meshes.
- Check each material slot for reentry and aircraft cloud shadows so a glass first slot cannot hide an opaque hull. Drop incomplete camera commands on render errors and restore the water layer after repeated requests.

## 1.5.18

- Project sunlight through the windows in ReVehicles Explore cabin. Window frames, moving shades, seats and the airframe shape the light on nearby surfaces as the aircraft turns.
- Add subtle light shafts between the window and the first obstruction. Cabin sunlight and shafts have separate controls in all ten UI languages. Both default to on and leave stock IVA and instrument cameras alone.
- Group vessel shadow checks by renderer, skip off-screen receivers and retain off-screen casters. Stop detached parts from casting stale shadows after staging and keep shadow-only geometry out of the visible pass.
- Reuse renderer lists during model scans and limit the cabin map to the area around the viewer. A lower GPU budget selects a smaller map.

## 1.5.17

- Resolve vessel self-shadows on the original opaque flight camera surface before cloud and atmosphere compositing. Isolate the light-space map in a separate command buffer so it cannot replace the scene depth target.
- Keep transparent, cutout, blended and non-depth-writing slots out of the solid shadow pass. Preserve the source render queue when adding reflection support to windows and panels.
- Clear queued draws when a camera hook is disabled. Keep the vessel passes off cockpit, far, map and instrument views.

## 1.5.16

- Give each Earth cyclone an independent outer cloud size and a radius of maximum wind between 22 and 78 km at maturity. The eyewall contracts as the storm develops. Reloads and time warp preserve the same system.
- Vary steering along each track, including southeastward tracks across the South Pacific. Keep genesis and peak centres over water in the synthetic 97-storm year using Natural Earth 1:50m coastlines.
- Weaken surface winds over land and allow slower recovery over water. Precomputed crossings avoid terrain reads in flight.
- Check counterclockwise northern circulation, clockwise southern circulation and inward surface winds at every peak. These are synthetic tracks, not live forecasts.

## 1.5.15

- Add vessel self-shadows in external flight views. Wings, stabilizers and other solid parts cast onto the same vessel as its orientation changes, including surfaces within a single mesh.
- Fit a temporary sun-facing depth map to the active craft. Filter its edges and fade the effect on distant craft, grazing surfaces and at sunset. Retain ambient fill and reduce extra shading when stock shadows are enabled.
- Skip interiors, map view, EVA, transparent effects and off-screen craft. This pass leaves global shadow quality, terrain lighting and part materials alone.
- Add the default-on Vessel self-shadows switch under Atmosphere in all ten supported languages.

## 1.5.14

- Restore fine contrast in native liquid clouds with a bounded filter during map generation. Keep thin edges, distant mips and imported maps free of extra sharpening.
- Blend adjacent Earth weather samples continuously across frames. At a normal forecast change only the next sample needs drawing and the renderer retains its frame history. The paired cache adds about 53 MiB with a 4096 global map and a 2048 local page on RG16-capable hardware.
- Move the high-detail region with the observer, align overlapping pages through five mip levels and soften the exit to orbital coverage. The 64K setting describes local sample spacing over a 16K source atlas.
- Balance the two ends of each native atlas row before generating mips, preserving total cloud coverage. Match both sides of octahedral map folds and all four polar corners in volume, shell and shadow sampling.

## 1.5.13

- Keep the sky, clouds and stellar disc in the flight view through cockpit windows. Exclude instrument camera copies from the flight rendering stack.
- Refresh cloud history on seat, window, vessel and view changes without reallocating the cloud buffers. Reset precipitation motion on cuts.
- In IVA and internal views, fade precipitation in from 1.5 to 2.6 metres ahead of the eye. Suppress exterior lens deposits, diffraction, ghosts and sensor streaks while preserving world weather and stellar occlusion.
- Reject invisible rain and snow quads before streak projection. Skip exterior flare work inside the cabin.

## 1.5.12

- Vary eye shape with storm rotation, age and storm-specific asymmetry. Break up the outer rainbands while keeping the circulation and storm track intact.
- Add broken low clouds over land and sea beneath the eyewall and spiral rainbands. Include them in sunlight, terrain shadows and flare occlusion while leaving openings in the eye.
- Grow the low cloud deck into bright convective towers instead of layering a second sheet of cirrus on mature cyclones. Fade out the associated ice shadows and reflections. Keep ordinary cloud shadows below the tower tops.
- Reduce purple fringing along long atmospheric paths on Earth, Kerbin and Laythe. Apply the correction after solar tinting and account for transmitted light.

## 1.5.11

- Replace broad Martian cloud banks with a thin, patchy ice veil. Reduce blue scattering on Jupiter and Saturn, preserve the cooler methane hues of Uranus and Neptune, and tune cloud decks and haze on Venus, Titan, Triton, Pluto, Duna, Eve and Jool.
- Use installed cloud or colour maps for the four Solar System giants and automatic gas giants. Skip the cloud shell and its shadow if no suitable chart is available. Mirage handles shape independently of cloud selection. Keep the green band treatment specific to Jool in the built-in profiles.
- Add drizzle, wet snow, graupel and hail to local precipitation. Strong winds drive rain and snow squalls. Dry air can leave visible fallstreaks that evaporate before reaching the ground.
- Add shallow layers of blowing snow, dust, sea smoke and windblown spray. Overview reports the dominant local weather when data is available. Additional weather events can be switched off separately.
- Add per-setting reset buttons to Features, Overview, Profiles, the wind tunnel and F7 entry effects. Reset quality restores only the options controlled by quality presets.
- Add a persistent interface language selector with ten built-in languages and a Follow KSP option. Translate reset controls, weather reports and new preferences.
- Cache shader property IDs, reuse airless-body parameters and avoid repeated text formatting in settings. Existing rendering budgets, cloud resolution and sample counts are unchanged.

## 1.5.10

- Give Earth, Kerbin and Laythe a softer twilight gradient from blue overhead through neutral haze to a pale gold horizon. Correct violet bands in the scattered light while preserving luminance, including in sky reflections and at the orbital limb.
- Give growing cumulus clouds leaning heads, deeper gaps between towers and finer wisps along their edges. Sunlight samples follow the same large shapes.
- Bring out clusters of convective cells from orbit. Fade fine detail with the projected sample size and skip fine noise lookups outside the visible fringe.

## 1.5.9

- Simulate subsonic flight on a three-dimensional D3Q19 airflow grid. Resolve crosswinds, lateral deflection and wakes around exposed parts on a background CPU worker. The wind tunnel retains its separate 2D preview.
- Accept decimal cloud resolution divisors from 1 to 4. Keep existing presets and apply depth-aware reconstruction at fractional scales.
- Skip the volumetric cloud pass when every view ray points away from all decks, including storm tops. Reuse flight buffers through stalls and transonic transitions.
- Tune limb haze and weather for all 15 built-in atmospheric bodies, add Pluto haze and give stock and Sol/RSS worlds individual reflected-light colours.
- Extend wet-ground sky and cloud reflections to 900 m while keeping local depth tracing within 300 m.

## 1.5.8

- Give mature tropical cyclones a round eye with low cloud fragments and a thick eyewall that opens outward with height. Towers reach 10–20 km on full-size Earth, with the highest tops confined to strong updrafts.
- Extend the cloud shield and align spiral rainbands with the cyclone wind field. Upper ice follows the outward flow. Both hemispheres use the same track geometry as the wind model.
- Schedule 20 northwest Pacific typhoons per Earth orbit and increase tropical systems in other basins from 63 to 77. The Overview now lists active centres, winds and the next typhoon peak in all ten UI languages.
- Reduce lightning in local rain and distant cloud decks. Separate land, marine and mature cyclone flash rates and add quiet intervals to distant cells.

## 1.5.7

- Reduce fine stripes along distant low cloud edges on Earth and Kerbin, especially when flying level and panning across the horizon. Nearby rays now share a consistent sampling pattern.
- Skip the remainder of a cloud ray once atmospheric extinction has reduced its contribution to zero. Existing quality settings and screenshot controls are unchanged.

## 1.5.6

- Enable super screenshots by default while respecting saved preferences. The screenshot setting and the F7 reentry panel support all ten built-in UI languages.
- Shape native low clouds around clusters of rising thermals with a common base, rounded tops and translucent, finely textured edges. The clusters travel with the wind.
- Preserve nearby clouds when looking across the horizon. Distant rain and snow are now obscured by clouds in front of them.
- Lift daylight midtones on Earth and Kerbin when viewed from orbit in HDR flight, with a gradual falloff towards the limb and the night side.

## 1.5.5

- Gently roll off the brightest cloud highlights by up to 3%, preserving hue and lower tones.
- Move the vapour above the wings aft five times faster, preserving the aircraft response and the speed of wingtip and engine trails.
- Illuminate night clouds from Mirage city lights and loaded ReCity districts. Light fades with cloud height, sunlight and cloud self-shielding.
- Add optional high-quality stock screenshots (F1 by default). A single frame uses full-resolution cloud sampling and 64 atmosphere steps, then normal settings resume.
- Stabilize sparse cloud sampling and reduce the cost of solar shafts in economy mode.
- Add optional cloud cost limits, live sampling information and direct numeric input for cloud and atmosphere sampling.
- Add opt-in native-resolution interleaving for single cloud layers, depth-aware history reprojection and a short-lived solar map cache.
- Separate ground snow cover from fine surface texture. Keep exposed rock and slope lighting visible, with sharper thaw margins and less distant grain.

## 1.5.4

- Restore visible atmospheric scattering across the sunlit disc of Earth and Kerbin in HDR flight views from space. The transition follows the planet radius, including rescaled RSS installs.
- Balance cloud brightness separately from the air. Keep the map and main menu on their existing lighting paths.

## 1.5.3

- Require KSP Community Fixes in CKAN. Keep Parallax Continued optional and explicitly flag the EVE and Scatterer runtime conflicts.
- Break the high ice veil into drifting banks across roughly one twentieth of previously covered clear sky. Keep the brightness of individual tufts, add gentle crosswind bends and align the shadow and reflection masks.
- Speed up the formation and release of wing condensation. Two scales of airflow carry wisps aft during sustained turns. Wingtip trail lifetime is unchanged.

- Brighten dark terrain and water when looking down from high altitude on Earth in Sol or RSS. Use the solar angle at each surface hit, protect highlights and fade the correction out in orbit. Keep the map, menu and night side unchanged.

## 1.5.2

- Render nearby native ice clouds through a volume with wind shear and soft self-shadowing. Blend into a simpler view as individual wisps become too small to resolve.
- Separate shallow clouds from taller cumulus, let the ocean show through gaps between weaker updrafts and soften the blue shadows on the lower faces.
- Keep high ice clouds visible against the sea when liquid clouds are off. Use independent sky depth for reflections and attenuate direct sunlight once under clouds. Filter wave patterns at flight altitude.

## 1.5.1

- Shape low cumulus into clusters of rounded towers at aircraft altitude. Brighten sunlit faces and deepen the shadows between them.
- Move Earth's low clouds with the wind and blend successive air masses. The interval scales with planet radius and the pattern repeats each orbital year.
- Strengthen HDR atmospheric scattering and cloud brightness in map view and the tracking station. Brighten Mirage menu planets and skip cloud coronas, ice halos and glories on those backdrops.
- Skip engine lens flares in air-breathing mode. Keep rocket flares, jet exhaust, afterburners and contrails.
- Fit the plasma front to local depths on the windward mesh, with a fallback for missing geometry. Hold the wake at its initial width before it spreads and fades.
- Keep the simulated entry preview, camera diagnostics and debug translations in Debug builds only. F7 still opens flight settings and saved looks.

## 1.5.0

- Fit a luminous bow, wing glow and a gently widening plasma trail to the active craft. Vary the colour and brightness of the glow and sparks with temperature. Add an F7 preview, a speed threshold, layer controls, three starting looks and five named slots. Yield to Firefly or Emberwake.
- Smooth high ice brightness through the layer even with a liquid volume below it. Test the horizon at one-metre intervals through the centre of the ice.
- Break high ice decks into small rounded cloudlets with gaps between them. Broad patches follow gently curving waves and thin into feathered streaks. The high clouds now have brighter sunward edges and softer shading on the opposite side.
- Round out the tops of native low clouds, retain the larger billows at medium range and shade the bases in cooler tones.
- Bake a separate, reusable 64³ noise texture for high clouds so they retain their detail with volumetric clouds disabled.
- Give the upper layer a visible thickness when crossing it. Preserve its position above native volume clouds in overhead views. Filter cloud streets by viewing angle and resolution to reduce patterns during camera movement.
- Add shadows from the high ice field on lower clouds, stronger self-shading between cumulus tops and a soft projection of the nearby active vessel on the cloud deck.
- Add wing condensation and trailing tip vortices, with separate switches. Vary jet contrails by thrust, airspeed, temperature and humidity. Defer tip vortices to WingtipVortex when installed.
- Use the seasonal Sun angle in the rotating body frame for freezing, snowfall and melting. Keep local accumulation and orbital snow in sync.
- Show thin ice on small enclosed water bodies and drifting floes during the spring thaw on Kerbin and Earth. This effect uses a local terrain survey and leaves vessel physics unchanged.

## 1.4.2

- Add native 16,384 × 8,192 vector charts for Earth, Kerbin and Laythe. Earth's large-scale cloud distribution uses NASA Aqua/MODIS climatology. The stock worlds share an independently generated chart.
- Give clear skies an extensive, low-opacity ice layer with wave trains and isolated wisps. Its coverage is independent of rain and storm formation.
- Repeat cloud motion over the planet's orbital year and scale the decks with radius. Keep Earth's seasonal tropical cyclone tracks and delayed thunder.
- Vary nearby lightning frequency with liquid precipitation intensity. Allow stronger storms to flash more often and vary the timing of distant cloud illumination.

## 1.4.1

- Scan installed plugins at startup. Block competing Scatterer and EVE runtimes, warn about TUFX and overlapping effects, and show automatic handoffs in Overview. Yield flight loads to FAR without changing saved settings.
- Add optional solar refraction near the horizon, soften the violet atmospheric rim and correct off-axis stellar disc projection and depth sampling.
- Add optional brief hull arcs when entering an active aurora. Keep them off when an external aurora renderer is present.
- Refine stock and RSS orbital clouds with animated spherical detail. Reduce elongated liquid clouds and high-altitude sampling bands.
- Control distant ocean glint in gamma, linear and HDR rendering while retaining nearby reflections.
- Use air pressure, heating and ambient conditions for plasma onset without a fixed altitude gate. Correct double attenuation of pressure in the optional fluid aerodynamic model.
- Provide CKAN metadata with explicit conflicts and optional Parallax Continued and KSPCommunityFixes recommendations.

## 1.4.0

- Use flat clouds throughout map view and the tracking station. Keep altitude-based blending for flight cameras.
- Protect near-camera cloud detail across the horizon. Allow irregular liquid cloud tops to rise by at most 8% of layer depth or 300 m, whichever is smaller, within the clearance to the next deck.
- Use a horizontal engine flare that stays level as the vessel rolls. Preserve nozzle, cloud and terrain occlusion.
- Vary the visible bow opening with Mach number, hull geometry and dynamic pressure. Share the same front with the cloud response.

### 1.4.0 Beta

- Beta. Avoid sampling fine erosion inside solid billows. Use the local wind and the resolved or orbital coverage cutoff to reject empty intervals before sampling seven 3D noise taps.
- Bind vessel wake arrays once per camera march. Skip camera-only lighting, wake and horizon calculations for shadow, weather, shaft and lens work. Keep the existing resolution, light budget and integration steps.
- Add a density binding regression and an alternating Unity CPU benchmark to the cloud uniform tests.

## 1.3.94

- Lift and thin the part of each cloud layer that a slope intersects. Keep the original upper boundary, the open valley and higher cloud decks intact. Add a separate mountain-cloud toggle in ten languages.
- Use the same terrain mapping for view rays, self-shadow, ground shadows, light shafts and lens transmission. Reject solid ground before evaluating cloud density.

## 1.3.93

- Survey the central 10 km first when starting near mountains or switching bodies. Use those 64 measured heights for cloud clearance while the 30 km patch finishes, with the same total terrain query budget.

## 1.3.92

- Refresh terrain lighting and wind separately. Gusts no longer rebuild the solar horizon or re-upload unchanged basin fog, and sun motion preserves the existing cloud ascent signal.
- Add a Unity editor ditching sequence for Kerbin and Earth. Each camera view has a matching empty-water control.

## 1.3.91

- Keep near-camera water from overwriting the far camera through cleared depth. Skip the atmospheric march for submerged views.
- Preserve submerged wings behind rising crests, fading transmission at the edge of the receiver search to avoid a hard pop.

## 1.3.90

- Reuse the cloud drift rotation across cameras and share the common endpoint of adjacent Earth wind forecasts in both time directions, including the year boundary.

## 1.3.89

- Add optional powder avalanches on cold, snow-covered slopes during a low flight approach. Follow the slope under local gravity and drift the suspended powder with the wind using the existing trail renderer.

## 1.3.88

- Melt nearby snow, dry water films and loft steam at active engine impacts. Reuse the surface spray pass, sample moisture at the impact and retain up to eight body-fixed marks.
- Reject unused droplet vertices and fully hidden spray fragments before evaluating noise.

## 1.3.87

- Keep settled snow visible through orbital views with a body-fixed seasonal cover map. Match the precipitation field, preserve coastlines and clear stale cover on clock rewinds.
- Skip local storm chart updates and GPU readbacks at orbital heights. Reuse the same cover for both cameras and seed cold terrain on descent.

## 1.3.86

- Respect mountain relief along the view and cloud self-shadow rays. Use scaled terrain depth for the nearby main body when available, retaining the existing Mirage surface path and the sea-level fallback.
- Add optional windward cloud thickening using slopes from the existing terrain patch. Keep basin fog independent and avoid extra terrain queries.

## 1.3.85

- Illuminate storm clouds from orbit and below using cloud coverage, convection and optical depth. The same moving storm cells feed the volumetric layer and its distant shell, with local light diffusing from branched discharge channels.
- Add a localized cloud-lightning switch under weather and dynamic tests for quiet sheets, electrified convection, time reversal and both cloud representations. No extra render target, pass or weather readback.

## 1.3.84

- Keep full volumetric clouds through one local body radius above sea level, then blend to the matching shell by 1.5 radii. Flight and map cameras follow the same scale, including rescaled systems.
- Use wide orbital cloud distances where supported. Keep multiple samples across thin decks and resolve adjacent cloud columns against the curved horizon without four extra filter probes per orbital pixel.
- Add direct verification of packaged raster shaders with REATMO_TEST_BUNDLE and eight orbital reference views for Earth and Kerbin.

## 1.3.83

- Clip the detached plasma sheath and expanding wake against both flight cameras. Terrain, cockpit geometry and far vessels now occlude the correct segment, with split-column brightness compensation.
- Reject invisible plasma sweeps before preparing any draw commands. Extend the moving flight test with ten entry views and four culling checks.

## 1.3.82

- Keep far terrain and parts in the lens visibility test when the game splits local rendering across two cameras. Combine both depth layers per ray for stars, exhaust and exterior lamps.
- Share light selection across matching camera pairs and retain only a small visibility tile per light. Add a separate far-camera switch in all ten UI languages.

## 1.3.81

- Project non-spherical menu planets and Mirage gas giants onto the stellar disc. Use the same silhouette for eclipse brightness, depth probes and the resolved star.
- Integrate overlapping partial spheroid and moon transits without double dimming. Spherical eclipses keep their analytic path.

## 1.3.80

- Trace lens transmission from the transformed eye on oblate worlds and compare atmospheric entries in world kilometres. Stop at nearby lamps and exhaust sources.
- Reject cloud masks that cannot touch the stellar disc before recording any shadow draws, including conservative coverage for the edge of the source.

## 1.3.79

- Respect an explicit zero base altitude on volumetric cloud layers. Continue to use default heights for missing or invalid values and for ground-coincident flat-only layers.
- Apply the renderer's existing 50 m minimum volume thickness before computing the orbital cloud proxy, its weather scale and shadow height.

## 1.3.78

- Exclude deployed and reefed ModuleParachute canopies from reentry and bow shock fitting, including multiple canopies on one part. Keep the rigid housing in the fit.
- Skip periodic hull mesh scans during pause while retaining immediate updates on staging, craft or control-frame changes.

## 1.3.77

- Advance the shallow-water patch once per simulation time across near and far cameras. Rebind the sampled waterline as each eye moves without uploading another texture.
- Keep active swell, foam and short-lived ripples through paused map views. Drop stale wakes on a vessel or body change, a clock reversal, a large vessel jump or expiry.

## 1.3.76

- Keep the longitudinal wind tunnel from treating sideslip as headwind. Skip grid work in pure crossflow and preserve lateral velocity through local jet wash and rotation.
- Test 2,701 flow orientations, a locally supersonic station and all three tunnel resolutions.

## 1.3.75

- Generate wind-aligned cloud streets on closed latitude rings. Fade directional alignment at the poles to remove radial streaks, and keep the density continuous across the date line.
- Add a shader continuity test across five planet sizes and three weather phases, with a separate spatial variation control.

## 1.3.74

- Preserve long-lived ice behind shorter-lived segments and keep distant cameras from bridging dissipated sections. Discard abandoned trails on time reversal even after engine shutdown.
- Skip flight trail extraction for submerged cameras once the local water surface has been resolved.

## 1.3.73

- Give local cloud clearance its own switch in ten languages. Use the surveyed terrain for the cloud view, shaft map, ground shadows and lens transmission even when directional shadows are disabled.
- Skip terrain probes on optical paths above the surveyed peak. Avoid repeated ridge scans and texture uploads while only static elevation, water depth or fog shelter are needed.

## 1.3.72

- Scale cloud light sampling, ground-shadow integration and the solar transmittance map with the 50–100% workload control. Preserve full-work settings and avoid sudden lighting cuts near 100%.
- Add a 2,448-case budget sweep and render workload controls on both sides of the cloud layer.

## 1.3.71

- Use two half-float channels for cloud distance and weight when supported. Keep the four-channel fallback and validate both layouts under multi-layer blending.
- Skip global weather reads inside fully resolved local pages. Keep both lookups throughout the transition.

## 1.3.70

- Respect wave troughs when opaque geometry ends the water search. Preserve shallow-water depth codes and the visibility of objects just under the surface.
- Share the local swell, interaction ripples and wake height between camera immersion, spray and nearby lamp and nozzle visibility. Reuse CPU samples without a GPU readback.

## 1.3.69

- Scale the width of cloud and atmospheric penumbrae by the star's apparent size and local horizon dip. Keep distant-body shadows independent of the corona setting.
- Add a floating-point shader regression against analytic disc overlap at five planetary radii, three relative heights and four stellar diameters.

## 1.3.68

- Resolve partial eclipses, transits and terrain crossings across the stellar disc. Keep visible surface brightness separate from reflected lens energy and add normalized limb darkening with an independent switch.
- Match local sunlight to the visible stellar fraction on both sides of the geometric horizon. Add an eleven-frame transit and controls for large limbs, simultaneous blockers and overflow.

## 1.3.67

- Reject non-finite settings, optical inputs and overflowed unit conversions before they reach the renderer. Ignore atmospheric geometry that cannot be represented in the shader.
- Add an offline numeric importer check and allow the standalone importer harness to build from SHA-256 checkouts with the current SDK.

## 1.3.66

- Select reflectors using a conservative bound on distance gain, then account for phase and both light paths. With eclipse lighting enabled, nearer bodies can cover a distant reflector.
- Restore tracked reflection materials by identity after a variant moves, duplicates or inserts slots. Preserve replacements from other mods and continue yielding to ShineFix.

## 1.3.65

- Preserve discontinuities in smoke trails and contrails when sampling distant paths at lower resolution. Record continuity as samples arrive so skipped knots need no rescanning.
- Advance tank frost, condensation and ignition with simulation time. Keep active launch tanks across map changes and short packing transitions, and discard future effects on rewind.

## 1.3.64

- Integrate the pressure profile along existing cloud samples. Keep base weather and lighting locations fixed through the wave and reduce temporal reuse only where pressure changes the cloud.
- Keep vessel wakes active on elevated cloud decks independently of ocean rendering. Add neutral, weak, clear-air, cloud-edge and 20 km wake regression controls.

## 1.3.63

- Keep precipitation charts tied to their own body and cloud layer. Retire stale asynchronous and synchronous samples on time jumps, lost requests and distant camera relocation.
- Reject antipodal rain samples and keep GPU precipitation active when CPU coverage is uncertain. Exercise rewinds, discarded commands and readback expiry in the Unity weather tests.

## 1.3.62

- Trace eight internal reflections through a six-surface lens once, tint them with wavelength-dependent coating reflectance and rasterize narrow strips for the sensor streak and diffraction spikes.
- Add independent exterior lamp and grouped nozzle flares for the active vessel. Follow actual light cones, fuel class, thrust and gimbals. Reject detached or submerged emitters and bound work by the selected quality.
- Limit flat and volumetric cloud masking to the source distance. Balance disc depth samples and add HDR controls for terrain, parts, partial eclipse and finite cloud paths.

## 1.3.61

- Add independent supersonic bow refraction, blast wave refraction and cloud pressure response switches. Clip the screen sampling to visible bounds and respect opaque depth, foreground cloud transmission and split cameras.
- Render fuel- and motion-dependent fireballs, drifting smoke and vacuum flashes from paired explosion events. Merge nearby events, bound simultaneous effects to six and yield to Procedural Pyrotechnics when detected.
- Extend the hot reentry wake from the projected hull, soften its downstream edge, integrate the shock sheath with normalized sample weights and reduce work in the distant tail. Add multi-camera flight, cloud and blast regression sequences.

## 1.3.60

- Add switchable valley fog for Kerbin and Earth. Integrate the sheltered inversion relative to the basin floor, including steep views from above the local fog layer. Retain independent rain shadows.
- Encode the measured height range instead of truncating peaks at 16 km. Reuse the terrain lookup for cloud clearance and lighting, and keep near-camera cloud coverage on mixed-depth ridges.
- Correct the shallow-water refraction fade to use metres and retain foreground, sky and depth rejection.

## 1.3.59

- Reuse overlapping terrain samples on the same tangent grid and keep the last valid height, shadow and bathymetry map bound during incremental refreshes. Rebase for curvature, reject distant maps and never reuse them across bodies.

## 1.3.58

- Keep wake positions and camera displacement in double precision through the final local subtraction, including rescaled oceans.
- Sample reentry wind at the vessel and resolve imported cloud type bounds before deriving the volume, proxy shell and weather frequencies.

## 1.3.57

- Keep rotated sub-cell vessel parts in the shared CPU and GPU wind-tunnel obstacle mask at every precision level. Existing covered cells and the boundary guard are unchanged.

## 1.3.56

- Feed the local season to the precipitation chart so winter snow and summer surface water follow the hemisphere.
- Clear seasonal, thermal and lens state when reusing a planet view after a weather or environment toggle.

## 1.3.55

- Keep stock and Mirage atmosphere visuals visible until the replacement lookup tables are ready on each body. Restore them when shader resources change.
- Keep the stock sun flare when the lens pass cannot run, and skip unsupported shader materials.

## 1.3.54

- Copy overlapping shallow-water grid rows when the interaction field moves and keep new boundary cells at rest.

## 1.3.53

- Use in-bounds bilinear terrain samples directly when tracing terrain shading and wind protection.

## 1.3.52

- Reuse Unity material slot lists during stock reflection scans and preserve per-slot restoration.

## 1.3.51

- Project each sun or exhaust flare once and skip occultation work for menu stars beyond the lens fade.

## 1.3.50

- Share the camera position and double-precision scaled-space conversion across atmosphere, environment, and lens passes.

## 1.3.49

- Keep atmosphere tables and cloud resources cached when a profile selection resolves to the same active configurations.

## 1.3.48

- Read engine identity once for each engine with a visible tracked exhaust port and skip identity reads for other ports.

## 1.3.47

- Let Kerbin, Laythe, and compatible wet worlds form rare lowland tornadoes when recent storm data and local conditions qualify. Keep Earth regions and rendering intact.
- Use atmospheric charts for timing and location, including the optional OpenGL storm feedback path.

## 1.3.46

- Reuse one exponential evaluation for ice trail relaxation and lift, with the original rounding and segment boundaries.

## 1.3.45

- Offer opt-in OpenGL storm feedback for nearby weather audio, wet grip, and CPU weather effects. Read the prior chart at low cadence while local weather needs it.

## 1.3.44

- Allow search words in any order in feature labels. Reuse localized label matches while the search stays the same.

## 1.3.43

- Reuse Rayleigh and Mie densities for the atmosphere shaft fill. Keep the same shaft response, atmospheric extinction and geometry.

## 1.3.42

- Keep the settings panel reachable on short viewports by shrinking the tab contents into a scroll area. Leave normal-height layouts and input focus intact.

## 1.3.41

- Skip trail weather sampling when no owned engine port can generate an enabled trail, while keeping the same trail cadence and aerodynamic wind.

## 1.3.40

- Reuse the wind displacement across each volume-density sample for cloud streets, the mean column, resolved clouds and ice. Keep the same densities in camera, ambient and shadow paths.

## 1.3.39

- Delay solar and transform inputs for scaled-space planets until they can contribute to the camera. Preserve cloud, atmosphere and oblate Mirage bounds during visibility checks.

## 1.3.38

- Reuse fixed layout options for settings sliders and choice rows to cut managed allocation while the panel is open.

## 1.3.37

- Share the active vessel's ambient wind sample between aerodynamic loads and trails within the same physics tick. Keep trail drift independent of the vessel wind force switch.

## 1.3.36

- Account for the combined silhouettes of multiple bodies during an eclipse. Atmospheric lighting and stellar flares now count overlapping shadows only once and include separately covered parts of the star.

## 1.3.35

- Reuse the camera, sunlight and cloud density bindings when building the crepuscular shaft map. Restore the shadow pass density controls and update only the caster when it differs from the last drawn layer.

## 1.3.34

- Keep the wind tunnel layout stable while the preview first loads, changes precision, or closes. Update the airflow preview and its force estimate during repaint, and localize the preparation state.

## 1.3.33

- Stream interior cells in the CPU airflow solver using precomputed neighbour offsets. Preserve the inlet, outflow, obstacle bounce-back and three grid precisions.
- Capture a moving airflow preview in Unity on backends that use the CPU solver.

## 1.3.32

- Precompute the small cyclone calendar and seeded inputs. Storm updates during time warp use the same track, intensity, and wind as before without rerunning the daily scan or random draws.

## 1.3.31

- Use a measured droplet-size scale and Mie backscattering profile for liquid-cloud glories. Both flat and volumetric clouds use a shared small lookup to reproduce color order and source-size softening.
- Expose separate cloud glory and sky ice optics controls, retaining the previous preference when first upgrading.

## 1.3.30

- Reuse each day's eligible tropical cyclone peaks and the wind sample latitude. Skip upper jet calculations where the profile has zero weight. Preserve seasonal storms and the wind vectors passed to the renderer and the aircraft.

## 1.3.29

- Let adaptive cloud quality respond to consecutive frames slower than four FPS. Isolated loading stalls are still ignored, and the usual recovery restores cloud quality when frame times improve.

## 1.3.28

- Refresh volumetric cloud history when an eclipse or a change in direct or reflected illumination would leave stale brightness. Keep temporal smoothing for stable and slowly changing light.

## 1.3.27

- Reuse scaled material classification for Mirage surface and oblate shell rendering. A missing menu material safely falls back to the generic path.
- Read and fit a planet's surface climate texture once when binding multiple cloud layers.

## 1.3.26

- Correct the eclipse prefilter for grazing transits of a large apparent planet or moon. Direct and reflected lighting include partial occlusion at the edge of the apparent stellar disc.

## 1.3.25

- Skip angular trigonometry for planet discs that cannot cross the solar lens flare. Preserve the original visibility calculation at partial and total transits.
- Verify the ocean spectrum on OpenGL Core without asynchronous readback. The editor check reads both moving cascades and the coarse mip.

## 1.3.24

- Filter the Features tab by its localized group and option labels. Typing keeps the focus in the filter, and a hidden airflow preview releases its simulation resources.

## 1.3.23

- Reuse the global and per-body option lists in the Profiles tab. Keep imported profiles, selections and localized labels current without allocating option lists on every draw.

## 1.3.22

- Add optional solar and lunar coronas in thin liquid clouds. Redistribute a fraction of the existing forward light using a diffraction profile softened by the source and pixel size.

## 1.3.21

- Reuse each part's projected centre and bounds within an airflow update. Read each part transform once for its force calculation while preserving live wing orientations and force application points.

## 1.3.20

- Reuse the first swell texture sample for broad sun glitter when the coordinates and mip level match. Skip focusing samples when sunlight or the swell contribution is exactly zero.

## 1.3.19

- Add an optional 22° halo around the Sun or a lit celestial reflector in thin ice clouds. The existing cloud passes handle visibility and lighting, with a red inner edge from ice dispersion.
## 1.3.18

- Reduce airflow preview GPU-to-CPU image transfers by 75% with the corresponding shader bundle. Preserve full-float speeds, pressure probe records and compatibility with the prior bundle.

## 1.3.17

- Cull near-camera smoke and contrail spans when their full width lies outside every view ray. Keep the full-screen fallback where a span can contribute to the frame.

## 1.3.16

- Reuse the position and radius of shared endpoints when preparing consecutive smoke or contrail segments for each camera. Preserve segment breaks and clipping.

## 1.3.15

- Match near-camera rain and snow particles to the same local temperature estimate used by the lens and air effects. Remove the separate seasonal temperature calculation from the particle shader.

## 1.3.14

- Reuse planet and camera shader bindings across the flat cloud decks and cloud flare masks of the same planet. Cache frequently used shader property IDs.

## 1.3.13

- Skip the centre depth read when volumetric clouds gather depths from the coarse pixel corners. Reject rays with no visible shell span before that gather.

## 1.3.12

- Show the active 3D cloud resolution and march settings in the Overview. When cloud adaptation has current feedback, show its selected frame target and measured whole-frame time.
- Keep the extra diagnostic frame average in Debug builds.

## 1.3.11

- Reuse the scene colour copy for consecutive, separated distant planets in the Exact compositor. Restore the usual copy when a draw can read a region that has changed.

## 1.3.10

- Add optional moonbows in illuminated liquid rain. They use the reflected body's position and brightness, with subdued colour and visibility through the cloud cover.

## 1.3.9

- Preserve the visible limb of rotated, flattened planets near the edge of the camera view. Use their ellipsoidal bounds for distant atmospheric and thin-cloud draws.

## 1.3.8

- Bound the atmospheric and thin-cloud draws of small distant planets to a conservative screen rectangle on Direct3D11 and Vulkan. Other camera configurations continue through the regular render path.

## 1.3.7

- Add optional sunlight and moonlight pillars from horizontally oriented ice crystals. The reflection follows the ice cover and local horizon in volumetric and distant clouds.

## 1.3.6

- Reuse foreground body geometry across visible planets in scaled-space views. This reduces repeated position and cloud-bound calculations in large planet packs while preserving occlusion order and masks.

## 1.3.5

- Skip wind and shape sampling where the cloud coverage cannot produce any density, preserving visible cloud edges and cloud shadows.

## 1.3.4

- Complete the ten-language settings catalog for navigation, quality presets, profiles and import feedback. Formatted messages also use the built-in translations when an installed translation is unavailable.
- Show Custom when a quality preset has been edited, and allow the same preset to be reapplied. Settings unrelated to quality presets retain their values.
- Show localized shader and compute capability status, and label the renderer budget as a setting.

## 1.3.3

- Reuse volume-cloud draw parameters across the decks of the same planet, including shared data for the front and back of each cloud shell.
- Check shader source and build-definition fingerprints before packaging, so a release cannot silently use bundles built from older project inputs.

## 1.3.2

- Add optional fog bows from illuminated near-surface fog, with a broad white band and faint spectral fringes.
- Cull off-screen planets before collecting their flat cloud draw lists.

## 1.3.1

- Reuse camera render contexts, share camera uniforms within each injection point, and reuse the camera scan array.
- Cache the spectral ocean storage-format checks for the active renderer.
- Show the current ReAtmo rendering budget next to the active graphics backend in the Overview, with translations in ten languages.

## 1.3.0

- Corrected the violet Earth limb at high altitude and from orbit while preserving warm twilight.
- Added scale-aware fallback profiles for the ten atmospheric Sol/RSS bodies and five atmospheric stock worlds, plus generated profiles for atmospheric bodies in other packs. Added Mirage scaled depth and oblateness support while retaining streamed terrain, native gas-giant bands and city lights.
- Refined orbital cloud relief, thin cloud edges and silver linings. Added liquid-cloud glories and improved the contrast and sampling of sun shafts through cloud gaps. Added a smooth transition from 3D volume clouds to orbital shells. Extended the lifetime and visibility of wind-advected vessel wakes.
- Added regional tornadoes and used the same seasonal Earth weather field and tropical cyclone tracks in both cloud renderers. Modeled surface wind roughness, altitude-dependent cyclone inflow and seasonal upper-level jets.
- Made ReAtmo the renderer for local oceans. Increased swell height and length in strong winds, strengthened wakes and foam, and reused short-wave results across cameras.
- Added reflection-probe gloss to eligible solar panels and glass. ShineFix keeps priority when installed.
- Added a 50–100% ReAtmo GPU work budget and began reusing volumetric weather maps in the orbital cloud pass during transitions.
- Added 48 × 24, 80 × 40 and 128 × 64 airflow grids for the CPU solver, compute solver and vessel preview. Limited GPU readback and reused grid buffers while protecting flight forces from stale results.
- Replaced the previous reentry glow and scene distortion with a detached plasma layer and advecting downstream wake. Firefly keeps priority when installed.
- Fitted plasma to the visible hull bounds and made the wake spread and blur from the projected outline. Kept shallow submerged geometry visible regardless of the underlying ocean depth.
- Added phase-dependent moonlight and planetshine, eclipse lighting, optional moonlight shadows, night-cloud illumination and lunar ocean reflections.
- Rewrote solar and engine flares around a sampled lens response, with terrain, vessel, eclipse and cloud occlusion before the glare and reflections are drawn.
- Added depth-aware volumetric booster smoke, conditional aircraft contrails, and cryogenic tank frost, vent condensation and ignition ice shedding. Thanks to deltaaero for the entrainment reference and cryogenic demonstration.
- Added switches for reflected light, light shafts, spectral waves, ocean reflections, booster smoke, aircraft contrails, nozzle flares and all three cryogenic effects.
- Added physically placed primary and secondary rainbows, shaded by sunlit liquid rain and geometric occlusion. Refined low-light cloud shading from ground and flight references.
- Added Vulkan variants for Windows and Linux, retained desktop OpenGL Core support, and added verified platform selection to local Release packaging.
- Matched the spectral ocean compute output to a portable storage texture format and verified wave slopes, height and foam on Direct3D11 and Vulkan.
- Localized the new settings and related controls in ten languages, with installed KSP translations taking precedence.
- Added Unity-only regression views and animation sequences for all 15 atmosphere presets, clouds, wakes, waves, tornadoes, reentry, optical effects, flight trails and cryogenic tanks.
