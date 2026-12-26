namespace RetroAmp.App.Visualization;

/// <summary>
/// HLSL sources for the Crystal Nexus visualization (WP F): one vertex stage (fullscreen
/// triangle, mirrors AuroraVisual) and one fragment stage that branches on the variant
/// selector into four built-in looks sharing a common utility set (noise, palettes, dither,
/// vignette). Compiled by the system d3dcompiler via <see cref="GpuBackend.CompileShader"/>.
///
/// Each D3D stage compiles separately, so the shared VSOut struct is defined in both stages
/// (same constraint as AuroraVisual). The Params cbuffer is declared only in the fragment
/// stage — the vertex stage neither reads nor binds it.
/// </summary>
internal static class CrystalNexusShaders
{
    public const string Vertex = """
struct VSIn { float4 pos : POSITION; };
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.pos = i.pos;
    o.uv = i.pos.xy * float2(0.5, -0.5) + 0.5;
    return o;
}
""";

    public const string Fragment = """
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

cbuffer Params : register(b0)
{
    float4 u0; // x = time (s), y = bass, z = level, w = treble
    float4 u1; // x = beat, y = aspect (w/h), z = variant, w = mid
    float4 u2; // spectrum bands 0..3   (downsampled 64 -> 16, low -> high)
    float4 u3; // spectrum bands 4..7
    float4 u4; // spectrum bands 8..11
    float4 u5; // spectrum bands 12..15
    float4 u6; // x = beat age (s), y = drive (smoothed energy)
};

// ---------------------------------------------------------------- utilities

float hash12(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float hash11(float p)  { return frac(sin(p * 127.1) * 43758.5453); }
float2 hash22(float2 p)
{
    return frac(sin(float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)))) * 43758.5453);
}
float2 rot2(float2 p, float a) { float s = sin(a), c = cos(a); return float2(c * p.x - s * p.y, s * p.x + c * p.y); }

float vnoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash12(i), b = hash12(i + float2(1, 0));
    float c = hash12(i + float2(0, 1)), d = hash12(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}
float fbm(float2 p)
{
    float v = 0.0, a = 0.5;
    for (int k = 0; k < 4; k++) { v += a * vnoise(p); p = p * 2.03 + 17.1; a *= 0.5; }
    return v;
}
// Inigo Quilez cosine palette.
float3 pal(float t, float3 a, float3 b, float3 c, float3 d) { return a + b * cos(6.28318 * (c * t + d)); }
// Rough rainbow for dispersion flares.
float3 spectral(float t) { return 0.5 + 0.5 * cos(6.28318 * (t + float3(0.0, 0.33, 0.67))); }
float lum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

// Voronoi crackle: nearest/second-nearest feature points on a jittered grid.
// edge = d2-d1 (0 on cell boundaries -> filament lines), near = d1 (node proximity).
void Voronoi(float2 p, float cell, out float edge, out float near, out float cellHash, out float2 nearOff)
{
    float2 ip = floor(p / cell);
    float d1 = 1e10, d2 = 1e10;
    nearOff = float2(0, 0); cellHash = 0.0;
    for (int oy = -1; oy <= 1; oy++)
    for (int ox = -1; ox <= 1; ox++)
    {
        float2 cellId = ip + float2(ox, oy);
        float2 fp = (cellId + hash22(cellId)) * cell;
        float d = distance(p, fp);
        if (d < d1) { d2 = d1; d1 = d; nearOff = fp - p; cellHash = hash12(cellId * 1.37 + 11.1); }
        else if (d < d2) { d2 = d; }
    }
    edge = d2 - d1;
    near = d1;
}

// Expanding shockwave ring from the core, driven by the beat age.
float Shockwave(float radial, float beatAge, float speed, float width)
{
    float r = beatAge * speed;
    float x = (radial - r) / width;
    return exp(-x * x) * exp(-beatAge * 2.2);
}

// ---------------------------------------------------------------- look 0: signature «crystalline nexus»
// Faceted crystal nodes joined by refractive light filaments; dense dominant core, arms of
// network radiating outward, prismatic dispersion flares at peaks. (Concept frame B3.)
float3 LookSignature(float2 p, float t, float bass, float level, float treble,
                     float beat, float mid, float beatAge, float drive)
{
    float radial = length(p);
    float breath = 0.5 + 0.5 * sin(t * 0.55);
    float scale = 1.0 + 0.05 * breath + 0.12 * bass + 0.05 * drive;
    float2 q = p / scale;

    // Near-black indigo ground with a faint nebula.
    float3 col = lerp(float3(0.016, 0.018, 0.038), float3(0.004, 0.005, 0.013), saturate(radial * 0.62));
    col += fbm(q * 1.4 + float2(t * 0.02, -t * 0.015)) * float3(0.03, 0.03, 0.07) * (0.25 + 0.6 * level);

    // Crystal network: voronoi cell edges are the refractive filaments, cell centres the nodes.
    float edge, near, cellHash; float2 nearOff;
    Voronoi(q, 0.46, edge, near, cellHash, nearOff);

    // Light pulses travel outward along the filaments (speed rides the energy/drive).
    float pulseSpeed = 1.2 + 2.6 * drive;
    float travel = 0.5 + 0.5 * sin(radial * 6.0 - t * pulseSpeed + cellHash * 6.2831);
    float filament = exp(-edge * (26.0 - 8.0 * mid));
    filament *= 0.35 + 0.65 * travel;
    filament *= 0.5 + 0.9 * mid;

    // Node ignition: per-cell firing gated by the mid envelope + a slow sequence.
    float fire = smoothstep(0.75, 1.0, 0.5 + 0.5 * sin(t * (1.5 + 3.0 * mid) + cellHash * 40.0));
    float node = exp(-near * near * 90.0) * (0.4 + 0.9 * fire) * (0.5 + 0.8 * mid);

    // Cool white / electric blue / violet facet palette; prismatic dispersion at peaks.
    float3 cool = lerp(float3(0.55, 0.75, 1.0), float3(0.62, 0.45, 1.0), cellHash);
    float peak = saturate(beat * 1.2 + treble * 0.8);
    float3 filCol = cool * filament * (0.8 + 0.6 * level);
    filCol += spectral(edge * 8.0 + cellHash * 3.0 + t * 0.2) * filament * peak * 0.8; // dispersion fringes
    col += filCol * 0.9;
    col += cool * node * 1.1;
    col += spectral(cellHash * 5.0 + t) * node * peak * 0.5;

    // Dominant faceted core (the focal hierarchy B3 lacked): hex crystal + inner flare.
    float coreR = 0.16 + 0.05 * bass + 0.03 * breath;
    float2 cp = rot2(p, t * 0.1);
    // hexagonal SDF-ish radius
    float ha = atan2(cp.y, cp.x);
    float hexR = coreR / cos(floor(0.5 + ha / 1.0472) * 1.0472 - ha);
    float coreEdge = abs(length(cp) - hexR);
    float core = exp(-coreEdge * 60.0) * (1.2 + 2.0 * bass + 1.5 * beat);
    float coreGlow = exp(-length(p) * (7.0 - 3.0 * bass)) * (0.5 + 1.4 * bass + 0.8 * beat);
    col += float3(0.85, 0.92, 1.0) * core;
    col += lerp(float3(0.5, 0.7, 1.0), float3(0.8, 0.6, 1.0), 0.5 + 0.5 * sin(t)) * coreGlow;
    col += spectral(atan2(cp.y, cp.x) * 0.5 + t * 0.3) * core * 0.4; // prismatic core rim

    // Beat shockwave from the core.
    col += float3(0.6, 0.8, 1.0) * Shockwave(radial, beatAge, 1.6, 0.05) * (0.6 + 0.8 * beat);

    // Treble sparks: soft round glints at jittered grid positions (not blocky full cells).
    float2 sg = q * 22.0;
    float2 sid = floor(sg);
    float2 sfrac = frac(sg);
    float2 sp = 0.2 + 0.6 * float2(hash12(sid + 1.0), hash12(sid + 2.0));
    float sd2 = length(sfrac - sp);
    float stw = 0.5 + 0.5 * sin(t * (3.0 + 6.0 * hash12(sid + 3.0)) + hash12(sid) * 40.0);
    float spark = exp(-sd2 * sd2 * 130.0) * stw * step(0.5, hash12(sid + 7.0)) * treble;
    col += float3(0.8, 0.9, 1.0) * spark * 1.6;

    // Radial falloff keeps a dense centre and lets the network fade at the edges.
    col *= 0.55 + 0.45 * exp(-radial * 0.55);
    return col;
}

// ---------------------------------------------------------------- look 1: «nexus energy»
// Living neural network: white-hot core hub, warm gold + magenta-violet halo, hair-like
// starburst filaments to a distributed node mesh, bokeh depth, particle bursts. (A1/A3.)
float3 LookNexusEnergy(float2 p, float t, float bass, float level, float treble,
                       float beat, float mid, float beatAge, float drive)
{
    float radial = length(p);
    float ang = atan2(p.y, p.x);
    // Slight rotational drift + asymmetric swirl so it is not generic radial.
    float drift = t * 0.06;
    float2 q = rot2(p, drift);
    q += 0.15 * radial * float2(sin(t * 0.3), cos(t * 0.23)); // directional flow

    // Black ground with a faint warm-cool nebula.
    float3 col = lerp(float3(0.020, 0.014, 0.030), float3(0.005, 0.004, 0.010), saturate(radial * 0.6));
    col += fbm(q * 1.8 - float2(t * 0.03, 0.0)) * float3(0.05, 0.03, 0.06) * (0.3 + 0.6 * level);

    // Starburst filaments: many hair-like arms from the core, each with a node at its tip.
    float armCount = 14.0;
    float fil = 0.0, nodeGlow = 0.0;
    float pulseSpeed = 1.5 + 3.0 * drive;
    for (int k = 0; k < 14; k++)
    {
        float fk = float(k);
        float a = fk * 6.2831 / armCount + drift * (1.0 + 0.3 * hash11(fk));
        float len = 0.55 + 0.5 * hash11(fk * 3.7) + 0.25 * bass;
        // angular distance to the arm ray
        float da = abs(atan2(sin(ang - a), cos(ang - a)));
        float ray = exp(-da * da * (900.0 - 400.0 * mid));
        float along = saturate(radial / len);
        float arm = ray * smoothstep(1.05, 0.0, along) * step(along, 1.02);
        // travelling synapse pulse along the arm
        float pulse = exp(-pow((along - frac(t * (0.25 + 0.2 * hash11(fk)) * pulseSpeed * 0.3)) * 6.0, 2.0));
        arm *= 0.4 + 1.6 * pulse * (0.4 + 0.8 * mid);
        fil += arm;
        // node at the arm tip
        float2 tip = float2(cos(a), sin(a)) * len;
        float nd = length(p - tip);
        float fire = smoothstep(0.7, 1.0, 0.5 + 0.5 * sin(t * (2.0 + 4.0 * mid) + fk * 7.0));
        nodeGlow += exp(-nd * nd * 260.0) * (0.5 + 1.2 * fire);
    }

    // Electric cyan + deep blue filaments; magenta/violet midtones; gold node accents.
    float3 filCol = lerp(float3(0.1, 0.7, 1.0), float3(0.9, 0.2, 0.8), 0.5 + 0.5 * sin(ang * 2.0 + t * 0.4));
    col += filCol * fil * (0.7 + 0.9 * level);
    float3 gold = float3(1.0, 0.72, 0.3);
    col += gold * nodeGlow * (0.5 + 0.8 * mid);

    // White-hot incandescent core hub ringed by a warm gold + magenta-violet halo.
    float coreR = 0.10 + 0.05 * bass + 0.03 * beat;
    float core = exp(-radial * radial / (coreR * coreR)) * (1.6 + 2.4 * bass + 2.0 * beat);
    col += float3(1.0, 0.98, 0.92) * core; // white-hot centre (kept off pure clip)
    float halo = exp(-pow((radial - coreR * 2.2) * 5.0, 2.0));
    col += lerp(gold, float3(0.85, 0.25, 0.9), 0.5 + 0.5 * sin(t * 0.7)) * halo * (0.5 + 1.0 * bass + 0.6 * beat);

    // Distributed mesh: a faint medium-scale voronoi linking the region (bokeh depth).
    float e2, n2, ch2; float2 no2;
    Voronoi(q * 1.6 + 3.1, 0.6, e2, n2, ch2, no2);
    col += float3(0.4, 0.5, 0.9) * exp(-e2 * 30.0) * 0.18 * (0.4 + 0.8 * level);
    col += float3(0.9, 0.6, 0.9) * exp(-n2 * n2 * 60.0) * 0.25 * (0.3 + 0.7 * mid);

    // Drop shockwave + outward particle burst.
    col += float3(0.7, 0.85, 1.0) * Shockwave(radial, beatAge, 2.0, 0.06) * (0.7 + beat);
    // Outward particle burst: soft round sparks at jittered positions.
    float2 pg2 = p * 16.0;
    float2 pid = floor(pg2);
    float2 pfrac = frac(pg2);
    float2 pj = 0.2 + 0.6 * float2(hash12(pid + 1.0), hash12(pid + 2.0));
    float pd2 = length(pfrac - pj);
    float pseed = hash12(pid + 5.0);
    float ptw = 0.5 + 0.5 * sin(t * 5.0 + pseed * 40.0);
    float burst = exp(-pd2 * pd2 * 120.0) * step(0.55, pseed) * ptw * (treble + beat);
    col += lerp(float3(1.0, 0.8, 0.4), float3(0.5, 0.9, 1.0), pseed) * burst * 1.8;

    col *= 0.6 + 0.4 * exp(-radial * 0.5);
    return col;
}

// ---------------------------------------------------------------- look 2: «crystal lattice»
// Faceted translucent crystal spires from a common base; internal fractures, amber inner
// glow, silvery facet edges, caustic dances, slow elegant rotation. (B1/B2.)
float3 LookCrystalLattice(float2 p, float t, float bass, float level, float treble,
                          float beat, float mid, float beatAge, float drive)
{
    float radial = length(p);
    // Slow elegant rotation of the whole lattice.
    float2 q = rot2(p, t * 0.05);

    // Indigo-black ground.
    float3 col = lerp(float3(0.014, 0.014, 0.034), float3(0.004, 0.004, 0.012), saturate(radial * 0.6));

    // Large faceted cells = crystal facets. Per-cell flat shading with a pseudo-normal.
    float edge, near, cellHash; float2 nearOff;
    Voronoi(q, 0.62, edge, near, cellHash, nearOff);
    // Pseudo facet normal from the nearest feature direction -> flat shading.
    float2 fdir = normalize(nearOff + 1e-4);
    float facetLight = 0.5 + 0.5 * dot(fdir, normalize(float2(0.6, 0.8) + 0.4 * float2(sin(t * 0.2), cos(t * 0.17))));
    facetLight = pow(facetLight, 1.5);

    // The crystal «breathes» with the music (facet displacement via a slow radial swell).
    float breath = 0.5 + 0.5 * sin(t * 0.4);
    float swell = 1.0 + 0.06 * bass + 0.03 * breath;
    float facetMask = smoothstep(0.5, 0.0, edge); // inside the cell (away from edges)

    // Deep indigo / royal blue / violet crystal body with warm amber inner glow.
    float3 body = lerp(float3(0.10, 0.12, 0.34), float3(0.24, 0.14, 0.42), cellHash);
    body *= 0.5 + 0.9 * facetLight;
    float innerGlow = exp(-near * near * 14.0) * (0.4 + 0.9 * bass + 0.4 * breath);
    body += float3(0.9, 0.55, 0.15) * innerGlow * 0.5; // amber/gold inner glow
    col += body * facetMask * (0.55 + 0.6 * level) * swell;

    // Silvery-white facet edge highlights with prismatic dispersion fringing.
    float silverEdge = exp(-edge * 40.0);
    float2 fpos = frac(q / 0.62) - 0.5;
    float fang = atan2(fpos.y, fpos.x);
    float3 iris = 0.55 + 0.45 * cos(6.28318 * (fang * 0.25 + cellHash * 0.6 + float3(0.0, 0.33, 0.67) + t * 0.03));
    col += lerp(float3(0.85, 0.9, 1.0), iris, 0.45) * silverEdge * (0.5 + 0.8 * treble + 0.4 * mid);

    // Caustic dance: shimmering refracted light drifting across the facets (mid-driven).
    float caustic = fbm(q * 3.0 + float2(t * (0.15 + 0.3 * mid), -t * 0.1));
    caustic = pow(caustic, 3.0);
    col += float3(0.5, 0.7, 1.0) * caustic * facetMask * (0.3 + 0.8 * mid);

    // Scattered chromatic rainbow flecks (dispersion) at peaks: soft round glints.
    float2 fg = q * 9.0;
    float2 fid = floor(fg);
    float2 ffrac = frac(fg);
    float2 fj = 0.2 + 0.6 * float2(hash12(fid + 1.0), hash12(fid + 2.0));
    float fd2 = length(ffrac - fj);
    float fseed = hash12(fid + 5.0);
    float ftw = 0.5 + 0.5 * sin(t * 4.0 + fseed * 40.0);
    float fleck = exp(-fd2 * fd2 * 150.0) * step(0.6, fseed) * ftw * (treble + beat * 0.5);
    col += spectral(fseed * 7.0 + t) * fleck * 1.5;

    // Light pulses travel along the lattice edges (radial wavefront along filaments).
    float edgePulse = exp(-edge * 24.0) * (0.5 + 0.5 * sin(radial * 8.0 - t * (1.5 + 2.5 * drive)));
    col += float3(0.7, 0.8, 1.0) * edgePulse * 0.5 * (0.4 + 0.8 * mid);

    // Spectral blitz at peaks when facets align.
    float align = smoothstep(0.8, 1.0, 0.5 + 0.5 * sin(t * 1.3)) * beat;
    col += spectral(cellHash * 6.0 + t) * silverEdge * align * 1.5;

    // Soft reflection/glow on a glossy black surface toward the bottom.
    float floorGlow = smoothstep(0.2, -1.0, p.y) * exp(-radial * 0.8);
    col += float3(0.2, 0.25, 0.5) * floorGlow * 0.25 * (0.4 + 0.8 * level);

    col *= 0.6 + 0.4 * exp(-radial * 0.5);
    return col;
}

// ---------------------------------------------------------------- look 3: «deep flow»
// Organic light field: bioluminescent deep-sea current fused with aurora/nebula; warm
// peach-to-salmon ribbon spine, cool cyan tendrils, plankton dust, blooming on the music. (C1/C3.)
float3 LookDeepFlow(float2 p, float t, float bass, float level, float treble,
                    float beat, float mid, float beatAge, float drive)
{
    float radial = length(p);
    // Slow drifting currents: domain-warped fbm (ink in water).
    float flowSpeed = 0.05 + 0.12 * drive;
    float2 wp = p * 1.3;
    float2 warp = float2(fbm(wp + float2(t * flowSpeed, 0.0)), fbm(wp + float2(0.0, -t * flowSpeed))) - 0.5;
    float2 fwp = wp + warp * (0.8 + 0.6 * level);

    // Dark desaturated teal-navy base.
    float3 col = lerp(float3(0.012, 0.022, 0.028), float3(0.004, 0.008, 0.014), saturate(radial * 0.6));

    // Cool cyan/teal tendril wisps branching like veins.
    float wisps = fbm(fwp * 2.2 + float2(t * 0.04, t * 0.02));
    wisps = pow(saturate(wisps), 2.0);
    col += float3(0.15, 0.55, 0.55) * wisps * (0.3 + 0.8 * mid);
    float wisps2 = fbm(fwp * 4.5 - float2(t * 0.03, 0.0));
    col += float3(0.3, 0.7, 0.75) * pow(saturate(wisps2), 3.0) * 0.4 * (0.3 + 0.7 * treble);

    // Warm peach-to-salmon luminous ribbon snaking diagonally as the visual spine.
    float ribbonPath = p.y * 0.8 + 0.35 * sin(p.x * 1.4 + t * 0.15) - 0.1;
    float ribbon = exp(-ribbonPath * ribbonPath * 18.0);
    ribbon *= 0.6 + 0.8 * fbm(fwp * 1.5 + float2(0.0, t * 0.05));
    float3 warm = lerp(float3(1.0, 0.62, 0.42), float3(0.95, 0.5, 0.55), 0.5 + 0.5 * sin(p.x * 2.0 + t * 0.1));
    col += warm * ribbon * (0.5 + 1.1 * level + 0.5 * bass);

    // Bass: deep current swells + a convergence pulse toward the spine.
    col += float3(0.2, 0.4, 0.5) * bass * exp(-radial * 1.2) * 0.6;

    // Faint suspended particulate / plankton dust, drifting (soft round glints).
    float2 cellP = p * 14.0 + float2(t * 0.3, -t * 0.2);
    float2 did = floor(cellP);
    float2 dfrac = frac(cellP);
    float2 dj = 0.2 + 0.6 * float2(hash12(did + 1.0), hash12(did + 2.0));
    float dd2 = length(dfrac - dj);
    float dust = hash12(did + 5.0);
    float dustPt = exp(-dd2 * dd2 * 100.0) * step(0.7, dust) * (0.4 + 0.6 * sin(t * 2.0 + dust * 40.0));
    col += float3(0.6, 0.8, 0.85) * dustPt * (0.3 + 0.9 * treble);

    // Soft aurora veils (high-altitude), gentle vertical bands.
    float veil = fbm(float2(p.x * 1.2, p.y * 0.4 - t * 0.03));
    col += float3(0.2, 0.5, 0.45) * pow(saturate(veil), 2.5) * 0.3 * (0.3 + 0.7 * level);

    // Build culminates in a bloom from a convergence point; beat adds an expanding ring.
    float bloom = drive * drive * exp(-radial * 0.9);
    col += warm * bloom * 0.8;
    col += float3(0.5, 0.8, 0.8) * Shockwave(radial, beatAge, 1.1, 0.09) * (0.4 + 0.6 * beat);

    col *= 0.62 + 0.38 * exp(-radial * 0.45);
    return col;
}

// ---------------------------------------------------------------- entry point
float4 PSMain(VSOut i) : SV_Target
{
    float2 uv = i.uv;
    float t = u0.x;
    float bass = u0.y;
    float level = u0.z;
    float treble = u0.w;
    float beat = u1.x;
    float aspect = u1.y;
    int variant = (int)u1.z;
    float mid = u1.w;
    float beatAge = u6.x;
    float drive = u6.y;

    // Centred, aspect-corrected coords: y in [-1,1], x in [-aspect,aspect].
    float2 p = (uv - 0.5) * 2.0;
    p.x *= aspect;

    float3 col;
    if (variant == 1)      col = LookNexusEnergy(p, t, bass, level, treble, beat, mid, beatAge, drive);
    else if (variant == 2) col = LookCrystalLattice(p, t, bass, level, treble, beat, mid, beatAge, drive);
    else if (variant == 3) col = LookDeepFlow(p, t, bass, level, treble, beat, mid, beatAge, drive);
    else                   col = LookSignature(p, t, bass, level, treble, beat, mid, beatAge, drive);

    // Vignette + temporal 1/255 dither to avoid banding (Aurora baseline).
    float2 v = uv - 0.5;
    col *= 1.0 - dot(v, v) * 0.7;
    col += (hash12(uv * 913.0 + frac(t)) - 0.5) * (1.0 / 255.0);

    return float4(saturate(col), 1.0);
}
""";
}