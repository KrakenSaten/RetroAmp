namespace RetroAmp.Core;

/// <summary>
/// Pure audio-envelope mapping for the Infinite Architecture visualization (WP G). Everything
/// is driven from the shared <see cref="Analyzer"/> — no second analysis path. The visualisation
/// calls these once per frame to compose the shader parameters from the envelopes; the spatial
/// composition (the corridor geometry, the camera flight) lives in the fragment shader. Pure
/// functions (no GPU/UI state) so the mapping is unit-testable.
///
/// Motion language (mission §10: «an evolving abstract architectural environment. Endless
/// geometric structures. Glass and metal. Luminous edges. Strong perspective. Camera movement
/// through impossible spaces. Music-reactive structural transformations»): bass drives the
/// forward dolly (the camera accelerates through the structures), midrange articulates the
/// corridor's twist/curve («impossible spaces» bending with the music), treble sharpens the
/// luminous edges; beats send a controlled light pulse down the corridor. Quiet passages stay
/// graceful (the follower and the dolly rest near their floors); energetic passages become
/// powerful but controlled — the drive follower's release keeps it smooth (no uncontrolled
/// flashing).
/// </summary>
public static class InfiniteArchitectureAudio
{
    /// <summary>Number of spectrum values handed to the shader (downsampled from 64 bands).</summary>
    public const int ShaderBandCount = VisSpectrum.ShaderBandCount;

    /// <summary>
    /// Energy target for the visual's smoothed drive follower (attack/release): the corridor's
    /// overall motion intensity (dolly + twist rate + edge breathing).
    /// </summary>
    public static float DriveTarget(float level, float bass, float beat) =>
        Math.Clamp(level * 1.0f + bass * 0.5f + beat * 0.25f, 0f, 1f);

    /// <summary>
    /// Forward dolly multiplier (0.70..1.60) from the bass envelope: the camera accelerates
    /// through the structures with the low end («camera movement», bass-driven impulse). The
    /// floor is low on purpose: with silence the flight is a slow drift, so the music-driven
    /// motion stands out (measured audio-vs-silent coupling, probe).
    /// </summary>
    public static float Dolly(float bass) =>
        0.70f + 0.90f * Math.Clamp(bass, 0f, 1f);

    /// <summary>
    /// Corridor twist/curve amount (0.30..1.0) from the mid + treble envelopes: midrange bends
    /// the «impossible space», treble sharpens the fine structural variation.
    /// </summary>
    public static float Twist(float mid, float treble) =>
        0.30f + 0.70f * Math.Clamp(mid * 0.7f + treble * 0.5f, 0f, 1f);

    /// <summary>
    /// Luminous-edge power (0..2) from treble + beat: the glowing edges and the beat light
    /// pulse, kept bounded so peaks stay controlled («delicate highlights», no strobing).
    /// </summary>
    public static float EdgeGlow(float treble, float beat) =>
        Math.Clamp(treble * 1.2f + beat * 0.6f, 0f, 2f);
}