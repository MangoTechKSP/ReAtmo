#ifndef REATMO_VOLUME_CLOUD_COMMON_INCLUDED
#define REATMO_VOLUME_CLOUD_COMMON_INCLUDED
#include "Noise.hlsl"
#include "WeatherCache.hlsl"
#include "CycloneFlow.hlsl"

// Values describing one volumetric cloud layer, and the lookup of its coverage map. Shared by the cloud
// pass itself and by the atmosphere pass, which draws the layer's shadow on the ground.

float4 _RV_Shell;       // x bottom radius km, y top radius km, z coverage 0..1, w extinction per km at full density
float4 _RV_Noise;       // x 1 / shape repeat (per km), y 1 / detail repeat (per km), z edge erosion, w lowest cloud top (fraction of the layer)
float4 _RV_March;       // x view steps, y light steps, z 1 = erode with detail noise, w farthest distance marched (km)
float4 _RV_Step;        // xy near step and doubling distance (km), z shadow taps, w shaft work
float4 _RV_Light;       // x sunlight gain, y skylight gain, z resolution divisor, w strength of the shadow on the ground
float4 _RV_Offset;      // xyz noise drift in repeats, w local cloud clearance ceiling (radius in km)
float4 _RV_Tint;        // rgb
float4 _RV_CovSize;     // xy coverage size and last mip, zw wisp and wave strengths
float4x4 _RV_WorldToLayer;
sampler2D _RV_CoverageMap, _RV_Tile;
float4x4 _RV_TileFrame;
float4 _RV_Page; // longitude & latitude in turns, atlas/page width, pixels/radian
float _RV_TileActive;
float4 _RV_PageEye; // observer direction in layer space, inverse angular radius
float _RV_Morphology; // 0 legacy, 1 lower troposphere, 2 high ice
float _RV_NativeDeck;
float4 _RV_Regime; // development, lift, moisture, optional authored profile weight
float4 _RV_Stream; // terrestrial, signed zonal flow, annual wind chart, jets
static const float MinimumDensityCover = 0.18;

// Octahedral mapping between directions and the unit square, y being the pole axis. One square texture
// covers the whole sphere with nearly uniform texel size and no polar pinching.
float2 OctEncode(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 e = n.xz;
    if (n.y < 0.0)
    {
        float2 s = float2(e.x >= 0.0 ? 1.0 : -1.0, e.y >= 0.0 ? 1.0 : -1.0);
        e = (1.0 - abs(e.yx)) * s;
    }
    return e * 0.5 + 0.5;
}

float3 OctDecode(float2 uv)
{
    float2 e = uv * 2.0 - 1.0;
    float3 n = float3(e.x, 1.0 - abs(e.x) - abs(e.y), e.y);
    float t = saturate(-n.y);
    n.x += n.x >= 0.0 ? -t : t;
    n.z += n.z >= 0.0 ? -t : t;
    return normalize(n);
}

// Local cloud cover in a direction given in the layer's own frame: 0 = clear, 1 = solid overcast.
// footprint = angular size of the area being asked about.
float2 LayerWeather(float3 dirLayer, float footprint, float filterWidth = 0)
{
    // Keep page selection angular. A minimum physical filter for visible
    // billows must not switch a small planet to the coarse orbital cache.
    float sampleWidth = max(footprint, filterWidth);
    float2 amount = 0;
    float blend = 0;
    // Outside the local page the radial fade already gives zero weight.
    // Reject before rotating into page space and evaluating both angles.
    float radial = length(dirLayer-_RV_PageEye.xyz)*_RV_PageEye.w;
    UNITY_BRANCH if (_RV_TileActive>0 && footprint<0.0011 && (_RV_Page.z<=0 || radial<1))
    {
        float3 q=mul((float3x3)_RV_TileFrame,dirLayer);
        float2 tc;
        if (_RV_Page.z > 0)
        {
            float longitude = atan2(q.z,q.x) / (2 * RA_PI);
            float latitude = asin(clamp(q.y,-1,1)) / (2 * RA_PI);
            tc = float2(frac(longitude - _RV_Page.x) - 0.5, latitude - _RV_Page.y) * _RV_Page.z;
        }
        else tc=q.xy/(max(0.1,q.z)*0.275);
        float edge=max(abs(tc.x),abs(tc.y));
        if((_RV_Page.z>0 || q.z>0.97) && edge<0.5)
        {
            // Move the detail envelope with the observer, not the discrete
            // page origin. Recentring now replaces only an invisible margin.
            float page = _RV_Page.z>0 ? (1-smoothstep(0.64,1.0,radial)) *
                (1-smoothstep(0.46,0.495,edge)) : 1-smoothstep(0.31,0.49,edge);
            blend = page*_RV_TileActive*(1-smoothstep(0.00055,0.0011,footprint));
            UNITY_BRANCH if (blend > 0)
            {
                float pitch = _RV_Page.z>0 ? _RV_Page.w : 7447.27;
                // A physical billow filter must not erase a resolved chart.
                // Retain the true screen footprint for distant and grazing rays.
                float width = _RV_NativeDeck > 0 ? max(footprint,min(filterWidth,1.18/pitch)) : sampleWidth;
                amount = ReadWeather(tex2Dlod(_RV_Tile,float4(tc+0.5,0,log2(max(width*pitch,1.0)))));
            }
        }
    }
    // Only the transition needs both textures. Inside the page the global
    // projection and trilinear fetch contribute nothing to the result.
    UNITY_BRANCH if (blend < 1)
    {
        float texel = 2.2 / _RV_CovSize.x;
        float lod = clamp(log2(max(sampleWidth / texel, 1.0)), 0.0, _RV_CovSize.y);
        float2 coarse = OctWeather(_RV_CoverageMap,OctEncode(dirLayer),lod,_RV_CovSize.x);
        amount = lerp(coarse, amount, blend);
    }
    float threshold = 1.0 - _RV_Shell.z;
    amount.x += _RV_Regime.z;
    amount.y = lerp(amount.y, _RV_Regime.x, _RV_Regime.w);
    return float2(smoothstep(threshold - 0.22, threshold + 0.55, amount.x), amount.y);
}

float LayerCoverage(float3 dirLayer, float footprint)
{
    return LayerWeather(dirLayer, footprint).x;
}

sampler2D _RV_Terrain;
float _RV_TerrainShadows, _RV_TerrainLift;
float4 _RV_Relief; // height span, floor, peak, cold-air pooling
float GroundHeight(float encoded)
{
    return _RV_Relief.x>0 ? encoded*_RV_Relief.x+_RV_Relief.y : encoded*16.0;
}
float TerrainEdge(float2 uv)
{
    return max(abs(uv.x-0.5),abs(uv.y-0.5));
}
float4 _RV_East, _RV_North;  // tangent axes per km, UV at the camera
float4 _RV_WakeBounds;
float4 _RV_WakeNodes[12];  // camera-relative km, with radius in w
int _RV_WakeCount;

float4 _RV_WakeMotion[12];
float2 WakeAt(float3 position,out float3 shift)
{
    // Use one continuous, age-advected centreline. Segment indices rotate
    // in the ring buffer and must never drive the phase of a vortex.
    shift=0;
    float best=2.8, radius=0;
    float3 delta=0, axis=0;
    float4 motion=0;
    UNITY_LOOP for(int k=1;k<_RV_WakeCount;k++)
    {
        float4 a=_RV_WakeNodes[k-1], b=_RV_WakeNodes[k];
        float3 lineDir=b.xyz-a.xyz;
        float u=saturate(dot(position-a.xyz,lineDir)/max(dot(lineDir,lineDir),1e-7));
        float4 node=lerp(a,b,u);
        float3 q=(position-node.xyz)/max(node.w,1e-4);
        float d=dot(q,q);
        if(d<best)
        {
            best=d;
            radius=node.w;
            delta=q;
            axis=lineDir;
            motion=lerp(_RV_WakeMotion[k-1],_RV_WakeMotion[k],u);
        }
    }
    if(radius<=0) return 0;
    axis*=rsqrt(max(1e-8,dot(axis,axis)));
    float3 side=motion.xyz-axis*dot(motion.xyz,axis);
    side*=rsqrt(max(1e-5,dot(side,side)));
    float life=1-smoothstep(2.0,17.8,motion.w);
    float3 l=delta+side*0.68,r=delta-side*0.68;
    float core=0.065+0.037*motion.w;
    float3 swirl=cross(axis,l/(core+dot(l,l))-r/(core+dot(r,r)));
    float strength=(1-smoothstep(0.7,2.78,best))*life;
    float3 deform=swirl*(strength*(0.13+0.26*smoothstep(0,1.6,motion.w)));
    shift=radius*deform;
    float dist=length(delta+deform);
    float mask=1-smoothstep(0.51,1.10,dist);
    float rim=smoothstep(0.63,0.96,dist)*(1-smoothstep(1.03,1.62,dist));
    return float2(mask,rim)*life;
}
float2 TerrainUV(float3 rel)
{
    return float2(dot(rel, _RV_East.xyz) + _RV_East.w, dot(rel, _RV_North.xyz) + _RV_North.w);
}

float CloudClearance(float r, float4 ridge)
{
    float margin = 0.035 + _RV_Relief.x * (0.5 / 255);
    float gap = r - _RA_Radii.x - GroundHeight(ridge.r);
    float clear = smoothstep(margin, margin + 0.18, gap);
    // Modulate existing condensate only. Dry air stays clear and the
    // relief margin still excludes every sample inside a summit.
    float lift = _RV_TerrainLift*saturate((128.0-ridge.b*255)/127.0);
    return clear*(1+0.58*lift*(1-smoothstep(.30,2.0,gap)));
}

float _RV_MountainClouds;
float _RV_Crown; // headroom as a fraction of the nominal layer depth

// Reuse the drifting column and bend fields. Round off a saturated top
// instead of cutting all the storm cells at the same geometric altitude.
float CloudCrown(float top, float relief)
{
    float shoulder = smoothstep(.34, .93, top);
    return top + _RV_Crown * shoulder * (1.90 * smoothstep(-.19,.19,relief) - .94);
}

