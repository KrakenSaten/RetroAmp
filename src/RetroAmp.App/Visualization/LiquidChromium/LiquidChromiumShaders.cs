namespace RetroAmp.App.Visualization;

/// <summary>
/// HLSL sources for the Liquid Chromium visualization (WP G): one vertex stage (fullscreen
/// triangle, mirrors AuroraVisual/CrystalNexusShaders) and one fragment stage that raymarches
/// a liquid-metal sculpture — smooth-blended metaball fields with fbm surface displacement,
/// shaded as chrome against a designed studio environment (dome gradient + horizon line +
/// softbox strips), so the metallic read comes from convincing reflections, not path tracing.
/// Shading normals come from the undisplaced shape field (mirror-smooth, no displacement
/// speckle); highlights roll through a filmic exposure tone map (no clipped white masks).
/// Three built-in looks branch on the variant selector (signature «liquid chrome»,
/// «mercury bloom», «obsidian tide») sharing the scene/shading utilities. Compiled by the
/// system d3dcompiler via <see cref="GpuBackend.CompileShader"/>.
///
/// Each D3D stage compiles separately, so the shared VSOut struct is defined in both stages
/// (same constraint as AuroraVisual). The Params cbuffer is declared only in the fragment
/// stage — the vertex stage neither reads nor binds it.
/// </summary>
internal static class LiquidChromiumShaders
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
    float4 u6; // x = beat age (s), y = drive (smoothed energy), z = swell, w = ripple
    float4 u7; // x = glint power, y = beat kick (exp-decayed from the beat instant)
};

// ---------------------------------------------------------------- utilities

