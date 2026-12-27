namespace RetroAmp.App.Visualization;

/// <summary>
/// HLSL sources for the Infinite Architecture visualization (WP G): one vertex stage (fullscreen
/// triangle, mirrors AuroraVisual/CrystalNexusShaders) and one fragment stage that raymarches an
/// endless abstract architectural corridor — repeating ribbed modules of glass and metal with
/// luminous edges, strong perspective and a camera flight through gently warping «impossible»
/// space. Music-reactive structural transformations: bass tightens the rib openings (the
/// corridor breathes), midrange bends the corridor curve, treble sharpens the luminous edges,
/// beats send a controlled light pulse down the corridor. Three built-in looks branch on the
/// variant selector (signature «infinite architecture», «glass cathedral», «monolith drive»).
/// Compiled by the system d3dcompiler via <see cref="GpuBackend.CompileShader"/>.
///
/// Each D3D stage compiles separately, so the shared VSOut struct is defined in both stages
/// (same constraint as AuroraVisual). The Params cbuffer is declared only in the fragment
/// stage — the vertex stage neither reads nor binds it.
///
/// House HLSL lessons applied: no single-argument vector splats (this d3dcompiler path rejects
/// them — X3014), lerp() not mix(), no negative-base pow(), no function pointers.
/// </summary>
internal static class InfiniteArchitectureShaders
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
    float4 u6; // x = beat age (s), y = drive (smoothed energy), z = dolly, w = twist
    float4 u7; // x = edge glow power, y = beat kick (exp-decayed from the beat instant)
};

// ---------------------------------------------------------------- utilities