// Inverse-map one density sample into the original layer. The base rises
// past the rock but the ceiling stays fixed. A higher, non-intersecting
// deck retains its own field. Keep physical path lengths for light and fog.
float TerrainColumn(float3 relative, inout float3 p, inout float r, bool cameraPath, out float terrainLight)
{
    terrainLight=1;
    float physicalRadius=r;
    bool clearance=r<_RV_Offset.w;
    bool shadows=cameraPath && _RV_East.w>0 && _RV_TerrainShadows>0;
    UNITY_BRANCH if(!clearance && (!shadows || _RV_MountainClouds>0)) return 1;
    float2 uv=TerrainUV(relative);
    float edge=TerrainEdge(uv);
    UNITY_BRANCH if(edge>=.5) return 1;
    float4 ridge=tex2Dlod(_RV_Terrain,float4(uv,0,0));
    float blend=1-smoothstep(.39,.50,edge);
    float cover=1;
    UNITY_BRANCH if(_RV_MountainClouds>0)
    {
        float contact=GroundHeight(ridge.r)-(_RV_Shell.x-_RA_Radii.x);
        // Fractus can extend below the configured deck over coastal foothills.
        UNITY_BRANCH if(contact<=0)
            return r<_RV_Shell.x ? lerp(1.0,CloudClearance(r,ridge),blend) : 1;
        float thickness=_RV_Shell.y-_RV_Shell.x;
        float ascent=_RV_TerrainLift*saturate((128-ridge.b*255)/127);
        float onset=smoothstep(0,min(.24,.24*thickness),contact);
        float margin=min(.12*thickness,.11+.5*_RV_Relief.x/255+.12*ascent);
        float rise=(contact+margin*onset)*blend;
        float left=thickness-rise;
        UNITY_BRANCH if(left<=.001 || r<=_RV_Shell.x+rise) return 0;
        // More of the original column is lost as the summit approaches
        // the cloud top. Windward condensation offsets part of that loss.
        float ratio=rise/thickness;
        cover=(1-(.60-.17*ascent)*smoothstep(0,.78,ratio))*(1-smoothstep(.72,1,ratio));
        float mapped=r-rise*saturate((_RV_Shell.y-r)/left);
        p*=mapped/r;
        r=mapped;
    }
    else if(clearance) cover=lerp(1.0,CloudClearance(r,ridge),blend);
    if(shadows)
    {
        float lee=_RV_Relief.x>0 ? saturate((ridge.b*255-128)/127)*.63 : ridge.b;
        cover*=1-lee*blend;
        terrainLight=1-(1-smoothstep(.4,.5,edge))*smoothstep(.025,.22,GroundHeight(ridge.g)-
            (physicalRadius-_RA_Radii.x));
    }
    return cover;
}

float TerrainProbe(float3 relative, inout float3 p, inout float r)
{
    float ignored;
    return TerrainColumn(relative,p,r,false,ignored);
}

// G holds the height of the shadow cast by the local horizon, B the
// lee-side moisture deficit. Both are updated off the per-pixel hot path.
float TerrainLight(float3 rel, float altitude)
{
    if (_RV_East.w <= 0.0 || _RV_TerrainShadows<=0) return 1.0;
    float2 uv = TerrainUV(rel);
    float edge = TerrainEdge(uv);
    UNITY_BRANCH if(edge>=0.5) return 1;
    float height = GroundHeight(tex2Dlod(_RV_Terrain, float4(uv, 0, 0)).g);
    return 1.0 - (1.0 - smoothstep(0.4, 0.5, edge)) * smoothstep(0.025, 0.22, height - altitude);
}

float _RV_Weight;
float4 _RV_Enable;      // x cloud buffers valid, y ground shadow enabled, z shaft strength, w near hair detail
float4 _RV_Temporal;    // x history reused, y blend
float4 _RV_CloudBufferSize; // xy inverse dimensions, z render divisor
sampler3D _RV_ShapeTex;
sampler3D _RV_DetailTex;

// Keep thin vapour attached to the eroded contour. Two continuously
// warped scales of 3D noise produce short curls, with no lattice of tufts.
float Fray(float3 uv, float roll, float small, float edge, float width)
{
    float reach = smoothstep(-0.038, 0.083, edge) * (1.0 - smoothstep(0.07, 0.18, edge));
    float3 folded = uv.zxy * 2.42 + float3(roll, small, -roll) * 0.39;
    // Mip 0 of the shape volume sparkles once a pixel covers several texels.
    float veil = tex3Dlod(_RV_ShapeTex, float4(folded, log2(max(1.0, width * 96.0)))).r;
    float resolved = 1.0 - smoothstep(0.018, 0.070, width);
    return reach * smoothstep(0.36, 0.82, veil + 0.32 * small) * resolved;
}

// Ice habits: anisotropic fallstreaks, clustered ripples, diffuse veil.
// The thin-shell and full-volume paths use the same horizontal structure.
float IcePattern(float3 ice, float development, float lod, float bend)
{
    float ripple = smoothstep(0.18,0.42,development) * (1-smoothstep(0.51,0.72,development));
    float veil = smoothstep(0.56,0.86,development);
    float3 streak = ice * float3(0.31,3.2,1.18);
    streak.y += bend;
    float silk = tex3Dlod(_RV_ShapeTex, float4(streak, lod)).r;
    float packet = tex3Dlod(_RV_ShapeTex, float4(ice.zxy * 2.8 + 0.2 * silk, lod + 1.4)).r;
    float bands = smoothstep(0.28,0.71,packet + (silk-0.55)*0.63);
    float scales = bands*(0.61+0.39*smoothstep(0.39,0.64,silk));
    float plumes = smoothstep(0.34,0.79,silk + 0.35*(packet-0.55));
    return lerp(lerp(plumes,scales,ripple),0.64+0.23*silk,veil);
}

// Short fibres on a resolved rim. p is planet-centred, so a dot with the
// local east or north axis is zero and the old lookup only changed with
// altitude. That painted horizontal sheets. Sample the cartesian position,
// which varies across the cloud, and keep the fibres short.
float HairFilament(float3 p, float span)
{
    if (_RV_Enable.w < 0.5) return 0.0;
    float near = 1.0 - smoothstep(0.010, 0.036, span * _RV_Noise.y);
    if (near <= 0.0) return 0.0;
    float lod = log2(max(1.0, span * _RV_Noise.y * 70.0));
    float3 q = p * _RV_Noise.y * 1.35 + _RV_Offset.zxy * 1.4;
    float warp = tex3Dlod(_RV_DetailTex, float4(q * 0.33, lod)).r - 0.46;
    float3 strand = q + warp * float3(0.34, 0.18, -0.27);
    float3 crossStrand = q.zxy * 1.07 + float3(1.7, 0.4, 2.2) + warp * float3(-0.21, 0.30, 0.16);
    float a = tex3Dlod(_RV_DetailTex, float4(strand, lod)).r;
    float b = tex3Dlod(_RV_DetailTex, float4(crossStrand + a * 0.18, lod)).r;
    float ridge = 1.0 - abs(a * 2.0 - 1.0);
    float hair = smoothstep(0.58, 0.94, ridge) * (0.40 + 0.60 * b);
    return (hair - 0.32) * near;
}

// Map a parallel to a closed circle. A wrapped longitude multiplied by
// radius tears at the date line and makes every street converge on the
// pole. Meridional distance is measured on the cloud base so columns
// keep their alignment through the depth of the layer.
float3 StreetCoordinates(float3 p)
{
    float shell = _RV_Shell.x;
    float2 ring = p.xz * (shell * rsqrt(max(dot(p,p), 1e-8)));
    float across = atan2(p.y, length(p.xz)) * shell;
    return float3(ring, across);
}

float ZonalWeight(float3 radial)
{
    return smoothstep(0.0004, 0.04, dot(radial.xz, radial.xz));
}

// A short displacement along the local wind. The amount stays small so
// clouds bend with the flow instead of being pulled into long streaks.
// Returned in shape-noise repeats, horizontal only.
float3 WindWarp(float3 p, float km)
{
    float wind = _RV_Stream.y;
    if (_RV_Stream.x <= 0.0 || abs(wind) < 0.02) return 0;
    float3 radial = normalize(p);
    float3 east = cross(float3(0, 1, 0), radial);
    // Let the displacement vanish continuously at either pole.
    east *= rsqrt(max(0.0016, dot(east,east)));
    float3 north = cross(radial, east);
    float3 q = p * (_RV_Noise.x * 0.16) + _RV_Offset.yzx;
    float lod = log2(max(1,km*_RV_Noise.x*16.2));
    float along = tex3Dlod(_RV_DetailTex, float4(q, max(1.7,lod-0.6))).r - 0.46;
    float crosswind = tex3Dlod(_RV_ShapeTex, float4(q * 0.79 + 1.9, max(2,lod))).r - 0.5;
    float amp = 0.058 * wind;
    return east * (0.34 + along * 0.66) * amp + north * crosswind * amp * 0.38;
}

// Cloud streets: rows run with the wind, gaps sit across it. The lookup is
// stretched along the flow, then bent, so the rows stay uneven. Individual
// clouds keep their own lumps; only the places they grow are lined up.
float WindStreet(float3 p, float3 windWarp, float km)
{
    float3 warped = p + windWarp / max(_RV_Noise.x, 1e-4);
    float scale = _RV_NativeDeck > 0 ? 12*_RV_Noise.x : 1;
    float3 axes = StreetCoordinates(warped)*scale;
    // Footprint in texels across a roll, including reduced-resolution
    // marches. A fixed mip aliases the broken ridges when the camera pans.
    float lod = log2(max(1,km*scale*0.082*128));
    // On liquid decks the old 6:1 roll aspect compounded the stretched
    // pressure fronts. Shorter, wider rolls still follow the local wind.
    bool liquid = _RV_Morphology < 1.5 && _RV_Stream.w <= 0;
    float3 pitch = liquid ? float3(0.032,0.032,0.082) : float3(0.018,0.018,0.11);
    float3 q = axes * pitch + _RV_Offset.yzx * 0.7;
    float warp = tex3Dlod(_RV_DetailTex, float4(q * float3(0.7, 0.4, 0.55), max(1.1,lod-1.25))).r - 0.46;
    float bend = tex3Dlod(_RV_ShapeTex, float4(q * float3(0.45, 0.3, 0.35) + 2.4, max(1.4,lod-1.1))).r - 0.5;
    q += float3(bend * 1.1, 0.0, warp * 0.7);
    float broad = tex3Dlod(_RV_ShapeTex, float4(q, max(1.05,lod))).r;
    float broken = tex3Dlod(_RV_ShapeTex, float4(q * float3(1.35, 1.0, 1.8) + 1.7, max(1.55,lod+0.85))).r;
    // Gaps along the row keep the granules from sitting at an even pitch.
    float spacing = tex3Dlod(_RV_DetailTex, float4(axes * float3(0.07, 0.07, 0.05) + 3.1, max(1.3,lod-0.8))).r;
    return liquid ? saturate(broad * 0.47 + broken * 0.28 + spacing * 0.25)
                  : saturate(broad * 0.55 + broken * 0.30 + spacing * 0.15);
}

float IceDensity(float3 p, float h, float2 weather, float column, float bend, float span, float3 windWarp)
{
    float veil = smoothstep(0.56, 0.86, weather.y);
    float z = h - 0.54 - 0.29 * (column - 0.55) - 0.24 * bend;
    float sheet = 1 - smoothstep(0.05, 0.25 + 0.21 * veil, abs(z));
    if (sheet <= 0) return 0.0;
    float3 ice = p * _RV_Noise.x + windWarp;
    float lod = log2(max(1, span * _RV_Noise.x * 240));
    float pattern = IcePattern(ice + _RV_Offset.xyz, weather.y, lod, 0.72*bend + 0.22*column + z*z);
    float iceDensity = smoothstep(0.19, 0.89, weather.x) * sheet * lerp(0.68, 0.42, veil) * pattern;
    float hair = HairFilament(p, span);
    return iceDensity * (1.0 + hair * 0.62 * sheet);
}