float hash12(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float hash13(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}
float3 rotY(float3 p, float a)
{
    float s = sin(a), c = cos(a);
    return float3(c * p.x + s * p.z, p.y, c * p.z - s * p.x);
}

// 3D value noise + fbm (the sculpture's fluid surface displacement).
float noise3(float3 p)
{
    float3 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = hash13(i);
    float n100 = hash13(i + float3(1, 0, 0));
    float n010 = hash13(i + float3(0, 1, 0));
    float n110 = hash13(i + float3(1, 1, 0));
    float n001 = hash13(i + float3(0, 0, 1));
    float n101 = hash13(i + float3(1, 0, 1));
    float n011 = hash13(i + float3(0, 1, 1));
    float n111 = hash13(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
               lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}
float fbm3(float3 p)
{
    float v = 0.0, a = 0.55;
    for (int k = 0; k < 3; k++) { v += a * noise3(p); p = p * 2.11 + 13.7; a *= 0.5; }
    return v;
}

// Smooth (polynomial) minimum — the metaball blend that makes the field read as one liquid mass.
float smin(float a, float b, float k)
{
    float h = clamp(0.5 + 0.5 * (b - a) / k, 0.0, 1.0);
    return lerp(b, a, h) - k * h * (1.0 - h);
}
float sdSphere(float3 p, float r) { return length(p) - r; }
// iq's ellipsoid approximation: safe (non-overestimating) distance for sphere tracing.
float sdEllipsoid(float3 p, float3 r)
{
    float k0 = length(p / r);
    float k1 = length(p / (r * r));
    return k0 * (k0 - 1.0) / max(k1, 1e-4);
}

// ---------------------------------------------------------------- scene (variant-branched)

// The base metaball field per variant — NO fine displacement. Also used for the shading normal:
// the normal must be a smooth mirror normal; the displacement is silhouette/surface detail only,
// and feeding it into the normal gradient produces speckle and mottling instead of chrome.
float SceneShape(float3 p, float t, float swell, float ripple, float kick, float beatAge,
                 float drive, int variant)
{
    float d = 1e9;
    if (variant == 1)
    {
        // «mercury bloom»: an anchor drop split among six orbiting droplets that merge and
        // part (close orbits + generous blend so the droplets coalesce with surface-tension
        // necks instead of floating apart as separate solids).
        float orbitSpeed = 0.7 + 0.7 * drive;
        d = sdSphere(p, 0.36 * swell);
        for (int i = 0; i < 6; i++)
        {
            float fi = float(i);
            float a = fi * 1.0472 + t * orbitSpeed * (0.6 + 0.4 * hash12(float2(fi, 3.7)));
            float tilt = 0.5 + 0.4 * hash12(float2(fi, 9.1));
            float3 c = float3(cos(a), sin(a * 0.9 + fi) * 0.35, sin(a)) * (0.66 + 0.18 * hash12(float2(fi, 5.3)));
            c = rotY(c, tilt);
            float r = 0.19 + 0.10 * hash12(float2(fi, 1.9)) + 0.05 * swell;
            d = smin(d, sdSphere(p - c, r), 0.45);
        }
    }
    else if (variant == 2)
    {
        // «obsidian tide»: a low, wide liquid-metal sea — broad flattened ellipsoid mounds
        // drifting in slow currents. Wide enough to read as a sea, not a floating droplet.
        float current = t * (0.10 + 0.12 * drive);
        float3 mound = float3(0.0, -0.18, 0.0);
        d = sdEllipsoid(p - mound, float3(1.80, 0.34, 1.80) * (0.92 + 0.16 * swell));
        for (int i = 0; i < 4; i++)
        {
            float fi = float(i);
            float a = fi * 1.5708 + current * (0.7 + 0.3 * hash12(float2(fi, 2.2)));
            float3 c = float3(cos(a) * 1.55, -0.21 + 0.05 * sin(t * 0.5 + fi * 2.1), sin(a) * 1.55);
            float3 rr = float3(0.55, 0.20, 0.55) * (0.9 + 0.18 * swell);
            d = smin(d, sdEllipsoid(p - c, rr), 0.32);
        }
    }
    else
    {
        // «liquid chrome» (signature): one dominant liquid sculpture — a core drop with three
        // close satellites bulging in and out of it, very smoothly blended (one cohesive mass,
        // no accidental holes).
        float orbitSpeed = 0.5 + 0.5 * drive;
        float R0 = 0.60 * swell * (1.0 + 0.10 * kick);
        d = sdSphere(p, R0);
        for (int i = 0; i < 3; i++)
        {
            float fi = float(i);
            float a = fi * 2.0944 + t * orbitSpeed * (0.8 + 0.3 * hash12(float2(fi, 7.7)));
            float3 c = float3(cos(a), 0.30 * sin(a * 1.3 + fi * 1.7), sin(a)) * (0.62 + 0.06 * swell);
            c = rotY(c, 0.4 + fi);
            float r = 0.30 + 0.05 * hash12(float2(fi, 4.4)) + 0.04 * swell;
            d = smin(d, sdSphere(p - c, r), 0.60);
        }
    }
    return d;
}

// The marched surface: base field + the fine liquid displacement + beat shockwaves.
// Bass drives the primary swell (scale + radius), the ripple amplitude articulates the fbm
// surface, the beat kick adds a travelling shock ripple.
float SceneSDF(float3 p, float t, float swell, float ripple, float kick, float beatAge,
               float drive, int variant)
{
    float d = SceneShape(p, t, swell, ripple, kick, beatAge, drive, variant);
    if (variant == 1)
    {
        // Fluid surface displacement (fine, energetic).
        float3 q = rotY(p, t * 0.25);
        d -= 0.032 * ripple * (fbm3(q * 2.7 + float3(0.0, t * 0.4, t * 0.2)) - 0.5) * 2.0;
        // Beat shock ripple across the droplets.
        d -= 0.028 * sin(length(p) * 15.0 - beatAge * 20.0) * exp(-beatAge * 2.6);
    }
    else if (variant == 2)
    {
        // Anisotropic waves: fine ripples (short wavelength so the wave normals tilt into
        // visible shimmer) — an obsidian surface, not swells.
        float3 q = float3(p.x * 5.5, p.y * 4.0, p.z * 5.5);
        d -= 0.032 * ripple * (fbm3(q + float3(t * 0.30, 0.0, t * 0.21)) - 0.5) * 2.0;
        // Crest shockwave travelling outward over the tide.
        d -= 0.030 * sin(length(p.xz) * 7.0 - beatAge * 15.0) * exp(-beatAge * 2.2);
    }
    else
    {
        // Fluid surface displacement (the organic deformation).
        float3 q = rotY(p, t * 0.18);
        d -= 0.042 * ripple * (fbm3(q * 2.3 + float3(t * 0.22, t * 0.31, 0.0)) - 0.5) * 2.0;
        // Beat shock ripple radiating from the core.
        d -= 0.034 * sin(length(p) * 13.0 - beatAge * 18.0) * exp(-beatAge * 2.4);
    }
    return d;
}

float CalcNormal(float3 p, float t, float swell, float ripple, float kick, float beatAge,
                 float drive, int variant)
{
    const float h = 0.0018;
    const float3 e1 = float3( 1, -1, -1) * h;
    const float3 e2 = float3(-1, -1,  1) * h;
    const float3 e3 = float3(-1,  1, -1) * h;
    const float3 e4 = float3( 1,  1,  1) * h;
    // The tide's waves ARE its surface detail (low-frequency, anisotropic) — its normals come
    // from the displaced field so the sea shows wave shading and grazing glints. The sculpture
    // variants use the smooth undisplaced field: their fbm is high-frequency and would put
    // speckle into the mirror normal instead of liquid chrome.
    if (variant == 2)
    {
        return normalize(e1 * SceneSDF(p + e1, t, swell, ripple, kick, beatAge, drive, variant)
                       + e2 * SceneSDF(p + e2, t, swell, ripple, kick, beatAge, drive, variant)
                       + e3 * SceneSDF(p + e3, t, swell, ripple, kick, beatAge, drive, variant)
                       + e4 * SceneSDF(p + e4, t, swell, ripple, kick, beatAge, drive, variant));
    }
    return normalize(e1 * SceneShape(p + e1, t, swell, ripple, kick, beatAge, drive, variant)
                   + e2 * SceneShape(p + e2, t, swell, ripple, kick, beatAge, drive, variant)
                   + e3 * SceneShape(p + e3, t, swell, ripple, kick, beatAge, drive, variant)
                   + e4 * SceneShape(p + e4, t, swell, ripple, kick, beatAge, drive, variant));
}

// Ray/bounding-sphere interval (the sculpture fits a generous sphere around the origin;
// rays that miss it skip marching entirely — the background pixels stay cheap).
float2 IntersectBound(float3 ro, float3 rd, float r)
{
    float b = dot(ro, rd);
    float c = dot(ro, ro) - r * r;
    float h = b * b - c;
    if (h < 0.0) return float2(-1.0, -1.0);
    h = sqrt(h);
    return float2(-b - h, -b + h);
}

// ---------------------------------------------------------------- shading

// The fake studio environment the chrome reflects — a designed "studio HDRI" approximation:
// a sharp horizon line (the strongest polished-metal cue in any reflection), two rectangular
// softbox windows with hard edges (key + fill), dim elevation strips and a noise-varied dome
// base. Structure at several scales is what reads as mirror; one smooth gradient reads as
// matte plastic.
float3 Environment(float3 r, float3 bandTint, float glow)
{
    float up = saturate(r.y);
    // Dome base: cool wall gradient, darkest floor; subtle variation so no region is flat.
    float3 col = lerp(float3(0.008, 0.011, 0.024), float3(0.024, 0.036, 0.070), up);
    col = lerp(col, float3(0.003, 0.005, 0.011), saturate(-r.y));
    col *= 0.85 + 0.30 * noise3(r * 3.0 + 7.1);
    // Azimuthal helpers: key direction (warm softbox side) and its opposite (fill side).
    float2 rxz = normalize(r.xz + float2(1e-4, 0.0));
    float keyDot = saturate(dot(rxz, normalize(float2(0.72, -0.52))));
    float fillDot = saturate(dot(rxz, normalize(float2(-0.55, 0.62))));
    // The horizon line — a sharp bright band around the reflection equator.
    float hz = exp(-r.y * r.y * 500.0);
    col += float3(0.75, 0.85, 1.00) * hz * 1.10 * (0.45 + 0.55 * keyDot);
    // Key softbox window: a rectangular bright patch high on the key side (hard-ish edges).
    float winK = smoothstep(0.52, 0.62, r.y) * smoothstep(0.98, 0.88, r.y) * smoothstep(0.30, 0.55, keyDot);
    col += float3(1.00, 0.96, 0.88) * winK * 1.20;
    // Fill softbox window: cooler, dimmer, opposite side, lower.
    float winF = smoothstep(0.10, 0.20, r.y) * smoothstep(0.60, 0.48, r.y) * smoothstep(0.35, 0.60, fillDot);
    col += bandTint * winF * 0.55;
    // Dim elevation strips (secondary structure between the windows).
    float s2 = r.y - 0.38;
    float s4 = r.y + 0.55;
    col += float3(0.75, 0.85, 1.00) * exp(-s2 * s2 * 130.0) * 0.35 * keyDot;
    col += bandTint * 0.5 * exp(-s4 * s4 * 200.0) * 0.20;
    // Fine light points (distant studio LEDs): small smooth metal reflects a nearly constant
    // environment region, so without fine-scale structure every droplet face reads as a flat
    // panel. Sparse bright noise peaks give every reflection direction something to catch.
    float fine = noise3(r * 22.0 + 11.3);
    float led = smoothstep(0.80, 0.95, fine) * (0.5 + 0.5 * hash13(floor(r * 22.0) + 5.1));
    col += float3(0.85, 0.90, 1.00) * led * 0.8;
    return col * glow;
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
    float swell = u6.z;
    float ripple = u6.w;
    float glint = u7.x;
    float kick = u7.y;

    // Centred, aspect-corrected coords: y in [-1,1], x in [-aspect,aspect].
    float2 sc = (uv - 0.5) * 2.0;
    sc.x *= aspect;

    // ---- per-variant scene parameters (camera + palette + bound) ----
    float camR, camH, bound, glow;
    float3 bandTint, metalTint, bgTop, bgBottom, rimCol;
    if (variant == 1)
    {
        // «mercury bloom» — brighter, cooler, more energetic.
        camR = 2.7; camH = 0.45; bound = 2.05; glow = 1.05 + 0.30 * level;
        bandTint = float3(0.45, 0.68, 1.00);
        metalTint = float3(0.80, 0.85, 0.93);
        bgTop = float3(0.010, 0.014, 0.030); bgBottom = float3(0.002, 0.003, 0.009);
        rimCol = float3(0.55, 0.75, 1.00);
    }
    else if (variant == 2)
    {
        // «obsidian tide» — darker steel, deep-blue dominance. Camera above the mound field:
        // a dark liquid-metal landscape of overlapping mounds whose curved slopes sweep the
        // studio strips (the band structure is the metal read).
        camR = 2.35; camH = 0.85; bound = 2.90; glow = 0.90 + 0.35 * level;
        bandTint = float3(0.30, 0.50, 0.95);
        metalTint = float3(0.55, 0.60, 0.70);
        bgTop = float3(0.008, 0.012, 0.028); bgBottom = float3(0.002, 0.003, 0.010);
        rimCol = float3(0.40, 0.60, 1.00);
    }
    else
    {
        // «liquid chrome» (signature) — silver + deep blue.
        camR = 3.0; camH = 0.42; bound = 1.75; glow = 1.00 + 0.30 * level;
        bandTint = float3(0.40, 0.62, 1.00);
        metalTint = float3(0.84, 0.87, 0.92);
        bgTop = float3(0.010, 0.013, 0.028); bgBottom = float3(0.002, 0.003, 0.009);
        rimCol = float3(0.55, 0.72, 1.00);
    }

    // ---- orbit camera (slow, music-modulated; stable — no shake) ----
    float orbit = t * (0.10 + 0.08 * drive) + 0.6;
    float3 ro = float3(cos(orbit) * camR, camH + 0.08 * sin(t * 0.21), sin(orbit) * camR);
    float3 ta = float3(0.0, variant == 2 ? -0.05 : 0.04, 0.0);
    float3 fw = normalize(ta - ro);
    float3 rg = normalize(cross(fw, float3(0.0, 1.0, 0.0)));
    float3 up = cross(rg, fw);
    float3 rd = normalize(fw * 1.65 + rg * sc.x + up * sc.y);

    // ---- background: deep void + faint atmosphere + rim glow behind the sculpture ----
    float2 c2 = sc * 0.5;
    float3 col = lerp(bgBottom, bgTop, saturate(uv.y * 1.2 - 0.1));
    // Faint atmospheric structure (keeps the edges alive, never busy).
    float atm = fbm3(float3(sc * 0.9, t * 0.03)) - 0.5;
    col += float3(0.014, 0.022, 0.045) * atm * (0.5 + 0.9 * level);
    // Soft glow behind the sculpture (rim separation).
    col += rimCol * 0.16 * exp(-dot(c2, c2) * 2.2) * (0.45 + 0.75 * level + 0.4 * kick);
    // Under-glow (a hint of floor for the sculpture to sit over).
    col += float3(0.03, 0.06, 0.16) * smoothstep(0.1, -1.0, sc.y) * (0.35 + 0.5 * level);
    // Soft horizon glow behind the subject (separates the silhouette from the void).
    float yh = (uv.y - 0.44) * 3.0;
    col += float3(0.020, 0.034, 0.070) * exp(-yh * yh);

    // ---- raymarch the sculpture ----
    float2 span = IntersectBound(ro, rd, bound);
    float tHit = -1.0;
    if (span.y > 0.0)
    {
        float tCur = max(span.x, 0.02);
        float tMax = span.y;
        for (int s = 0; s < 64; s++)
        {
            float3 p = ro + rd * tCur;
            float d = SceneSDF(p, t, swell, ripple, kick, beatAge, drive, variant);
            if (d < 0.0016) { tHit = tCur; break; }
            tCur += d * 0.75; // relaxed step (the fbm displacement steepens the field)
            if (tCur > tMax) break;
        }
    }

    if (tHit > 0.0)
    {
        float3 p = ro + rd * tHit;
        float3 n = CalcNormal(p, t, swell, ripple, kick, beatAge, drive, variant);
        float3 r = reflect(rd, n);
        float3 env = Environment(r, bandTint, glow);

        float ndv = saturate(dot(n, -rd));
        float fres = pow(1.0 - ndv, 5.0);

        // Chrome: reflection-dominant, tinted metal; fresnel lifts the grazing angles.
        col = env * metalTint * (0.60 + 0.50 * fres);

        // Key specular (the bright studio light) — crisp and small, the tone map rolls it off;
        // plus a cool fill from the opposite side.
        float3 L1 = normalize(float3(0.55, 0.75, -0.45));
        float spec = pow(saturate(dot(r, L1)), 90.0) * (0.6 + 1.2 * glint);
        col += float3(1.00, 0.98, 0.94) * spec * 0.7;
        float spec2 = pow(saturate(dot(r, normalize(float3(-0.6, 0.25, 0.55)))), 32.0);
        col += bandTint * spec2 * (0.25 + 0.40 * mid);

        // Fresnel rim (chrome edges brighten at grazing angles) + a controlled beat flash
        // (bounded, decaying — never a strobe).
        col += rimCol * fres * (0.35 + 0.90 * kick);

        // Treble sparkle: barely-there glints on the metal (delicate highlights — anything
        // stronger reads as firefly noise).
        float sp = noise3(p * 26.0 + float3(0.0, t * 1.2, t * 0.6));
        float spark = smoothstep(0.82, 1.0, sp) * saturate(treble * 1.1 + beat * 0.4);
        col += float3(0.90, 0.95, 1.00) * spark * (0.05 + 0.12 * glint);

        // Depth fog toward the background (cinematic depth; stronger for the wide tide).
        col = lerp(col, lerp(bgBottom, bgTop, saturate(uv.y)), 1.0 - exp(-tHit * 0.075));
    }

    // Filmic exposure tone map: highlights roll off smoothly instead of clipping to pure white
    // (the chrome read needs highlight gradation, not blown-out masks).
    col = 1.0 - exp(-col * 1.15);

    // Vignette + temporal dither to avoid banding (Aurora/Crystal Nexus baseline).
    float2 v = uv - 0.5;
    col *= 1.0 - dot(v, v) * 0.65;
    col += (hash12(uv * 913.0 + frac(t)) - 0.5) * (1.6 / 255.0);

    return float4(saturate(col), 1.0);
}
""";
}