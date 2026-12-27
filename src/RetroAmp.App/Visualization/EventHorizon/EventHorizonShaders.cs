namespace RetroAmp.App.Visualization;

/// <summary>
/// HLSL sources for the Event Horizon visualization (WP G): one vertex stage (fullscreen
/// triangle, mirrors AuroraVisual/CrystalNexusShaders) and one fragment stage that volume-marches
/// a gravitational accretion vortex — a 3D particle/dust field spiralling into a dark core
/// (event horizon) with a photon ring, Keplerian differential rotation, blue-white emission and
/// strong spatial depth. Musical disturbances: bass accelerates the infall, midrange articulates
/// the spiral-arm turbulence, treble sharpens the delicate glints; beats send a controlled
/// shock ripple through the disk. Three built-in looks branch on the variant selector
/// (signature «event horizon», «deep field», «accretion storm»). Compiled by the system
/// d3dcompiler via <see cref="GpuBackend.CompileShader"/>.
///
/// Each D3D stage compiles separately, so the shared VSOut struct is defined in both stages
/// (same constraint as AuroraVisual). The Params cbuffer is declared only in the fragment
/// stage — the vertex stage neither reads nor binds it.
/// </summary>
internal static class EventHorizonShaders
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
    float4 u6; // x = beat age (s), y = drive (smoothed energy), z = infall, w = turbulence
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

// 3D value noise + fbm (the dust field's turbulence).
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

// Ray/sphere interval (the vortex fits a generous bounding sphere around the origin).
float2 IntersectBound(float3 ro, float3 rd, float r)
{
    float b = dot(ro, rd);
    float c = dot(ro, ro) - r * r;
    float h = b * b - c;
    if (h < 0.0) return float2(-1.0, -1.0);
    h = sqrt(h);
    return float2(-b - h, -b + h);
}

// ---------------------------------------------------------------- scene parameters (per variant)

// The vortex scene: one struct shared by density/emission/march so the variant branches stay
// in one place.
struct Scene
{
    float coreR;    // event-horizon radius (the black core)
    float rIn;      // disk inner edge
    float rOut;     // disk outer edge (density falls off beyond)
    float diskH;    // disk half-thickness at the inner edge
    float arms;     // spiral arm count
    float spiralWind; // log-spiral winding factor
    float omega0;   // Keplerian base angular speed
    float emissive; // overall emission scale
    float absorbK;  // optical density
    float dustAmp;  // 3D glint amplitude
    float starAmp;  // background star amplitude
    float nebAmp;   // background nebula amplitude
    float shockAmp; // beat shock ripple amplitude
    float camR, camH;
    float3 hotCol, coolCol, bgTop, bgBottom, ringCol;
};

Scene SceneParams(int variant, float drive, float level)
{
    Scene s;
    if (variant == 1)
    {
        // «deep field» — pulled back over a wide particle field; the vortex is distant,
        // the stars and nebula carry the frame (bright enough to light the edge margins).
        s.coreR = 0.42; s.rIn = 0.60; s.rOut = 2.7; s.diskH = 0.14;
        s.arms = 3.0; s.spiralWind = 2.6; s.omega0 = 0.55;
        s.emissive = 1.00; s.absorbK = 2.0; s.dustAmp = 0.7;
        s.starAmp = 2.0; s.nebAmp = 2.4; s.shockAmp = 0.10;
        s.camR = 6.8; s.camH = 3.20;
        s.hotCol = float3(0.80, 0.88, 1.00); s.coolCol = float3(0.08, 0.18, 0.48);
        s.bgTop = float3(0.008, 0.011, 0.026); s.bgBottom = float3(0.002, 0.003, 0.008);
        s.ringCol = float3(0.85, 0.92, 1.00);
    }
    else if (variant == 2)
    {
        // «accretion storm» — close, bright, fast and turbulent: powerful but controlled.
        s.coreR = 0.44; s.rIn = 0.62; s.rOut = 2.5; s.diskH = 0.21;
        s.arms = 4.0; s.spiralWind = 3.0; s.omega0 = 0.85;
        s.emissive = 1.25; s.absorbK = 2.4; s.dustAmp = 1.2;
        s.starAmp = 0.8; s.nebAmp = 0.8; s.shockAmp = 0.22;
        s.camR = 3.5; s.camH = 1.90;
        s.hotCol = float3(0.90, 0.95, 1.00); s.coolCol = float3(0.12, 0.26, 0.62);
        s.bgTop = float3(0.010, 0.014, 0.032); s.bgBottom = float3(0.002, 0.003, 0.010);
        s.ringCol = float3(0.90, 0.95, 1.00);
    }
    else
    {
        // «event horizon» (signature) — the balanced vortex: dark core, photon ring,
        // blue-white accretion disk.
        s.coreR = 0.42; s.rIn = 0.60; s.rOut = 2.7; s.diskH = 0.19;
        s.arms = 3.0; s.spiralWind = 3.6; s.omega0 = 0.65;
        s.emissive = 1.10; s.absorbK = 2.2; s.dustAmp = 1.0;
        s.starAmp = 1.0; s.nebAmp = 1.0; s.shockAmp = 0.18;
        s.camR = 4.3; s.camH = 2.90;
        s.hotCol = float3(0.85, 0.92, 1.00); s.coolCol = float3(0.10, 0.22, 0.55);
        s.bgTop = float3(0.009, 0.013, 0.030); s.bgBottom = float3(0.002, 0.003, 0.009);
        s.ringCol = float3(0.88, 0.94, 1.00);
    }
    return s;
}