// Native flight profiles. The same envelope is sampled on camera and
// solar rays. Use the parcel field at cloud base so the inversion does
// not move with sample height, jitter, or the observer's heading.
struct LiquidProfile
{
    float sheet, cells, rain, middle, growth, storm;
    float floorH, extent;
};

LiquidProfile LiquidColumn(float2 weather, float wet, float4 group, float crown)
{
    LiquidProfile c;
    float development = weather.y;
    c.sheet = 1-smoothstep(0.105,0.29,development);
    c.cells = (1-c.sheet)*(1-smoothstep(0.34,0.51,development));
    c.rain = smoothstep(0.69,0.93,weather.x)*(1-smoothstep(0.16,0.37,development));
    c.growth = smoothstep(0.34,0.88,development);
    c.storm = smoothstep(0.72,0.94,development)*smoothstep(0.57,0.90,weather.x);
    float inversion = group.g + 0.42*(group.b-group.r);
    c.middle = smoothstep(0.505,0.65,inversion)*(c.sheet+c.cells)*(1-c.rain);

    // Shallow stratus and broken rolls sit below the inversion. Saturated
    // columns grow downwards and deepen into a continuous nimbostratus deck.
    float floorH = (0.043+0.054*(1-wet))*(1-0.72*c.rain);
    c.floorH = lerp(floorH,0.385+0.075*(inversion-0.55),c.middle);
    float depth = 0.134+0.048*wet+0.152*c.growth+0.04*c.cells-0.054*c.sheet;
    depth = lerp(depth,0.17+0.085*c.sheet,c.middle);
    depth = lerp(depth,0.50+0.12*wet,c.rain);
    c.extent = lerp(depth,0.83+0.35*crown,c.storm);
    return c;
}

float StratifiedMass(LiquidProfile c, float z, float cover, float saddle,
                     float4 group, float4 head, float3 root, float span, float mass)
{
    // Stratus and altostratus retain shallow folds without deep clear
    // slots. Connected rain sheets obscure the sun even between thermals.
    float sheet = max(c.sheet,c.rain);
    float smoothDeck = (cover-0.445)*0.64 + 0.24*saddle + 0.15*c.rain;
    smoothDeck -= 0.46*max(0,z-0.54)*max(0,z-0.54);
    mass = lerp(mass,smoothDeck,sheet);
    // Stratocumulus has broad rolls. A raised, more finely divided deck
    // breaks into the rows of smaller shaded patches of altocumulus.
    UNITY_BRANCH if (c.cells>0)
    {
        // Cross-fade two fixed wavelengths. Changing the frequency with
        // inversion strength would slide distant rows through the bank.
        float along = dot(root,float3(0.33,0.87,-0.36));
        float bend = 3.6*group.r + 1.9*head.b;
        float rolls = cos(9.6*along + bend)*(1-smoothstep(0.35,1.9,span*9.6));
        float rows = 0.054*rolls;
        UNITY_BRANCH if (c.middle>0)
        {
            float phase = 168*along + 2.2*bend + 2.8*head.g;
            float ripples = cos(phase + 1.6*sin(27*along + 3.2*group.b));
            float cluster = smoothstep(-0.28,0.24,group.a-0.68+head.g-head.r);
            float wave = ripples*(1-smoothstep(0.60,2.6,span*168));
            rows = lerp(rows,0.019*rolls + (0.045+0.073*cluster)*wave,c.middle);
        }
        // Keep a common, gently undulating base under low rolls.
        // Elevated bands separate into smaller, more distinct cloudlets.
        float carpet = 0.52*(cover-0.53) + 0.26*saddle - 0.60*max(0,z-0.36)*max(0,z-0.36);
        mass = lerp(mass,carpet,0.8*c.cells*(1-c.middle));
        mass += c.cells*(rows+0.034+0.11*(head.g-head.r));
    }
    // The glaciated crown spreads beyond the narrower convective shaft.
    UNITY_BRANCH if (c.storm<=0) return mass;
    float anvil = smoothstep(0.68,0.89,z)*(1-smoothstep(1.01,1.19,z));
    float canopy = (cover-0.59)*0.56 + 0.29*saddle + 0.055*(head.r-0.46);
    float shaft = (cover-0.72)*0.52 + 0.33*(group.a-0.68) + 0.07*(head.a-0.68);
    shaft -= 0.055*z*z;
    mass = lerp(mass,max(mass,shaft),c.storm*(1-smoothstep(0.81,1.03,z)));
    return lerp(mass,max(mass,canopy),c.storm*anvil);
}

// Native liquid clouds. The weather chart determines where clouds can
// form. A group of neighbouring thermals shares a condensation level.
// Keep the horizontal section coherent with height: a quadratic
// cap against that section produces connected, rounded shoulders.
float4 _RV_ParcelRotation; // xy wind rotation, z local liquid fraction
float NativeLiquid(float3 p, float r, float h, float2 weather, float footprint,
                   float pixelSpan, float spacing, bool detail)
{
    float wet = smoothstep(0.18,0.88,weather.x);
    float depth = _RV_Shell.y-_RV_Shell.x;
    // Reject empty air before fetching group noise, including above stable
    // middle decks. Deep towers still have the original crown headroom.
    UNITY_BRANCH if (h<0.008 || (h>1.05 && weather.y<=0.72) ||
        (h>0.61 && weather.y>=0.51 && weather.y<=0.72)) return 0;

    // Kerbin's layer already moves. Earth's forecast is geographic, so
    // move its updrafts independently of the cyclone and rainfall chart.
    float3 up = p/r;
    up.xz = up.xz*_RV_ParcelRotation.x + float2(up.z,-up.x)*_RV_ParcelRotation.y;
    float3 root = up*(_RV_Shell.x*_RV_Noise.x);
    float3 center = root*1.16 + _RV_Offset.xyz*0.055;
    float span = max(pixelSpan,footprint*0.46)*_RV_Noise.x;
    float lod = log2(max(1.0,span*64));
    const float3 axis = float3(0.36,0.48,0.80);
    // Only the inversion lookup can affect the vertical bounds. In the
    // other regimes the middle weight is zero regardless of group noise.
    // Use base coordinates, not the height-dependent shear of the head.
    float4 inversionField = 0;
    UNITY_BRANCH if (weather.y<0.51 && (weather.x<0.93 || weather.y>0.16))
        inversionField = tex3Dlod(_RV_DetailTex,float4(center.yzx*0.098+0.31,1.4));
    LiquidProfile profileData = LiquidColumn(weather,wet,inversionField,_RV_Crown);
    float z = (h-profileData.floorH)/profileData.extent;
    // Even the largest base perturbation is (0.27+0.11)*0.54.
    UNITY_BRANCH if (z>1.67 || z< -0.306) return 0;
    float far = smoothstep(0.027,0.15,span);
    float profile = smoothstep(-0.03,0.27,z)*(1-smoothstep(0.45,1.08,z));
    float mean = profile*wet*wet*(0.033+0.093*wet+0.14*profileData.storm+0.17*profileData.rain);
    UNITY_BRANCH if (span>=0.15) return mean*(1+0.22*profileData.storm);

    float4 group = tex3Dlod(_RV_DetailTex,float4(reflect(center.zxy,axis)*0.39,max(0.6,lod-1.25)));
    float sheet = max(profileData.sheet,profileData.rain);
    float growth = profileData.growth, storm = profileData.storm;
    // In a continuous rain sheet, bound the unobserved head and lobe
    // by their darkest possible values. Keep the base and cap detailed.
    UNITY_BRANCH if (profileData.sheet>=1 && profileData.rain>=1 && z>=0.476)
    {
        float capHeight = max(0,z-0.54);
        float lower = (weather.x-0.445)*0.64 + 0.24*((group.a-0.68)*0.57-0.68*0.46)
                    + 0.15 - 0.46*capHeight*capHeight;
        // Max shoulder reduction is 0.3524 * 1.17 * 0.30.
        if (lower>=0.386)
        {
            float topFade = 1-smoothstep(0.84+0.32*_RV_Crown,1+_RV_Crown,h);
            return lerp(1.10*topFade*wet,mean,far);
        }
    }
    // Lean the head along a tangent shared by neighbouring updrafts.
    // The condensation level stays in place, even on a sheared tower.
    float convection = growth*(1-sheet);
    float rise = smoothstep(0.12,1.20,z);
    float3 shear = cross(up,group.gbr-0.46);
    center += (group.rgb-0.46)*0.074 + shear*(0.095*convection*rise);
    float4 head = tex3Dlod(_RV_DetailTex,float4(reflect(center.yzx,axis)*0.84+0.37,lod));
    float base = smoothstep(-0.10,0.30,z + 0.27*(head.r-0.46) + 0.11*(group.g-0.46));
    UNITY_BRANCH if (base<=0) return mean*far*(1+0.22*storm);
    float saddle = (group.a-0.68)*0.57 + (head.a-0.68)*0.46;
    float support = smoothstep(-0.21,0.11,saddle);
    // Recess the saddles between vigorous heads above their common base.
    float lift = 0.15 + 0.096*support;
    lift += convection*rise*(0.16*(support-0.5)+0.12*(head.b-head.g));
    float cap = max(0,z-lift);
    float mass = (weather.x-0.54)*0.51 - 0.066;
    mass += saddle * (1-0.55*sheet-0.42*storm) + 0.050*sheet + 0.065*storm;
    float d = StratifiedMass(profileData,z,weather.x,saddle,group,head,root,span,mass-0.38*cap*cap);
    float lid = 1-smoothstep(0.84+0.32*_RV_Crown,1+_RV_Crown,h);

    // Only attached lobes can roughen the profile. The broad outline
    // and the sunlight probes share this field at all view distances.
    float fine = 1-smoothstep(0.013,0.091,span);
    float attach = smoothstep(-0.25,0.005,d)*(1-smoothstep(0.30,0.54,d));
    float crown = convection*rise*support;
    float continuity = max(sheet,max(storm,profileData.cells*(1-profileData.middle)));
    // The normalized noise texture bounds shoulder below by -0.3524.
    // Above 0.26 the fringe is zero and the body is fully saturated even
    // with maximum blur. Skip only lobes that cannot affect either term.
    float influence = fine*attach*(0.85+0.32*support+0.32*crown)*(1-0.70*continuity);
    float full = detail && _RV_March.z>0.5 ? 0.261 : 0.217;
    UNITY_BRANCH if (influence>0 && d<full+0.353*influence)
    {
        float3 q = center + up*((r-_RV_Shell.x)*_RV_Noise.x);
        float3 uv = reflect(q.xzy,float3(0.80,-0.60,0))*2.18 + 1.7;
        float4 lobe = tex3Dlod(_RV_DetailTex,float4(uv,max(0.55,lod+0.6)));
        float shoulder = (lobe.a-0.68)*0.41 + (lobe.r-0.46)*0.16;
        d += shoulder * fine * attach * (0.85+0.32*support+0.32*crown)*(1-0.70*continuity);
        float detailSpan = max(pixelSpan,footprint*0.14)*_RV_Noise.y;
        float rim = (1-smoothstep(0.045,0.22,abs(d-0.04)))*(1-smoothstep(0.035,0.14,detailSpan));
        UNITY_BRANCH if (detail && _RV_March.z>0.5 && rim>0)
        {
            float3 pos = q*(_RV_Noise.y/_RV_Noise.x) + _RV_Offset.zxy*0.20;
            float m = log2(max(1.0,detailSpan*64));
            float4 billow = tex3Dlod(_RV_DetailTex,float4(pos*0.28,max(0.0,m-1.25)));
            float rolls = (billow.a-0.68)*0.095 + (billow.g-0.46)*0.15;
            // Curl the fine fringe around the larger rolls. Reuse the
            // sampled channels so a ragged edge needs no extra fetch.
            float3 curl = cross(up,billow.brg-0.46);
            float3 uvFine = pos*0.89 + 0.12*lobe.rgb + curl*(0.08+0.11*crown);
            float4 tuft = tex3Dlod(_RV_DetailTex,float4(uvFine,m));
            float threads = 1-smoothstep(0.015,0.13,abs(tuft.b-tuft.g));
            float wisp = (threads-0.28)*saturate(_RV_CovSize.z)*(1-smoothstep(0.0,0.10,d));
            float subpixel = 1-smoothstep(0.018,0.075,detailSpan);
            float fringe = (tuft.r-0.46)*0.13 + (tuft.a-0.68)*0.051 + 0.055*wisp*subpixel;
            d += (rolls + fringe)*rim*attach*fine*_RV_Noise.z*3.6*(1-0.56*continuity);
        }
    }
    // Average the thin fringe over a step instead of switching abruptly
    // between a displaced summit and a separate flat sheet at the horizon.
    float blur = min(0.09,span*0.47+spacing/depth*0.12);
    float body = smoothstep(-0.036-blur,0.126+blur,d);
    float density = body*(0.36+0.74*body)*base*lid*wet;
    return lerp(density,mean,far)*(1+0.22*storm);
}

