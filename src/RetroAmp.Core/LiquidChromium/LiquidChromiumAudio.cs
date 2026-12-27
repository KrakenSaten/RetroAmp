namespace RetroAmp.Core;

/// <summary>
/// Pure audio-envelope mapping for the Liquid Chromium visualization (WP G). Everything is
/// driven from the shared <see cref="Analyzer"/> — no second analysis path. The visualisation
/// calls these once per frame to compose the shader parameters from the envelopes; the spatial
/// composition (where the motion happens) lives in the fragment shader. Pure functions
/// (no GPU/UI state) so the mapping is unit-testable.
///
/// Motion language (mission §10: «reflective, fluid metallic sculpture. Organic deformation.
/// Music-reactive surface motion»): heavy, liquid swells — the bass envelope drives the
/// sculpture's primary expansion/impulse, the midrange articulates the surface ripple, and
/// the treble sharpens the specular glints. Quiet passages stay graceful (the follower and
/// the swell both rest near their floors); energetic passages swell powerfully but smoothly
/// (the drive follower's release keeps it controlled — no uncontrolled flashing).
/// </summary>
public static class LiquidChromiumAudio
{
    /// <summary>Number of spectrum values handed to the shader (downsampled from 64 bands).</summary>
    public const int ShaderBandCount = VisSpectrum.ShaderBandCount;

    /// <summary>
    /// Energy target for the visual's smoothed drive follower (attack/release): the liquid
    /// sculpture's overall motion intensity. A strong bass contribution (0.5 — vs 0.25 in the
    /// Crystal Nexus mapping): the swell is a primary motion, not a side effect of level.
    /// </summary>
    public static float DriveTarget(float level, float bass, float beat) =>
        Math.Clamp(level * 1.0f + bass * 0.5f + beat * 0.25f, 0f, 1f);

    /// <summary>
    /// Surface swell multiplier (0.85..1.30) from the bass envelope: the sculpture's bass-driven
    /// expansion («bass-driven expansion and impulses»).
    /// </summary>
    public static float Swell(float bass) =>
        0.85f + 0.45f * Math.Clamp(bass, 0f, 1f);

    /// <summary>
    /// Ripple amplitude (0.35..1.0) from the mid + treble envelopes: midrange articulates the
    /// fluid surface, treble sharpens the fine ripples («midrange-driven articulation»).
    /// </summary>
    public static float Ripple(float mid, float treble) =>
        0.35f + 0.65f * Math.Clamp(mid * 0.7f + treble * 0.5f, 0f, 1f);

    /// <summary>
    /// Specular glint power (0..2) from treble + beat: crisp highlights on the chrome
    /// («treble-driven highlights»), kept bounded so peaks stay controlled.
    /// </summary>
    public static float Glint(float treble, float beat) =>
        Math.Clamp(treble * 1.2f + beat * 0.6f, 0f, 2f);
}