// ---------------------------------------------------------------- density + emission

// The accretion field density at p: a radially windowed, vertically thin disk shaped into
// Keplerian spiral arms (differential rotation winds the inner arms faster — the gravitational
// shear), advected inward by the bass-driven infall, broken up by co-rotating fbm turbulence,
// with a faint polar funnel around the axis and a beat shock ripple.
float Density(float3 p, float t, Scene s, float infall, float turb, float beatAge, float kick)
{
    float rho = length(p.xz);
    float h = p.y;
    float r = length(p);

    // Disk profile: thin vertically (thicker where hotter/inner), windowed radially with a
    // sharp ISCO-like inner edge just outside the shadow — the hot inner disk must burn.
    float sigma = s.diskH * (0.7 + 0.6 * exp(-max(0.0, rho - s.rIn) * 1.2));
    float vert = exp(-h * h / (sigma * sigma));
    float rad = smoothstep(s.coreR * 1.05, s.coreR * 1.05 + 0.20, rho)
              * exp(-max(0.0, rho - s.rIn) * (2.2 / max(s.rOut - s.rIn, 0.5)));

    // Keplerian spiral arms: phase = arms*phi + wind*log(rho) - omega(rho)*t. The radius-
    // dependent omega winds the inner arms faster than the outer (gravitational shear);
    // the time scale is music-driven (bass infall): with silence the vortex nearly stands
    // still, with music the arms sweep inward — the measured audio-vs-silent coupling.
    float phi = atan2(p.z, p.x);
    float omega = s.omega0 * pow(s.rIn / max(rho, 0.18), 1.5);
    // The spin is music-driven above the silence floor: with no signal the vortex nearly
    // stands still (graceful rest), with bass the arms sweep inward — a wide, measurable
    // audio-vs-silent range (the probe's coupling ratio).
    float sweep = max(0.0, infall - 0.30);
    float spin = 0.10 + 3.0 * sweep;
    float phase = s.arms * phi + s.spiralWind * log(max(rho, 0.22)) - omega * t * spin - sweep * t * 0.8;
    float arms = 0.5 + 0.5 * sin(phase);
    arms = arms * arms * (3.0 - 2.0 * arms); // smooth sharpen

    // Co-rotating turbulence (midrange articulates its amplitude; slow ambient drift).
    float3 q = rotY(p * 1.9, omega * t * 0.6);
    float turbN = fbm3(q + float3(0.0, t * 0.09, 0.0));
    float turbShape = 0.55 + 0.90 * (turbN - 0.35) * turb * 2.0;

    float d = vert * rad * (0.18 + 0.82 * arms * arms) * max(turbShape, 0.0);

    // Polar funnel: a faint infall glow around the axis (the "vortex" throat).
    d += exp(-rho * rho * 9.0) * exp(-abs(h) * 2.4) * 0.25 * (0.5 + 0.5 * turbN);

    // Beat shock ripple travelling outward through the disk (controlled, decaying).
    d *= 1.0 + s.shockAmp * sin(rho * 8.0 - beatAge * 14.0) * exp(-beatAge * 2.2) * (0.5 + kick);

    // The event horizon: nothing exists inside the core.
    d *= smoothstep(s.coreR * 0.92, s.coreR * 1.10, r);
    return d;
}