// A group of updrafts shares a base but grows separate, rounded heads.
// Anchor the group on the sphere and sample its children in 3D. Changing
// view direction never rotates the cells or moves them relative to the Sun.
// x = group, y = head, z = smaller shoulder, w = resolved convective fraction.
float4 CumulusCells(float3 p, float r, float2 weather, float span, float3 warp)
{
    float active = _RV_NativeDeck * (1 - smoothstep(0.14,0.42,span));
    UNITY_BRANCH if (active <= 0) return 0;
    float growth = smoothstep(0.12,0.58,weather.y + 0.21*weather.x);
    float3 up = p/r;
    float3 base = up * (_RV_Shell.x*_RV_Noise.x) + warp;
    const float3 axis = float3(0.36,0.48,0.80);
    float3 q = reflect(base.zxy,axis)*0.43 + _RV_Offset.zxy;
    float4 cell = tex3Dlod(_RV_DetailTex,float4(q,log2(max(1.22,span*30))));
    // Gently displace the two scales together to keep the smaller lobes
    // attached. Their centres have different heights within each group.
    float3 pos = p*_RV_Noise.x + warp + (cell.rgb-0.46)*0.21;
    float3 uv = reflect(pos.yzx,axis)*0.91 + _RV_Offset.xyz + 0.37;
    float head = tex3Dlod(_RV_DetailTex,float4(uv,log2(max(0.85,span*62)))).a;
    float fine = 0.68;
    UNITY_BRANCH if (span < 0.095)
    {
        float3 small = reflect(pos.zxy,float3(0.8,-0.6,0))*2.07 + _RV_Offset.yzx;
        fine = tex3Dlod(_RV_DetailTex,float4(small,log2(max(1.0,span*132)))).a;
    }
    return float4(cell.a-0.68,(head-0.68)*(1-smoothstep(0.07,0.18,span)),
        (fine-0.68)*(1-smoothstep(0.038,0.095,span)),active*(0.45+0.55*growth));
}

float CumulusCeiling(float top, float4 cells)
{
    // Recess the saddles between thermals. The spherical child fields
    // displace the cap and its flanks, including above overcast areas.
    // A few persistent updrafts grow above a field of much shallower
    // cloudlets. The slow field stays vertically coherent while small
    // lobes roll around each flank instead of forming tall rigid pillars.
    float lift = smoothstep(-0.13,0.16,cells.x);
    float relief = cells.x*0.56 + cells.y*0.54 + cells.z*0.36;
    float target = top*(0.66+0.40*lift+relief);
    return lerp(top,clamp(target,0.12,1+_RV_Crown),cells.w);
}