float hash12(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float3 rotZ(float3 p, float a)
{
    float s = sin(a), c = cos(a);
    return float3(c * p.x - s * p.y, s * p.x + c * p.y, p.z);
}

// ---------------------------------------------------------------- scene parameters (per variant)

struct Scene
{
    float wallX;    // corridor half-width
    float height;   // corridor height (floor y=0, ceiling y=height)
    float moduleL;  // module length along z (rib spacing)
    float ribT;     // rib half-thickness in z
    float dolly;    // base camera speed (units/s)
    float curveK;   // base corridor curve (rad per unit z)
    float rollK;    // camera-roll scale (the «impossible space» tilt)
    float edgeAmp;  // luminous edge amplitude
    float glassMix; // 0 = all metal, 1 = mostly glass panels
    float fogK;     // distance fog coefficient
    float camH;     // camera height
    float accentStrip; // amber accent-strip strength in the reflected environment
    float3 edgeCol;   // luminous edge colour (the corridor lights)
    float3 accentCol; // accent glass/strip colour
    float3 metalCol;  // structure albedo (graphite/steel)
    float3 fogCol;    // vanishing-point fog colour
};

Scene SceneParams(int variant)
{
    Scene s;
    if (variant == 1)
    {
        // «glass cathedral» — tall vertical space, amber-lit glass panels, slower flight.
        s.wallX = 4.6; s.height = 7.6; s.moduleL = 8.0; s.ribT = 0.50;
        s.dolly = 0.85; s.curveK = 0.020; s.rollK = 0.80; s.edgeAmp = 1.00; s.glassMix = 0.85; s.fogK = 0.030;
        s.camH = 2.2;
        s.accentStrip = 0.50;
        s.edgeCol = float3(1.00, 0.72, 0.38);   // amber luminous edges
        s.accentCol = float3(0.55, 0.75, 1.00); // cool glass accent
        s.metalCol = float3(0.060, 0.058, 0.062);
        s.fogCol = float3(0.030, 0.020, 0.012);
    }
    else if (variant == 2)
    {
        // «monolith drive» — fast pass between massive close slabs; minimal edges, strong speed.
        s.wallX = 5.6; s.height = 5.2; s.moduleL = 4.2; s.ribT = 0.75;
        s.dolly = 3.6; s.curveK = 0.055; s.rollK = 1.25; s.edgeAmp = 0.55; s.glassMix = 0.25; s.fogK = 0.055;
        s.camH = 1.7;
        s.accentStrip = 0.10;
        s.edgeCol = float3(0.75, 0.85, 1.00);
        s.accentCol = float3(1.00, 0.60, 0.30);
        s.metalCol = float3(0.050, 0.054, 0.062);
        s.fogCol = float3(0.010, 0.014, 0.024);
    }
    else
    {
        // «infinite architecture» (signature) — endless ribbed corridor, cyan-white edges.
        // The curve is subtle: the corridor reads as built architecture first, «impossible
        // space» second (the twist lives in the monolith variant).
        s.wallX = 3.2; s.height = 4.3; s.moduleL = 6.0; s.ribT = 0.48;
        s.dolly = 1.25; s.curveK = 0.018; s.rollK = 0.55; s.edgeAmp = 1.00; s.glassMix = 0.55; s.fogK = 0.050;
        s.camH = 1.55;
        s.accentStrip = 0.18;
        s.edgeCol = float3(0.62, 0.85, 1.00);   // cyan-white luminous edges
        s.accentCol = float3(1.00, 0.66, 0.32);  // amber glass accent
        s.metalCol = float3(0.065, 0.070, 0.082);
        s.fogCol = float3(0.012, 0.018, 0.032);
    }
    return s;
}

// ---------------------------------------------------------------- corridor geometry

// The «impossible space» warp: the corridor cross-section twists gently along z (music-driven
// curve), so the flight bends through space that could not exist — Escher-like, cheap, stable.
float3 WarpCorridor(float3 p, float curveK)
{
    return rotZ(p, p.z * curveK);
}

// Distance to the nearest rib plane in z (ribs sit at module boundaries z = k*L).
// fmod (not GLSL mod): the argument z + L/2 is non-negative along every marched ray, so the
// truncation semantics match the modular repetition exactly.
float RibPlaneZ(float z, float L) { return abs(fmod(z + L * 0.5, L) - L * 0.5); }

// The corridor shell (floor/ceiling/walls) — positive inside the room, zero at the surfaces.
float ShellSDF(float3 p, Scene s)
{
    return min(min(s.wallX - abs(p.x), p.y), s.height - p.y);
}

// The rib frame at the nearest module boundary: a rectangular ring (outer margin minus the
// opening) extruded in z. The opening breathes with the bass (structural transformation) and
// varies per module (hash) and slowly over time (evolving architecture).
float RibSDF(float3 p, Scene s, float bass, float t, out float openHW, out float moduleIdx)
{
    float L = s.moduleL;
    float ribZ = RibPlaneZ(p.z, L);
    moduleIdx = floor((p.z + L * 0.5) / L);
    float h1 = hash12(float2(moduleIdx, 7.3));

    // Opening half-width: per-module variation + bass breath (ribs tighten with the low end).
    // The margin is generous so the rib reads as a protruding architectural frame, not a bevel.
    openHW = s.wallX - 0.55 - (h1 - 0.5) * 0.45 - 0.14 * bass;
    float openHH = s.height * 0.5 - 0.42;
    float cy = s.height * 0.5;

    float2 rp = float2(abs(p.x), abs(p.y - cy));
    float outer = max(rp.x - (s.wallX + 0.55), rp.y - (cy + 0.55));
    float inner = max(rp.x - openHW, rp.y - openHH);
    float ring2D = max(outer, -inner);
    return max(ring2D, ribZ - s.ribT);
}

// Full scene distance (rib frames union the shell).
float SceneSDF(float3 p, Scene s, float bass, float t, float curveK)
{
    float3 wp = WarpCorridor(p, curveK);
    float openHW, mi;
    float rib = RibSDF(wp, s, bass, t, openHW, mi);
    float shell = ShellSDF(wp, s);
    return min(rib, shell);
}

float3 CalcNormal(float3 p, Scene s, float bass, float t, float curveK)
{
    const float e = 0.0015;
    float openHW, mi;
    float dx = SceneSDF(p + float3(e, 0, 0), s, bass, t, curveK) - SceneSDF(p - float3(e, 0, 0), s, bass, t, curveK);
    float dy = SceneSDF(p + float3(0, e, 0), s, bass, t, curveK) - SceneSDF(p - float3(0, e, 0), s, bass, t, curveK);
    float dz = SceneSDF(p + float3(0, 0, e), s, bass, t, curveK) - SceneSDF(p - float3(0, 0, e), s, bass, t, curveK);
    return normalize(float3(dx, dy, dz) + 1e-6);
}

// ---------------------------------------------------------------- materials + lighting

// The designed environment the metal/glass reflects — a dark graphite dome with the corridor's
// own luminous edges reflected as bands (cyan-white strips + amber accent). Distinct palette
// from Liquid Chromium's studio: here the light comes from the architecture itself.
float3 ArchEnvironment(float3 r, Scene s, float glow)
{
    float up = saturate(r.y);
    float3 col = lerp(float3(0.018, 0.022, 0.034), float3(0.034, 0.042, 0.060), up);
    col = lerp(col, float3(0.010, 0.012, 0.020), saturate(-r.y));
    // Corridor light strips reflected as horizontal bands (the rib lights).
    float s1 = r.y - 0.30;
    float s2 = r.y + 0.25;
    col += s.edgeCol * exp(-s1 * s1 * 90.0) * 0.65;
    col += s.accentCol * exp(-s2 * s2 * 200.0) * s.accentStrip;
    // Ceiling cove wash (the architecture's own light spills downward).
    col += s.edgeCol * 0.14 * smoothstep(0.30, 1.0, r.y);
    return col * glow;
}

// Luminous edge glow at a surface point: the rib inner-edge band + floor/wall and wall/ceiling
// junction lines + the beat light pulse travelling down the corridor.
float EdgeGlowAt(float3 p, Scene s, float ribZ, float beatAge, float kick, float edgePower, float moduleRnd)
{
    float cy = s.height * 0.5;
    float openHH = s.height * 0.5 - 0.42;
    // Rib inner-edge band (on the rib face bordering the opening) — crisp strips. The margins
    // match RibSDF's opening (0.55 wide, 0.42 tall).
    float innerBand = max(abs(p.x) - (s.wallX - 0.55), abs(p.y - cy) - openHH);
    float ribEdge = exp(-innerBand * innerBand * 90.0) * exp(-ribZ * ribZ * 25.0);
    // Junction lines: floor/wall and wall/ceiling (products only — glow where two surfaces
    // meet, not uniformly across a surface).
    float jx = exp(-(s.wallX - abs(p.x)) * (s.wallX - abs(p.x)) * 50.0);
    float jf = exp(-p.y * p.y * 50.0);
    float jc = exp(-(s.height - p.y) * (s.height - p.y) * 50.0);
    float junction = jx * jf + jx * jc;
    // Beat light pulse travelling along +z (controlled, decaying — never a strobe).
    float pulse = sin(p.z * 0.9 - beatAge * 11.0) * exp(-beatAge * 2.1) * (0.4 + 0.6 * kick);
    // Per-module rhythm: each bay's edges burn at a slightly different level (structural
    // variation — the corridor is not a uniform zoom loop).
    float rhythm = 0.75 + 0.50 * moduleRnd;
    float glow = (ribEdge * 1.0 + junction * 0.5) * (0.55 + 0.45 * edgePower) * rhythm
               + max(pulse, 0.0) * 0.6;
    return glow * s.edgeAmp;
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
    float dolly = u6.z;
    float twist = u6.w;
    float edgePower = u7.x;
    float kick = u7.y;

    Scene s = SceneParams(variant);

    // Centred, aspect-corrected coords: y in [-1,1], x in [-aspect,aspect].
    float2 sc = (uv - 0.5) * 2.0;
    sc.x *= aspect;

    // ---- camera: constant graceful flight (the mission's «camera movement»), gentle sway +
    // bob + music-modulated roll; the beat adds a bounded push. Music transforms the
    // STRUCTURES around the flight (bass breath, midrange bend, treble edges, beat pulse). ----
    float camZ = t * s.dolly + 0.22 * kick + 0.30 * sin(t * 0.23);
    float3 ro = float3(0.22 * sin(t * 0.31), s.camH + 0.10 * sin(t * 0.47 + 1.3), camZ);
    float roll = 0.045 * sin(t * 0.19) * (0.5 + 0.5 * twist) * s.rollK;
    float3 fw = normalize(float3(0.06 * sin(t * 0.13), 0.015 * sin(t * 0.21 + 2.0), 1.0));
    float3 rg = normalize(cross(fw, float3(0.0, 1.0, 0.0)));
    float3 up = cross(rg, fw);
    // Roll the camera basis (impossible-space tilt).
    float cr = cos(roll), sr = sin(roll);
    float3 rg2 = rg * cr + up * sr;
    float3 up2 = up * cr - rg * sr;
    float3 rd = normalize(fw * 1.35 + rg2 * sc.x + up2 * sc.y);

    float curveK = s.curveK * (0.45 + 1.10 * twist);

    // ---- raymarch the corridor (interior tracing: step by distance-to-surface) ----
    const int STEPS = 88;
    const float MAX_DIST = 42.0;
    float tHit = -1.0;
    float tCur = 0.05;
    for (int stp = 0; stp < STEPS; stp++)
    {
        float3 p = ro + rd * tCur;
        float d = SceneSDF(p, s, bass, t, curveK);
        if (d < 0.0025) { tHit = tCur; break; }
        tCur += max(d * 0.85, 0.012); // slight under-relaxation for stability
        if (tCur > MAX_DIST) break;
    }

    // Vanishing-point glow: the corridor dissolves into luminous distance («endless»).
    float vp = pow(saturate(dot(rd, fw)), 6.0);
    float3 fogTint = s.fogCol + s.edgeCol * vp * 0.20 * (0.6 + 0.4 * level);

    float3 col;
    if (tHit < 0.0)
    {
        col = fogTint; // ray escaped the marched range: pure vanishing-point fog
    }
    else
    {
        float3 p = ro + rd * tHit;
        float3 wp = WarpCorridor(p, curveK);
        float3 n = CalcNormal(p, s, bass, t, curveK);
        float ribZ = RibPlaneZ(wp.z, s.moduleL);
        float openHW, mi;
        float ribD = RibSDF(wp, s, bass, t, openHW, mi);
        float shellD = ShellSDF(wp, s);
        bool isRib = ribD < shellD + 0.02;

        // Material selection: ribs + frames are metal; wall/floor/ceiling panels are glass
        // between the module frames (glassMix controls how much glass the variant carries).
        float panelZ = frac((wp.z + s.moduleL * 0.5) / s.moduleL * 2.0);
        float panelMask = (1.0 - smoothstep(0.30, 0.34, abs(panelZ - 0.5))) // glass between frames
                        * smoothstep(s.ribT + 0.10, s.ribT + 0.30, ribZ);
        float glass = isRib ? 0.0 : panelMask * s.glassMix;

        // Reflection + fresnel shading (metal: tinted F0; glass: dark tint, strong reflectance).
        float3 V = -rd;
        float ndv = saturate(dot(n, V));
        float fres = pow(1.0 - ndv, 5.0);
        float3 R = reflect(rd, n);
        float3 env = ArchEnvironment(R, s, 1.0 + 0.30 * level + 0.20 * kick);

        float3 albedo = lerp(s.metalCol, float3(0.015, 0.022, 0.035), glass);
        float3 F0 = lerp(float3(0.42, 0.45, 0.50), s.accentCol * 0.50, glass);
        float3 fresnel = F0 + (1.0 - F0) * fres;
        col = env * fresnel * lerp(1.0, 0.85, glass);

        // Fake GI: the luminous edges tint nearby surfaces (the corridor lights are the
        // only light sources — surfaces facing them pick up their colour).
        float moduleRnd = hash12(float2(mi, 11.9));
        float glow = EdgeGlowAt(wp, s, ribZ, beatAge, kick, edgePower, moduleRnd);
        float giDir = saturate(0.35 + 0.65 * ndv);
        col += s.edgeCol * glow * 0.12 * giDir;

        // The luminous edges themselves (emissive strips on the hit surface).
        col += s.edgeCol * glow * (isRib ? 1.00 : 0.35);
        col += s.accentCol * glow * glass * 0.30;

        // Panel seams on the shell surfaces: thin LUMINOUS seams (not dark grooves — the
        // surfaces are near-black, so darkening them is invisible). Faint light seams give
        // the walls, floor and ceiling modular logic: built architecture, not smooth boxes.
        // Seams run across the corridor (z) on every surface; walls additionally get
        // horizontal (y) seams. (The floor must NOT use the y-axis seam — y is constant there.)
        if (!isRib)
        {
            float gz = abs(frac(wp.z * 0.85) - 0.5);
            float seam = 1.0 - smoothstep(0.470, 0.495, gz);
            if (abs(n.x) > 0.5)
            {
                float gy = abs(frac(wp.y * 0.85) - 0.5);
                seam = max(seam, 1.0 - smoothstep(0.470, 0.495, gy));
            }
            col += s.edgeCol * seam * 0.16 * (0.6 + 0.4 * edgePower);
        }

        // Distance fog toward the vanishing-point glow (strong perspective, «endless»).
        float fog = 1.0 - exp(-tHit * s.fogK);
        col = lerp(col, fogTint, fog);
    }

    // Filmic exposure tone map: highlights roll off smoothly instead of clipping.
    col = 1.0 - exp(-col * 1.15);

    // Vignette + temporal dither to avoid banding (house baseline).
    float2 v = uv - 0.5;
    col *= 1.0 - dot(v, v) * 0.60;
    col += (hash12(uv * 913.0 + frac(t)) - 0.5) * (1.2 / 255.0);

    return float4(saturate(col), 1.0);
}
""";
}