// The field emission at p: temperature ramp (inner white-hot -> outer deep blue) + the photon
// ring shell + the beat kick brightening.
float3 Emission(float3 p, float t, Scene s, float glint, float kick)
{
    float rho = length(p.xz);
    float r = length(p);
    // Temperature ramp: white-hot just outside the shadow, cooling to deep blue outward
    // (a wide hot zone — the inner disk must actually burn).
    float heat = exp(-max(0.0, rho - s.coreR) * 0.55);
    float3 col = lerp(s.coolCol, s.hotCol, heat * heat * (0.4 + 0.6 * heat));

    // Relativistic beaming (stylized): the side of the disk rotating toward the observer
    // burns brighter — the asymmetry that sells a spinning accretion disk. Fixed direction
    // (the camera orbit is slow; this is a designed approximation, not raytraced GR).
    float dop = 0.78 + 0.44 * saturate(dot(normalize(p.xz + float2(1e-4, 0.0)),
                                           normalize(float2(0.70, -0.70))));
    col *= dop;

    // Photon ring: a thin bright shell just outside the event horizon (delicate highlight —
    // treble/beat shimmer it, bounded).
    float rr = (r - s.coreR * 1.30) * 9.0;
    float ring = exp(-rr * rr);
    col += s.ringCol * ring * (0.55 + 0.30 * glint + 0.35 * kick);

    // Inner-disk white-hot core glow (the infall energy release).
    col += s.hotCol * exp(-max(0.0, rho - s.rIn) * 3.0) * 0.25 * (0.6 + 0.4 * kick);
    return col * s.emissive;
}

// ---------------------------------------------------------------- background