// Use a slowly varying column field for the local cloud top. Sampling at the
// base radius keeps this envelope coherent over the whole depth of a column.
float ResolvedDensity(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan,
                      float h, float2 weather, float spacing, float3 dir, float3 windWarp, float4 cells3D)
{
    float3 radial = p / r;
    float cover = weather.x;

    // Break the repeat of the small 3D texture with a smooth, much
    // larger displacement. Both coordinates are sampled in the planet frame.
    float3 field = radial * (_RV_Shell.x * _RV_Noise.x);
    bool shaped = _RV_Morphology > 0.5 || _RV_Stream.x > 0;
    float bend = tex3Dlod(_RV_DetailTex, float4(field * 0.123 + _RV_Offset.zxy, shaped ? 1.4 : 0)).r - 0.46;
    // The layer already travels with the wind. Apply shear only to the
    // horizontal footprint; the vertical dimensions of towers stay intact.
    // The small wind warp is added on top and must not replace this shear:
    // dropping the height term lets the same contour line up as a sheet.
    float3 shear = 0;
    if (_RV_Stream.x > 0)
    {
        float3 east = cross(float3(0,1,0),radial);
        float3 north = cross(radial,east);
        shear = (north*(0.56*bend)-east*(0.15*h+0.23*bend))*_RV_Stream.y;
    }
    shear += windWarp;
    field += shear;
    float3 columnUV = field.zxy * 0.31 + _RV_Offset.xyz + bend * float3(0.42, -0.29, 0.31);
    float columnMip = shaped ? log2(max(1.6, footprint * _RV_Noise.x * 62)) : 0;
    float column = tex3Dlod(_RV_ShapeTex, float4(columnUV, columnMip)).r;
    column = lerp(0.55, column, saturate(1.5 - footprint * _RV_Noise.x * 1.6));
    if (_RV_Morphology > 1.5)
        return IceDensity(p, h, weather, column, bend, max(pixelSpan, footprint * 0.42), windWarp);
    float tower = smoothstep(0.42, 0.74, column) * smoothstep(0.42, 0.76, cover);
    float top = lerp(_RV_Noise.w, 1.0, saturate(cover * 0.43 + tower * 0.76 + 0.29 * bend));
    // Parallel wave crests belong to limited stable patches, independent
    // of the fraying of individual cumulus edges. Sample the same height
    // field on the shadow, light and camera paths.
    float wave = _RV_CovSize.w * smoothstep(0.67, 0.82, column)
               * (1.0 - smoothstep(0.62, 0.95, cover)) * fade.x;
    float trough = 0.0;
    if (wave > 0.001)
    {
        float phase = 2.0 * RA_PI * (p.y * _RV_Noise.x * 3.1 + _RV_Offset.y) + 3.4 * column;
        trough = wave * (0.5 + 0.5 * sin(phase));
        top *= 1.0 - trough * 0.86;
    }
    float baseLift = 0.15 * saturate(0.85 - column) + 0.048 * (1.0 - cover) + 0.048 * bend;
    float sheet = 0, cellsWeight = 0, storm = 0, rainDeck = 0, middle = 0, capSpread = 0;
    if (_RV_Morphology > 0.5)
    {
        // Continuous low-cloud families. Saturated stable columns deepen
        // into rain sheets; unstable columns instead grow separated turrets.
        float development = saturate(weather.y + 0.21 * (column - 0.55));
        sheet = 1 - smoothstep(0.10, 0.35, development);
        cellsWeight = (1 - sheet) * (1 - smoothstep(0.32, 0.55, development));
        // A raised inversion lifts stable decks into altostratus or
        // altocumulus. Strong standing waves pinch them into biconvex lenses.
        float inversion = lerp(smoothstep(0.045,0.235,bend),_RV_Regime.y,_RV_Regime.w);
        middle = smoothstep(0.12,0.63,inversion) * (1 - smoothstep(0.34,0.56,development));
        float lens = middle * smoothstep(0.76,1,inversion);
        if (lens > 0.001)
        {
            float wavePhase = field.z*7.8 + field.x*2.4 + 2.8*column + _RV_Offset.x;
            float ridge = cos(wavePhase);
            float halfWidth = (0.06+0.095*cover)*smoothstep(-0.55,0.76,ridge+0.38*(column-0.55));
            float z = abs(h - 0.62 - 0.065*ridge - 0.14*bend);
            float lenticular = (1-smoothstep(halfWidth*0.52,halfWidth+0.016,z))
                * smoothstep(0,0.055,halfWidth) * smoothstep(0.22,0.81,cover);
            if (lens >= 0.999) return lenticular*0.65;
            // Let the lens envelope replace the adjoining stratified layer.
            cover = lerp(cover, lenticular, lens);
        }
        rainDeck = sheet * smoothstep(0.66, 0.93, cover) * (1-middle);
        storm = smoothstep(0.74, 0.93, development) * smoothstep(0.53, 0.84, cover);
        capSpread = smoothstep(0.83,0.99,development)*smoothstep(0.26,0.62,cover);
        float shallow = 0.21 + 0.10 * cover + 0.09 * bend + 0.31 * rainDeck;
        // Humilis spread at the base, mediocris build rounded tops,
        // congestus develop taller, narrower turrets below the storm lid.
        float growth = smoothstep(0.39, 0.81, development);
        float turret = 0.27 + 0.42*growth + tower*(0.095+0.29*growth) + 0.13*bend;
        top = lerp(lerp(shallow, turret, 1-sheet), 1, max(storm,capSpread));
        top = lerp(top,0.67+0.09*sheet+0.16*(column-0.55)+0.09*bend,middle);
        top = min(1, top * (1 - trough * 0.6));
        // A local condensation-level proxy: lift in drier air, drop in rain.
        baseLift = max(0.012, (0.038 + 0.125 * (1 - cover) + 0.052 * bend)
            * (1 - 0.52 * rainDeck) + 0.025 * (0.55 - column));
        baseLift = lerp(baseLift,0.44+0.06*bend+0.05*(1-cover),middle);
    }
    top = CloudCrown(top, column - .55 + .63*bend + .08*(tower-.5));
    // A weather column defines an envelope. Round it off with the local
    // updraft profile so differing columns do not end in vertical steps.
    float growing = _RV_NativeDeck * (1 - max(sheet, middle)) * (1 - capSpread);
    float dome = smoothstep(0.31,0.76,column+0.32*bend);
    top += growing * min(top,1+_RV_Crown-top) * (0.22*dome-0.12);
    cells3D.w *= (1 - middle) * (1 - 0.65*capSpread);
    top = CumulusCeiling(top, cells3D);
    float height = (h - baseLift) / max(0.01, top - baseLift);
    if (height <= 0.0 || height >= 1.0) return 0.0;

    // Two oblique scales break the regular rows of the repeating shape noise.
    float3 coord = p * _RV_Noise.x + _RV_Offset.xyz + bend * float3(0.94, 0.82, -1.15) + shear;
    // A broad warp moves cellular peaks off their lattice, so the small
    // clouds no longer sit in rows and columns.
    float3 lattice = tex3Dlod(_RV_DetailTex, float4(coord * 0.37 + 1.7, 1.2)).rgb - 0.46;
    coord += lattice * 0.85;
    const float3 axis = float3(0.36, 0.48, 0.8);
    // A broader, non-commensurate displacement breaks up repeating
    // noise tiles in long orbital views. Keep it common to all rays.
    float3 rotated = reflect(coord, axis) + (column - 0.55) * float3(-0.24, 0.16, 0.31);
    // Integrate subpixel structure over the sample span. Use the fine
    // screen footprint on a nearby silhouette, not the full shadow cone.
    float projected=max(pixelSpan,footprint*0.42);
    // Close pixels keep the low mips, so lobes stay crisp. The mip only
    // rises once the footprint itself covers the noise, which is what
    // stops distant sparkle.
    float shapeMip=log2(max(shaped ? 0.55 : 1.2, projected*_RV_Noise.x*(shaped ? 118 : 96)));
    float shape = tex3Dlod(_RV_ShapeTex, float4(rotated, shapeMip)).r;
    // Occupancy is carried by the parent volume. At a thin edge even a
    // bright cellular peak must be supported by a wider neighbourhood.
    float parent = shape;
    if (shaped)
    {
        // The parent mip keeps neighbouring peaks inside one mass. Dropping
        // that floor let the fine noise split the deck into separate puffs.
        parent = tex3Dlod(_RV_ShapeTex, float4(rotated, max(2.15, shapeMip + 0.85))).r;
        float support = smoothstep(0.38, 0.68, parent + 0.28 * (cover - 0.56));
        shape = lerp(parent, shape, 0.38 + 0.62 * support);
    }
    // Flat stable clouds have stretched folds; growing cumulus keeps small
    // rounded lobes distinct beneath its larger dome.
    float flat = max(sheet, middle * 0.62) * (1.0 - storm);
    float3 billowCoord = coord - radial * ((dot(coord, radial) - _RV_Shell.x * _RV_Noise.x) * (0.38 - 0.85 * flat));
    float3 billowUV = reflect(billowCoord.yzx, float3(0.8, -0.6, 0.0)) * (shaped ? 1.92 : 2.63) + (column - 0.55) * float3(0.21, -0.15, 0.18);
    billowUV+=float3(bend,column-0.55,bend)*(shape-0.54)*(shaped ? 0.62 : 1.1);
    float billowMip = log2(max(shaped ? 1.0 : 2.05, projected*_RV_Noise.x*(shaped ? 205 : 228)));
    float billows = tex3Dlod(_RV_ShapeTex,float4(billowUV,billowMip)).r;
    float resolved = fade.x * (1.0-smoothstep(0.065,0.24,footprint * _RV_Noise.x));
    // Broad shoulders carry smaller rounded lobes. Their intersections
    // form a rim without filling the gaps with a transparent noise halo.
    float crest = smoothstep(0.14, 0.68, height);
    // Smaller turrets sit on the parent shoulders. One filtered lookup
    // supplies both a convex silhouette and variation on the sunlit face.
    float crownWeight = growing * crest * resolved * (1-smoothstep(0.009,0.048,projected*_RV_Noise.x));
    UNITY_BRANCH if (crownWeight > 0.005)
    {
        float3 turretUV = reflect(rotated.zxy,axis)*3.72 + lattice.yzx*0.38
                        + float3(0.31,0.74,-0.52)*(billows-0.55);
        float turretMip = log2(max(1.35,projected*_RV_Noise.x*470));
        float turret = tex3Dlod(_RV_ShapeTex,float4(turretUV,turretMip)).r;
        float support = smoothstep(0.33,0.63,parent + 0.28*(billows-0.5));
        billows += (turret-0.54)*crownWeight*support*0.63;
    }
    float lobes = (billows - 0.55) * (0.49 + crest * 0.74) * (1.0 - flat * 0.48);
    // Secondary convex lobes survive in the valleys of the parent billow.
    lobes += crest * 0.13 * smoothstep(0.60, 0.77, billows);
    // Keep fine lobes attached to a parent mass instead of letting isolated
    // maxima become freestanding beads. Filter in cloud space, not on screen.
    if (shaped) lobes *= (0.30 + 0.72 * smoothstep(0.35, 0.65, parent)) *
        (1 - smoothstep(0.022, 0.095, projected * _RV_Noise.x));
    shape = lerp(0.56, shape + lobes * resolved, resolved);

    float base = smoothstep(0.0, 0.19, height + (billows-0.55)*0.16*resolved);
    float cap = 1.0 - smoothstep(0.42 + 0.17 * tower, 1.0, height);
    float shoulder = smoothstep(0.06,0.42,height)*(1-smoothstep(0.46,0.87,height));
    shape += growing * (0.064*shoulder - 0.13*crest*(1-dome)) * resolved;
    float level = lerp(0.84, 0.255, cover) + 0.18 * (0.55 - column);
    level += trough * 0.76;
    if (_RV_Morphology > 0.5)
    {
        // Stable sheets damp the small lobes; stratocumulus breaks the
        // sheet into cells. Deep convection spreads out under the inversion.
        float anvil = max(storm*0.68,capSpread) * smoothstep(0.62, 0.81, height);
        float smoothDeck = max(sheet, anvil);
        shape = lerp(shape, 0.56 + 0.24 * (column - 0.55), 0.66 * smoothDeck);
        level += cellsWeight * (0.05 + (0.21+0.44*middle) * (0.55 - billows));
        level += capSpread * (1-anvil) * (1-storm) * 0.28;
        level -= 0.078 * sheet + 0.10 * rainDeck + 0.23 * anvil;
        level -= 0.068 * smoothstep(0.32, 0.62, cover);
        cap = lerp(cap, 1 - smoothstep(0.76, 1, height), max(smoothDeck, storm));
    }
    // Warm, dry air entrains at the margins. A weak column can open
    // all the way down to cloud base. Retain the continuous rain sheet
    // in strongly forced weather. Use one field for eye and light rays.
    float plume = smoothstep(-0.13,0.13,cells3D.x+0.48*(column-0.55)+0.14*bend);
    float broken = cells3D.w * resolved * (1-0.85*max(storm,rainDeck));
    float rounded = 0.55 + 0.28*cells3D.x + 0.92*cells3D.y + 0.61*cells3D.z;
    shape = lerp(shape,rounded,cells3D.w * (0.27+0.41*crest) * resolved);
    level += broken * (0.040 + (1-plume)*(0.24+0.11*crest) - 0.28*cells3D.z);
    float d = shape - level - 0.61 * (1.0 - base * cap);
    float width = pixelSpan * _RV_Noise.y;
    // At resolved scales the secondary cells also modulate the cloud
    // interior, so shafts and cavities remain visible on the lit face.
    // Interior billows stay broad. High-frequency modulation of the face
    // reads as grain once the silhouette is already resolved.
    d += (billows-0.52)*(shaped ? lerp(0.118,0.046,flat) : 0.10)*resolved;
    bool edgeDetail = detailed && pixelSpan > 0.0 && width < 0.062 && _RV_CovSize.z > 0.0;
    // Detail can add density as well as carve it. Fade the displacement
    // before the coarse reject so that the reject plane never becomes visible.
    if (d <= (detailed ? -0.055 : 0.0)) return 0.0;
    float wisps = 0.0;
    if (d < 0.52 && _RV_March.z > 0.5)
    {
        // Erode the outer shell. Keep the expected loss constant as individual
        // scales become subpixel, so zooming out does not erase the cloud.
        float carve = 0.18;
        // Rows deep in a billow have no rim or fray contribution.
        // Keep the mean erosion and interval integral outside this branch.
        UNITY_BRANCH if (detailed && d < 0.18)
        {
            float contour=1-smoothstep(0.04,0.23,abs(d-0.035));
            float detailSpan=(shaped && pixelSpan>0 ? max(pixelSpan,0.17*footprint) : projected)*_RV_Noise.y;
            float rim = contour * (1.0 - smoothstep(0.02, 0.16, d));
            float gate = fade.y * smoothstep(-0.055,0.074,d) * rim;
            if (shaped) gate *= (0.28 + 0.72 * contour) * (1 - smoothstep(0.012, 0.060, detailSpan));
            bool fray = edgeDetail && d > -0.038;
            UNITY_BRANCH if (gate > 0 || fray)
            {
                float3 uv = p * _RV_Noise.y + _RV_Offset.xyz * 2.7 + float3(shape, column, bend) * 0.47;
                uv += shear * (_RV_Noise.y / max(_RV_Noise.x, 1e-4));
                float rolls = tex3Dlod(_RV_DetailTex,float4(uv,log2(max(1,72*detailSpan)))).r-0.46;
                float fineWeight = (1-smoothstep(0.010,0.048,detailSpan))*contour;
                float fine = 0.0;
                if (fineWeight > 0.0)
                {
                    float3 fineUV = reflect(uv.zxy, axis) * 4.16 + rolls * 0.44;
                    fineUV+=float3(column-0.55,bend,rolls)*1.35;
                    fine = tex3Dlod(_RV_DetailTex,float4(fineUV,log2(max(1,240*detailSpan)))).r-0.46;
                }
                if (fray)
                    wisps = Fray(uv, rolls, fine, d, width) * _RV_CovSize.z * (shaped ? 0.62 : 0.24);
                float curls = rolls * 0.78 + fine * (0.36 * fineWeight);
                float cells=(rolls*0.34+fine*(0.28*fineWeight))*gate;
                d += cells*(0.70+0.30*crest)*(1-smoothstep(0.16,0.34,d));
                carve += lerp(curls, -curls, smoothstep(0.0, 0.22, height)) * gate;
            }
        }
        d -= max(carve, 0.0) * _RV_Noise.z * saturate(1.0 - d / 0.35);
    }
    // Integrate narrow transitions over the sample footprint, particularly
    // for the last, wide solar intervals. Keep resolved silhouettes steep.
    float widthD = min(0.07, projected*_RV_Noise.y*0.25);
    float edge = (shaped ? 0.018 : 0.014) + widthD + 0.044*broken;
    float body = smoothstep(0.0, edge, d);
    if (spacing > 1e-5)
    {
        // Average the density ramp over the unresolved variation in a view
        // interval. The filter reaches to both sides of the original edge.
        float climb = abs(dot(dir, p / max(r, 1e-4))) * spacing;
        float heightStep = climb / max(_RV_Shell.y - _RV_Shell.x, 1e-4);
        float width = min(0.29, heightStep * 2.6 + spacing * _RV_Noise.x * 0.70);
        if (width > edge * 0.25)
        {
            float2 x = (d + float2(-0.5, 0.5) * width) / edge;
            float2 u = saturate(x);
            // Integral of smoothstep with constant extension past either endpoint.
            float2 area = u*u*u*(1.0 - 0.5*u) + max(x - 1.0, 0.0);
            body = saturate((area.y - area.x) * edge / width);
        }
    }
    body *= 0.36 + 0.64*smoothstep(0.007, 0.14, d);
    float extinction = 1 - 0.29 * sheet + 0.49 * rainDeck + 0.26 * storm - 0.23*middle;
    // Let light and background colour through the fringe before it
    // reaches the optically thick core. A thin cloud can stay translucent.
    float core = smoothstep(0.018,0.28,d);
    extinction *= 1-broken*(0.62-0.33*core-0.13*plume);
    float density = max(wisps, body) * base * smoothstep(MinimumDensityCover, 0.40, cover) * extinction;
    if (density <= 0) return 0;
    // Hair only mottles the rim. A strong multiply turns thin cloud into
    // bright and dark columns, which reads as a stretched shaft.
    float hair = HairFilament(p, max(pixelSpan, footprint * 0.22));
    float shell = smoothstep(-0.01, 0.035, d) * (1.0 - smoothstep(0.10, 0.28, d));
    return density * (1.0 + hair * (0.22 + 0.40 * shell));
}

