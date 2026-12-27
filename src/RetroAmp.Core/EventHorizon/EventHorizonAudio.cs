namespace RetroAmp.Core;

/// <summary>
/// Pure audio-envelope mapping for the Event Horizon visualization (WP G). Everything is
/// driven from the shared <see cref="Analyzer"/> — no second analysis path. The visualisation
/// calls these once per frame to compose the shader parameters from the envelopes; the spatial
/// composition (the vortex geometry, the particle field) lives in the fragment shader. Pure
/// functions (no GPU/UI state) so the mapping is unit-testable.
///
/// Motion language (mission §10: «deep-space-inspired audiovisual environment. Three-dimensional
/// particle fields. Gravitational movement. Central vortex. Strong spatial depth. Blue-white
/// lighting. Musical disturbances and delicate highlights»): bass drives the gravitational
/// infall (the spiral field accelerates inward and the disk pulses), midrange articulates the
/// turbulence of the spiral arms, treble sharpens the delicate highlights (dust glints and the
/// photon-ring shimmer). Quiet passages stay graceful (the follower and the infall rest near
/// their floors); energetic passages become powerful but controlled — the drive follower's
/// release keeps it smooth (no uncontrolled flashing).
/// </summary>
public static class EventHorizonAudio
{
    /// <summary>Number of spectrum values handed to the shader (downsampled from 64 bands).</summary>
    public const int ShaderBandCount = VisSpectrum.ShaderBandCount;

    /// <summary>
    /// Energy target for the visual's smoothed drive follower (attack/release): the vortex's
    /// overall motion intensity (spiral speed + turbulence rate).
    /// </summary>
    public static float DriveTarget(float level, float bass, float beat) =>
        Math.Clamp(level * 1.0f + bass * 0.5f + beat * 0.25f, 0f, 1f);

    /// <summary>
    /// Gravitational infall multiplier (0.30..1.30) from the bass envelope: the rate at which
    /// the spiral density field sweeps inward («gravitational movement», bass-driven impulse).
    /// The floor is low on purpose: with silence the vortex drifts almost still, so the
    /// music-driven motion stands out (measured audio-vs-silent coupling, probe).
    /// </summary>
    public static float Infall(float bass) =>
        0.30f + 1.00f * Math.Clamp(bass, 0f, 1f);

    /// <summary>
    /// Turbulence amplitude (0.15..1.0) from the mid + treble envelopes: midrange articulates
    /// the spiral-arm turbulence, treble sharpens the fine structure («musical disturbances»).
    /// </summary>
    public static float Turbulence(float mid, float treble) =>
        0.15f + 0.85f * Math.Clamp(mid * 0.7f + treble * 0.5f, 0f, 1f);

    /// <summary>
    /// Delicate-highlight power (0..2) from treble + beat: dust glints and photon-ring shimmer
    /// («delicate highlights»), kept bounded so peaks stay controlled.
    /// </summary>
    public static float Glint(float treble, float beat) =>
        Math.Clamp(treble * 1.2f + beat * 0.6f, 0f, 2f);
}