// Deep space: gradient + faint direction-space nebula + a soft star field (smooth noise
// peaks — hard cell-block "stars" read as confetti; distant stars are sky-fixed, the
// orbiting camera supplies the parallax through the volume).
float3 Background(float3 rd, float2 uv, float t, Scene s, float level)
{
    float3 col = lerp(s.bgBottom, s.bgTop, saturate(uv.y * 1.2 - 0.1));
    float neb = fbm3(rd * 2.6 + 3.7) - 0.5;
    col += float3(0.016, 0.026, 0.062) * neb * s.nebAmp * (0.6 + 0.8 * level);

    float sn1 = noise3(rd * 95.0 + 3.1);
    float star1 = smoothstep(0.84, 0.97, sn1) * (0.45 + 0.55 * sn1);
    float sn2 = noise3(rd * 230.0 + 11.7);
    float star2 = smoothstep(0.82, 0.96, sn2) * 0.45;
    float tw = 0.90 + 0.10 * sin(t * 1.7 + sn1 * 40.0);
    col += float3(0.85, 0.90, 1.00) * (star1 + star2) * tw * s.starAmp;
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
    float infall = u6.z;
    float turb = u6.w;
    float glint = u7.x;
    float kick = u7.y;

    // Music energy: the disk burns brighter with the track and pulses on beats (bounded,
    // decaying — a controlled heartbeat, never a strobe). This is the dominant audio-vs-
    // silent signal (the probe's coupling ratio).
    float energyScale = 0.92 + 0.80 * level + 0.45 * kick;

    Scene s = SceneParams(variant, drive, level);

    // Centred, aspect-corrected coords: y in [-1,1], x in [-aspect,aspect].
    float2 sc = (uv - 0.5) * 2.0;
    sc.x *= aspect;

    // ---- orbit camera (slow, music-modulated; stable — no shake), slightly above the disk ----
    float orbit = t * (0.018 + 0.085 * drive) + 0.9;
    float3 ro = float3(cos(orbit) * s.camR, s.camH + 0.06 * sin(t * 0.17), sin(orbit) * s.camR);
    float3 ta = float3(0.0, 0.0, 0.0);
    float3 fw = normalize(ta - ro);
    float3 rg = normalize(cross(fw, float3(0.0, 1.0, 0.0)));
    float3 up = cross(rg, fw);
    float3 rd = normalize(fw * 1.5 + rg * sc.x + up * sc.y);

    // ---- event horizon capture: analytic ray/core-sphere intersection. A ray that falls
    // inside the core is swallowed (nothing behind it is visible) — the sharp black disk. ----
    float bCore = dot(ro, rd);
    float cCore = dot(ro, ro) - s.coreR * s.coreR;
    float hCore = bCore * bCore - cCore;
    bool captured = hCore > 0.0 && (-bCore - sqrt(hCore)) > 0.0; // entry in front of the camera

    float3 col;
    if (captured)
    {
        // Pure black core — but the photon ring glows around its silhouette (added below via
        // the ring term evaluated on the escape trajectory is overkill; instead the ring is
        // baked into the background pass near the core's screen edge).
        // (Explicit 3-arg constructor: this d3dcompiler path rejects single-arg splats — X3014.)
        col = float3(0.0, 0.0, 0.0);
    }
    else
    {
        col = Background(rd, uv, t, s, level);
    }

    // ---- volume march through the bounding sphere ----
    float2 span = IntersectBound(ro, rd, s.rOut + 0.9);
    if (span.y > 0.0 && !captured)
    {
        float tStart = max(span.x, 0.02);
        float tEnd = span.y;
        // Small per-pixel temporal jitter hides fixed-step banding in the volume.
        float jit = hash12(uv * 733.0 + frac(t) * 17.0);
        const int STEPS = 64;
        float stepLen = (tEnd - tStart) / float(STEPS);
        float transmittance = 1.0;
        for (int stp = 0; stp < STEPS; stp++)
        {
            float tt = tStart + (float(stp) + jit) * stepLen;
            float3 p = ro + rd * tt;
            // Cheap rejection: the field lives near the disk plane and the axis funnel —
            // skip the fbm turbulence for points far from both (most steps of most rays).
            float rhoP = length(p.xz);
            float sigmaP = s.diskH * (0.7 + 0.6 * exp(-max(0.0, rhoP - s.rIn) * 1.2));
            float nearField = exp(-p.y * p.y / (sigmaP * sigmaP))
                            + exp(-rhoP * rhoP * 9.0) * exp(-abs(p.y) * 2.4);
            if (nearField < 0.012) continue;

            float d = Density(p, t, s, infall, turb, beatAge, kick);
            if (d > 0.004)
            {
                float3 em = Emission(p, t, s, glint, kick);
                // 3D dust glints: the fine noise field's bright peaks, thresholded — the
                // "particle field" sparkle, volumetric (parallax comes free from p). Single
                // octave: the gate above already keeps this off empty-space steps. The drift
                // scales with the music drive (silence: nearly still).
                float dustGlint = smoothstep(0.72, 0.95,
                    noise3(rotY(p * 3.4, t * (0.10 + 0.30 * drive)) + 21.7));
                em += float3(0.80, 0.88, 1.00) * dustGlint * s.dustAmp * (0.15 + 0.85 * glint * 0.5);

                col += em * transmittance * d * stepLen * 3.8 * energyScale;
                transmittance *= exp(-d * s.absorbK * stepLen * 2.2);
                if (transmittance < 0.02) break;
            }
        }
        // Photon ring halo hugging the shadow's silhouette — screen-space and NOT density-
        // gated (it is a lensing phenomenon, visible even where the disk is thin). Two rings:
        // the broad photon-ring glow and a tight bright edge at the photon sphere.
        float impact = length(cross(ro, rd)) / max(length(rd), 1e-4);
        float ringD = (impact - s.coreR * 1.22) * 14.0;
        col += s.ringCol * exp(-ringD * ringD) * 0.40 * (0.55 + 0.45 * level + 0.50 * kick);
        float ringD2 = (impact - s.coreR * 1.06) * 30.0;
        col += float3(0.95, 0.97, 1.00) * exp(-ringD2 * ringD2) * 0.30 * (0.50 + 0.50 * kick);
    }

    // Filmic exposure tone map: highlights roll off smoothly instead of clipping.
    col = 1.0 - exp(-col * 1.15);

    // Vignette + temporal dither to avoid banding (house baseline).
    float2 v = uv - 0.5;
    col *= 1.0 - dot(v, v) * 0.60;
    col += (hash12(uv * 913.0 + frac(t)) - 0.5) * (0.9 / 255.0);

    return float4(saturate(col), 1.0);
}
""";
}