// A column chart cannot describe an individual rising parcel. Sample it at
// a slightly different position up the flank of a cloud. Use the same field
// for the eye and shadow marches. The base stays anchored to the rain map.
float3 ParcelPosition(float3 p, float h, float footprint)
{
    float span = footprint*_RV_Noise.x;
    UNITY_BRANCH if (_RV_NativeDeck > 0 && span < 0.10)
    {
        float3 uv = p * (_RV_Noise.x*1.17) + _RV_Offset.zxy;
        float3 curl = tex3Dlod(_RV_DetailTex,float4(uv,log2(max(2.2,span*76)))).rgb-0.46;
        float strength = (0.09+0.28*smoothstep(0.03,0.48,h))*(1-smoothstep(0.03,0.10,span));
        return p + curl*(strength/_RV_Noise.x);
    }
    return p;
}

float RegionalDensity(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan,
                      float spacing, float3 dir, float h, float projectedKm)
{
    float3 parcel = ParcelPosition(p,h,footprint);
    float2 weather = LayerWeather(normalize(parcel), projectedKm / r, _RV_NativeDeck*0.105/(_RV_Noise.x*r));
    // Liquid, lenticular, ice and mean-column density are all zero below
    // MinimumDensityCover. Cloud streets amplify coverage by at most 1.27.
    UNITY_BRANCH if (weather.x <= MinimumDensityCover / 1.272) return 0;
    // Once a pixel spans several lobes, use the mean column. Its cover
    // starts at 0.23. Mixed intervals still need the lower resolved cutoff.
    float span = max(pixelSpan, footprint * 0.54) * _RV_Noise.x;
    float stepSpan = spacing / max(_RV_Shell.y - _RV_Shell.x, 1e-4);
    float stepBlend = smoothstep(0.06, 0.28, stepSpan);
    float blend = _RV_NativeDeck > 0 ? max(smoothstep(0.005,0.026,span),stepBlend)
                : _RV_Stream.x > 0 ? max(smoothstep(0.003, 0.018, span), stepBlend)
                : _RV_Morphology > 0 ? max(smoothstep(0.005, 0.030, span), stepBlend) : 0;
    float cutoff = blend >= 1 ? 0.23 : MinimumDensityCover;
    float rows = 0;
    if (_RV_Stream.x > 0.5)
    {
        float wind = saturate(abs(_RV_Stream.y)) * ZonalWeight(p / r);
        rows = wind * (1.0 - smoothstep(0.42, 0.80, weather.x));
        // Stable boundary layers can sustain rolls. Growing towers break
        // their alignment. Preserve the original upper bound on coverage.
        if (_RV_Morphology < 1.5 && _RV_Stream.w <= 0)
            rows *= (0.84 - 0.36*smoothstep(0.26,0.75,weather.y)) *
                (1-_RV_NativeDeck*smoothstep(0.12,0.55,weather.y+0.25*weather.x));
    }
    // Even the brightest street can only multiply cover by 1 + 0.27*rows.
    // Leave rounding room before skipping the warp and five street taps.
    UNITY_BRANCH if (weather.x * (1.0 + 0.272 * rows) <= cutoff - 1e-6) return 0;
    rows *= 1-smoothstep(0.025,0.13,projectedKm*_RV_Noise.x);
    float3 windWarp = WindWarp(p,projectedKm);
    UNITY_BRANCH if (rows > 0)
    {
        float street = WindStreet(parcel, windWarp, projectedKm);
        float row = smoothstep(0.34, 0.62, street);
        weather.x = saturate(weather.x * lerp(1.0, 0.22 + 1.05 * row, rows));
    }
    UNITY_BRANCH if (weather.x <= cutoff) return 0;

    float4 cells3D = CumulusCells(p,r,weather,span,windWarp);
    float mean = 0;
    if (blend > 0)
    {
        float cover = smoothstep(0.23, 1.0, weather.x);
        float development = smoothstep(0.14, 0.87, weather.y);
        float top = 0.28 + 0.43 * development + 0.28 * cover;
        // Keep mesoscale folds even when the individual billows disappear.
        // The rim factor is zero outside the existing cloud and at its core.
        float rim = 4*cover*(1-cover);
        if (cover>0.001)
        {
            // Stretch the field around the rotation axis rather than
            // scaling a fixed world X/Z axis. Independent, oblique scales
            // bend the streamlines and prevent identical rows of puffs.
            float3 q = p * _RV_Noise.x + windWarp;
            float3 front = q.zxy*float3(0.14,0.071,0.164) + _RV_Offset.xyz;
            float lod = log2(max(2.5,projectedKm*_RV_Noise.x*26));
            if (_RV_Stream.x > 0)
            {
                float stretch = abs(_RV_Stream.y)*(1-0.7*_RV_Stream.z);
                // Retain crosswind structure in the unresolved liquid column.
                if (_RV_Morphology < 1.5 && _RV_Stream.w <= 0)
                    stretch *= lerp(0.60,0.43,development);
                float bend = tex3Dlod(_RV_DetailTex,float4(q*0.103+_RV_Offset.zxy,max(1.6,lod-1.9))).r-0.46;
                float3 uvw = q*lerp(float3(0.23,0.23,0.23),float3(0.071,0.34,0.071),stretch);
                uvw.y += bend*0.72 + 0.16*sin(dot(q,float3(0.41,0.24,-0.53))+_RV_Offset.x);
                front = reflect(uvw,float3(0.36,0.48,0.8))+_RV_Offset.xyz+bend*float3(0.35,-0.17,0.4);
            }
            float fold = tex3Dlod(_RV_ShapeTex,float4(front,lod)).r-0.55;
            // Keep some rounded shoulders at the transition to an averaged
            // column. Make the displacement depend on height as well as UV.
            UNITY_BRANCH if (_RV_NativeDeck > 0 && span < 0.09)
            {
                float3 flank = reflect(q.yzx,float3(0.36,0.48,0.8))*0.84 + _RV_Offset.zxy;
                float clump = tex3Dlod(_RV_ShapeTex,float4(flank,log2(max(2.0,span*110)))).r-0.55;
                fold += clump*(0.42+0.45*development)*(1-smoothstep(0.03,0.09,span));
            }
            // Rise and erosion must survive inside opaque banks, where
            // the edge mask tends to zero. Keep a separate, slower summit
            // field when a single pixel already covers several small tufts.
            UNITY_BRANCH if (_RV_NativeDeck>0 && projectedKm*_RV_Noise.x<0.88)
            {
                float3 ridgeUV=reflect(q.yzx*0.107,float3(0.36,0.48,0.8))+_RV_Offset.zxy;
                float ridge=tex3Dlod(_RV_ShapeTex,float4(ridgeUV,max(1.8,lod-0.83))).r-0.54;
                float weight=1-smoothstep(0.24,0.88,projectedKm*_RV_Noise.x);
                float relief=clamp(ridge*0.56+fold*0.24,-0.23,0.22)*weight;
                top+=relief*(0.43+0.52*development)-0.045*weight*cover;
                cover=saturate(cover+rim*0.34*relief);
            }
            fold *= 1-0.68*cells3D.w;
            cover = saturate(cover+rim*0.78*fold);
            top = CloudCrown(clamp(top+(rim*0.21+0.38)*fold,0.19,1), fold);
            cover *= saturate(0.91+fold*0.7);
        }
        top = CumulusCeiling(top,cells3D);
        cover *= saturate(1+cells3D.w*(cells3D.x+cells3D.y)*smoothstep(0.08,0.44,h));
        float profile = smoothstep(0.04, 0.18, h) * (1 - smoothstep(top * 0.6, top, h));
        mean = profile * cover * (0.08 + 0.19 * cover);
        if (_RV_Morphology > 1.5)
            mean = (1 - smoothstep(0.08, 0.4, abs(h - 0.54))) * cover * (0.18 + development * 0.24);
        if (blend >= 1) return mean;
    }
    return lerp(ResolvedDensity(p,r,footprint,fade,detailed,pixelSpan,h,weather,spacing,dir,windWarp,cells3D),mean,blend);
}

// Only rays near an active eyewall need a deeper march. The ordinary cloud
// layer retains its own physical bounds, profile and sampling density.
float4 _RV_Storm; // count, extra headroom km, planet scale, inflow ratio
float4 _RV_Walls[6], _RV_WallData[6];

float StormRayBounds(float3 origin, float3 dir, out float bottom)
{
    bottom = _RV_Shell.x;
    float reach = 0;
    UNITY_BRANCH if (_RV_Storm.x > 0)
    {
        float3 o = mul((float3x3)_RV_WorldToLayer,origin);
        float3 d = mul((float3x3)_RV_WorldToLayer,dir);
        UNITY_LOOP for (int i=0; i<(int)_RV_Storm.x; i++)
        {
            float3 v = _RV_Walls[i].xyz * (6381*_RV_Storm.z) - o;
            float3 gap = v - d * max(0,dot(v,d));
            float rm = _RV_WallData[i].x * (6371*_RV_Storm.z);
            float gapKm = length(gap);
            reach = max(reach,1-smoothstep(3.2*rm+12*_RV_Storm.z,4.5*rm+28*_RV_Storm.z,gapKm));
            // Allow for the 10 km offset of the tower centre above the sea.
            // A ray missing the outermost rainband keeps its normal base.
            float low = (1-smoothstep(636*_RV_Storm.z,710*_RV_Storm.z,gapKm))*smoothstep(18,21,_RV_Walls[i].w);
            bottom = min(bottom,lerp(_RV_Shell.x,6371.12*_RV_Storm.z,low));
        }
    }
    return _RV_Shell.y + _RV_Storm.y*reach;
}

// x tower extinction, y surviving background, z exposed upper cloud.
// Use angular distance to the track itself, independent of UVs, weather
// atlas resolution, camera zoom, near parcel rotation and chart refresh.
float3 StormColumn(float3 p, float r, float footprint)
{
    float3 result = float3(0,1,0);
    float3 up = p/r;
    float km = (r - 6371*_RV_Storm.z)/_RV_Storm.z;
    bool low = km>0.12 && km<2.75;
    UNITY_LOOP for (int i=0; i<(int)_RV_Storm.x; i++)
    {
        float4 c = _RV_Walls[i];
        float4 data = _RV_WallData[i];
        float3 delta = up-c.xyz;
        float rr = dot(delta,delta);
        bool innerBand = rr <= 9*data.x*data.x;
        // Skip the additional texture work outside the low, humid inflow.
        if (!innerBand && (!low || rr >= 0.0095)) continue;

        float ring = sqrt(rr)/data.x;
        float maturity = smoothstep(18,39,c.w);
        float power = smoothstep(31,56,c.w);
        float spin;
        float track = CycloneTrack(delta,c.xyz,data,rr,_RV_Storm.w,spin);
        float radiusKm = 6371*data.x;
        ring = CycloneRing(ring,spin,data,footprint/(_RV_Storm.z*radiusKm));
        // Broken updrafts rise along the inflowing rainbands. The wall
        // opens towards the tropopause, with a continuous sloping rim and
        // scattered overshoots above the central dense overcast.
        float lift = 0.5+0.5*cos(3*track+0.54*sin(5*track));
        UNITY_BRANCH if (low && rr<0.0095 && ring>0.36)
        {
            // Fractus in the moist inflow. The track bends the banks into
            // spirals, with smaller gaps between the ragged cloud bases.
            // Use storm-relative kilometres for both the view and shadow.
            float spanKm = footprint/_RV_Storm.z;
            float3 bank = delta*6371 + up*(1.6*km) + data.y*float3(43,15,-32);
            float4 roll = tex3Dlod(_RV_DetailTex,float4(bank*0.058+data.z,log2(max(1,spanKm*3))));
            float3 cell = bank.yzx + (roll.rgb-0.46)*2.1;
            float fleck = tex3Dlod(_RV_ShapeTex,float4(cell*0.26+data.z,log2(max(1,spanKm*23)))).r;
            float humidity = 0.54*lift + 0.25*power + 1.45*(roll.a-0.68) + 1.20*(fleck-0.55);
            float baseKm = lerp(0.90,0.14,smoothstep(-0.08,0.98,humidity))
                + 0.24*abs(roll.g-0.46) + 0.12*abs(fleck-0.55);
            float topKm = 1.36 + 1.39*saturate(humidity+0.55*(roll.g-0.46))
                - 0.50*abs(roll.b-0.46) - 0.19*abs(fleck-0.55);
            float ragged = smoothstep(baseKm,baseKm+0.32,km)*(1-smoothstep(topKm-0.64,topKm,km));
            float band = smoothstep(0.36,0.88,ring)*(1-smoothstep(0.0019,0.0095,rr));
            float scud = ragged*band*smoothstep(0.27,0.82,humidity);
            result.x = max(result.x,maturity*scud*0.46);
        }
        if (!innerBand) continue;
        float eruption = smoothstep(0.37,0.97,0.70*lift+0.30*cos(7*spin+data.z*9));
        float shield = 1-smoothstep(1.38,2.96,ring);
        // Grow the low deck continuously into a dense anvil. Stronger
        // turrets overshoot the broad top within the 20 km ray bound.
        float tower = 12.6+3.8*power+3.6*power*eruption;
        float ceiling = lerp(5.2,tower,shield);
        float height = saturate(km/ceiling);
        float level = smoothstep(0.0,1.0,height);
        float inner = 0.50 + min(0.26,9/radiusKm)*level;
        float width = max(0.92,0.52*footprint/_RV_Storm.z)/radiusKm;
        // A low, broken stratus floor is still visible below the clear eye.
        float floorCover = 1-smoothstep(1.7,3.0,km);
        float clear = 1-smoothstep(inner-width,inner+width,ring);
        result.y = min(result.y,1-maturity*clear);
        if (km>min(20,ceiling+2.5) || (ring<inner-width-0.10 && floorCover<=0)) continue;
        // Resolve several overlapping banks inside each band. Use a coarse
        // column to vary the summit, then independent rounded cells and
        // smaller erosion on the exposed surface. All repeats are local km.
        const float3 axis = float3(0.36,0.48,0.8);
        float3 column = delta*6371;
        float3 q = column + up*(km*0.85);
        float span = footprint/_RV_Storm.z;
        float lod = log2(max(1,span*1.4));
        float4 cluster = tex3Dlod(_RV_DetailTex,float4(column*0.017+data.z,lod));
        float3 warped = q + (cluster.rgb-0.46)*2.7;
        float4 head = tex3Dlod(_RV_DetailTex,float4(reflect(warped.zxy,axis)*0.041+data.z,lod+0.4));
        float4 tuft = tex3Dlod(_RV_DetailTex,float4(warped.yzx*0.135+data.z,log2(max(1,span*7))));
        float ripple = tex3Dlod(_RV_ShapeTex,float4(q*0.245+data.z,log2(max(1.4,span*24)))).r;
        float billow = (head.a-0.68)*1.30+(tuft.a-0.68)*0.69+(ripple-0.55)*0.44;
        float relief = clamp(billow + (cluster.a-0.68)*0.55,-1,1);
        float edge = ring-inner + (2.6*relief+0.41*(lift-0.5))/radiusKm;
        float wall = smoothstep(-width,width*1.7,edge);
        float summit = min(20,ceiling-0.68+2.8*(cluster.a-0.68)+2.2*billow);
        float cap = 1-smoothstep(summit-2.6,summit,km);
        float profile = smoothstep(0.75,2.6,km)*cap;
        float cells = smoothstep(-0.57,0.49,relief+0.17*lift);
        // Patchy marine cloud below the inversion, with open water visible
        // between the banks. Do not extend background cumulus into the eye.
        float floorTop = 2.0+1.20*relief+1.55*(cluster.g-0.46);
        float patches = smoothstep(0.04,0.54,relief+1.16*(cluster.r-0.46));
        float skirt = floorCover*clear*patches*(1-smoothstep(floorTop-0.45,floorTop,km))
            *smoothstep(1.28,1.60,km)*0.48;
        float core = wall*shield*profile*(0.18+0.68*cells);
        result.z = max(result.z,maturity*wall*shield*smoothstep(4.5,10.5,km));
        result.x = max(result.x,maturity*max(skirt,core));
    }
    return result;
}

float DeckDensity(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan,
              float spacing, float3 dir)
{
    float h = (r - _RV_Shell.x) / (_RV_Shell.y - _RV_Shell.x);
    if (h <= 0 || h >= 1) return 0;
    // The ray bound includes headroom, but profiles retain their original
    // base, inversion level and thickness in physical space.
    h *= 1 + _RV_Crown;
    float oblique = dot(dir,dir)>0.5 ? max(0.22,abs(dot(p/r,dir))) : 1;
    float projectedKm = max(footprint,pixelSpan / oblique);
    float liquid = _RV_ParcelRotation.z;
    float local = 0;
    UNITY_BRANCH if (liquid>0)
    {
        float2 air = LayerWeather(p/r,projectedKm/r,0.105/(_RV_Noise.x*r));
        UNITY_BRANCH if (air.x>0.18)
            local = NativeLiquid(p,r,h,air,footprint,pixelSpan,spacing,detailed);
        if (liquid>=1) return local;
    }
    return lerp(RegionalDensity(p,r,footprint,fade,detailed,pixelSpan,spacing,dir,h,projectedKm),local,liquid);
}

float ViewDensity(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan,
              float spacing, float3 dir, out float tower)
{
    tower = 0;
    float base = DeckDensity(p,r,footprint,fade,detailed,pixelSpan,spacing,dir);
    UNITY_BRANCH if (_RV_Storm.x > 0)
    {
        float3 wall = StormColumn(p,r,pixelSpan>0 ? pixelSpan : footprint);
        tower = wall.z;
        return max(base*wall.y,wall.x);
    }
    return base;
}

float Density(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan,
              float spacing, float3 dir)
{
    float unused;
    return ViewDensity(p,r,footprint,fade,detailed,pixelSpan,spacing,dir,unused);
}

// A broad solar interval needs column extinction, not fine visible-edge
// erosion. The nearest sample still uses the full density for local relief.
float RegionalSolarDensity(float3 p, float r, float footprint, float h)
{
    float2 weather = LayerWeather(normalize(ParcelPosition(p,h,footprint)), footprint / r, _RV_NativeDeck*0.105/(_RV_Noise.x*r));
    if (weather.x < 0.16) return 0.0;
    float cover = smoothstep(0.18, 0.82, weather.x);
    float top = CloudCrown(lerp(0.33, 0.98, smoothstep(0.16, 0.90, weather.y)), weather.y - .75);
    // The broad shadow cone can resolve the parent updraft, but not
    // individual turrets. Reuse its anchored centre and the same mip rule.
    float span = footprint * _RV_Noise.x;
    UNITY_BRANCH if (_RV_NativeDeck > 0 && span < 0.42)
    {
        float3 root = (p/r) * (_RV_Shell.x*_RV_Noise.x);
        float3 q0 = reflect(root.zxy,float3(0.36,0.48,0.80))*0.43 + _RV_Offset.zxy;
        float group = tex3Dlod(_RV_DetailTex,float4(q0,log2(max(1.22,span*30)))).a;
        float active = 0.45+0.55*smoothstep(0.12,0.58,weather.y+0.21*weather.x);
        top = CumulusCeiling(top,float4(group-0.68,0,0,active*(1-smoothstep(0.14,0.42,span))));
    }
    float profile = smoothstep(0.03, 0.16, h) * (1.0 - smoothstep(top * 0.62, top, h));
    if (profile <= 0 || cover <= 0) return 0;
    float3 q = p * _RV_Noise.x + _RV_Offset.xyz;
    float lod = log2(max(4.0, footprint * _RV_Noise.x * 91.0));
    float broad = tex3Dlod(_RV_ShapeTex, float4(q, lod)).r;
    return profile * cover * smoothstep(0.35, 0.72, broad + (cover - 0.46) * 0.4);
}

float DeckSolarDensity(float3 p, float r, float footprint)
{
    float h = (r - _RV_Shell.x) / (_RV_Shell.y - _RV_Shell.x);
    if (h <= 0.0 || h >= 1.0) return 0.0;
    h *= 1 + _RV_Crown;
    float liquid = _RV_ParcelRotation.z;
    float local = 0;
    UNITY_BRANCH if (liquid>0)
    {
        float2 air = LayerWeather(p/r,footprint/r,0.105/(_RV_Noise.x*r));
        UNITY_BRANCH if (air.x>0.18)
            local = NativeLiquid(p,r,h,air,footprint,footprint*0.55,0,false);
        if (liquid>=1) return local;
    }
    return lerp(RegionalSolarDensity(p,r,footprint,h),local,liquid);
}

float BroadSolarDensity(float3 p, float r, float footprint)
{
    float base = DeckSolarDensity(p,r,footprint);
    UNITY_BRANCH if (_RV_Storm.x > 0)
    {
        float3 wall = StormColumn(p,r,footprint);
        return max(base*wall.y,wall.x);
    }
    return base;
}

float Density(float3 p, float r, float footprint, float2 fade, bool detailed, float pixelSpan)
{
    return Density(p, r, footprint, fade, detailed, pixelSpan, 0.0, float3(0, 1, 0));
}

// Orthographic solar transmittance in a patch around the camera.
// A whole ray towards the sun has the same UV. Sample this during the
// atmosphere integral, in world space, before compositing the clouds.
sampler2D _RV_ShaftMap;
float _RV_ShaftResolution;
void SolarAxes(out float3 right, out float3 up)
{
    float3 sun = _RA_SunDir.xyz;
    float3 axis = abs(sun.y) < 0.95 ? float3(0,1,0) : float3(1,0,0);
    right = normalize(cross(axis, sun));
    up = cross(sun, right);
}

float SolarSpan()
{
    return clamp((_RV_Shell.y - _RV_Shell.x) * 13.0, 36.0, 128.0);
}

float CloudBeam(float3 p, float r)
{
    if (_RV_Enable.z <= 0.0 || r >= _RV_Shell.y) return 1.0;
    float3 right, up;
    SolarAxes(right, up);
    float3 rel = p - _RA_CamPos.xyz;
    float2 q = float2(dot(right, rel), dot(up, rel)) / SolarSpan();
    float border = 1.0 - smoothstep(0.34, 0.49, max(abs(q.x), abs(q.y)));
    float below = 1.0 - smoothstep(_RV_Shell.x, _RV_Shell.y, r);
    float light = tex2Dlod(_RV_ShaftMap, float4(q + 0.5, 0, 0)).r;
    return lerp(1.0, light, _RV_Enable.z * border * below);
}

// Integrate the coarse density towards the sun for opaque surfaces below the layer.
// Reuse the same sun column for water. Diffuse ground includes skylight,
// while a specular reflection needs the direct beam before that fill.
float VolumeGroundShadow(PlanetRay ray, out float beam)
{
    beam = 1.0;
    if (_RV_Enable.y < 0.5 || !ray.hasSurface) return 1.0;
    float3 surface = ray.origin + ray.dir * ray.surfaceT;
    float radius = length(surface);
    float muSun = dot(surface, _RA_SunDir.xyz) / radius;
    if (radius >= _RV_Shell.y + _RV_Storm.y || muSun <= 0.02) return 1.0;

    float directStrength=_RV_Weight*saturate(_RV_Light.w*4.0)*smoothstep(0.02,0.2,muSun);
    float strength=_RV_Weight*_RV_Light.w*smoothstep(0.02,0.2,muSun) *
        lerp(1.0,0.55,smoothstep(12,110,ray.surfaceT));
    float cached=0, blend=0;
    if (_RV_Enable.z > 0.01 && radius < _RV_Shell.x)
    {
        // The cached beam and long-range integral must share a dawn fade.
        blend=1-smoothstep(0.25,0.36,ray.surfaceT/SolarSpan());
        if(blend>0) cached=(1.0-CloudBeam(surface,radius))/_RV_Enable.z;
        if(blend>=1)
        {
            beam = saturate(1-directStrength*cached);
            return 1.0-strength*cached;
        }
    }
    float entry, exit;
    float rayBase;
    float rayTop = StormRayBounds(surface,_RA_SunDir.xyz,rayBase);
    if (radius >= rayTop) return 1.0;
    RaySphere(surface, _RA_SunDir.xyz, rayTop, entry, exit);
    float start = 0.0;
    if (radius < rayBase)
        RaySphere(surface, _RA_SunDir.xyz, rayBase, entry, start);

    float span = exit - start;
    float3x3 transform = (float3x3)_RV_WorldToLayer;
    float3 origin = mul(transform, surface + _RA_SunDir.xyz * start);
    float3 sun = mul(transform, _RA_SunDir.xyz);
    float footprint = ray.surfaceT * _RA_March.z;
    float shape = saturate(1.5 - footprint * _RV_Noise.x * 6.0);
    // Normalize both integrals by their actual sample count so the manual
    // work limit does not systematically lighten shadows or thin veils.
    int taps = (int)_RV_Step.z;
    float invTaps = rcp(_RV_Step.z);
    float depth = 0.0;
    float filled = 0.0;
    UNITY_LOOP for (int k = 0; k < taps; k++)
    {
        float3 p = origin + sun * (span * (k + 0.5) * invTaps);
        float radiusHere = length(p);
        float weight=TerrainProbe(ray.dir*ray.surfaceT+_RA_SunDir.xyz*
            (start+span*(k+.5)*invTaps),p,radiusHere);
        if(weight<=0) continue;
        float sample = weight*Density(p, radiusHere, footprint, float2(shape, 0.0), false, 0.0);
        depth += sample;
        filled += sample > 0.02 ? 1.0 : 0.0;
        // All contributions are nonnegative. Even the minimum fill factor
        // now transmits less than 0.0001 of the incoming beam.
        if (depth * (_RV_Shell.w * span * invTaps * 0.62) >= 9.22) break;
    }
    float tau = depth * _RV_Shell.w * span * invTaps;
    // Both lighting terms cross the cached shadow boundary together.
    float surfaceTau = tau * lerp(0.62, 1.18, filled * invTaps);
    float opacity = 1.0 - exp(-surfaceTau);
    float blocked = lerp(opacity,cached,blend);
    beam = saturate(1-directStrength*blocked);
    return 1.0 - strength * blocked;
}

float VolumeGroundShadow(PlanetRay ray)
{
    float beam;
    return VolumeGroundShadow(ray, beam);
}

// Sample colour and its distance together so the stand-alone and atmosphere composites
// both reject cloud samples that belong behind the opaque surface.
sampler2D _RV_Buffer0;
sampler2D _RV_Buffer1;

float4 SampleCloudBuffers(float2 uv, PlanetRay ray, out float distance)
{
    float surfaceT = ray.surfaceT;
    float2 moments = tex2Dlod(_RV_Buffer1, float4(uv, 0.0, 0.0)).rg;
    distance = moments.x / max(moments.y, 1e-4);
    // Neighbouring rays can travel tens of km farther than this pixel's
    // ray to sea level. The march already clipped each ray to its own globe.
    // Reproject the filtered centroid onto this ray instead of punching
    // holes in low decks. Actual foreground geometry retains strict depth.
    bool reduced = _RV_CloudBufferSize.z > 1.0;
    // A coarse footprint can straddle the limb well before orbital altitude.
    // Restrict the correction to the analytic globe. A nearer scene surface
    // (vessel, ridge or displaced mesh) still rejects the filtered sample.
    if (reduced && ray.hitGround && surfaceT >= ray.groundT && ray.groundT > 0.002)
        distance = min(distance,max(0,ray.groundT-0.002));
    // A mixed footprint must not switch from all taps to a subset when
    // its mean depth crosses a ridge. Resolve each tap against the same
    // full-resolution surface, on both sides of that crossing.
    UNITY_BRANCH if (reduced && moments.y>1e-4 && ray.geometry &&
        (!ray.hitGround || surfaceT<ray.groundT))
    {
        float2 texel=_RV_CloudBufferSize.xy;
        float2 f=frac(uv/texel-0.5);
        float4 result=float4(0,0,0,1);
        float2 front=0;
        UNITY_UNROLL for(int j=0;j<4;j++)
        {
            float2 corner=float2(j&1,j>>1);
            float2 sampleUV=clamp(uv+(corner-f)*texel,0.5*texel,1-0.5*texel);
            float2 m=tex2Dlod(_RV_Buffer1,float4(sampleUV,0,0)).rg;
            if(m.y<=1e-4 || m.x>=surfaceT*m.y) continue;
            float2 weights=lerp(1-f,f,corner);
            // Fade only on the visible side. Never pull cloud through a solid.
            float contact = min(0.04,0.0015*surfaceT)*m.y;
            float w=weights.x*weights.y*saturate((surfaceT*m.y-m.x)/max(contact,1e-9));
            front+=w*m;
            result+=w*(tex2Dlod(_RV_Buffer0,float4(sampleUV,0,0))-float4(0,0,0,1));
        }
        distance=front.y>1e-4 ? front.x/front.y : 1e20;
        return front.y>1e-4 ? lerp(float4(0,0,0,1),result,_RV_Weight) : float4(0,0,0,1);
    }
    if (moments.y <= 1e-4 || distance >= surfaceT)
    {
        distance = 1e20;
        return float4(0.0, 0.0, 0.0, 1.0);
    }
    float4 centre = tex2Dlod(_RV_Buffer0, float4(uv, 0.0, 0.0));
    const float4 clearCloud = float4(0, 0, 0, 1);
    // At orbital scale bilinear reconstruction already spans multiple
    // cloud systems. Four more depth-dependent taps add a moving grid.
    float reconstruction = 1.0 - smoothstep(0.045, 0.12, (ray.originRadius - _RA_Radii.x) / _RA_Radii.x);
    reconstruction *= smoothstep(1.25, 2.0, _RV_CloudBufferSize.z);
    if (!reduced || reconstruction <= 0.0) return lerp(clearCloud, centre, _RV_Weight);
    // The buffer may round down at odd target sizes. Use its actual texel size,
    // including on paths which do not bind a cloud shadow caster.
    float2 texel = _RV_CloudBufferSize.xy;
    float tapWeight = reconstruction * (_RV_CloudBufferSize.z > 2.5 ? 0.20 : 0.11);
    float4 sum = centre;
    float weight = 1.0;
    float2 offset[4] = { float2(texel.x, 0), float2(-texel.x, 0), float2(0, texel.y), float2(0, -texel.y) };
    UNITY_UNROLL for (int k = 0; k < 4; k++)
    {
        float2 tap = uv + offset[k];
        float2 side = tex2Dlod(_RV_Buffer1, float4(tap, 0.0, 0.0)).rg;
        float sideT = side.x / max(side.y, 1e-4);
        if (side.y <= 1e-4 || sideT >= surfaceT) continue;
        float separation = abs(sideT - distance) / (0.18 + 0.04 * distance);
        if (separation >= 1.0) continue;
        float4 sideCloud = tex2Dlod(_RV_Buffer0, float4(tap, 0.0, 0.0));
        // Do not average across a silhouette. That is what turns a hard
        // edge back into a soft leaf.
        float contribution = tapWeight * (1.0 - smoothstep(0.6, 1.0, separation)) *
            (1.0 - smoothstep(0.06, 0.10, abs(sideCloud.a - centre.a)));
        sum += sideCloud * contribution;
        weight += contribution;
    }
    return lerp(clearCloud, sum / weight, _RV_Weight);
}

#endif
