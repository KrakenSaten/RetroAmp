namespace RetroAmp.Core;

/// <summary>
/// Pure audio-envelope helpers for the Crystal Nexus visualization (WP F). The shared
/// <see cref="Analyzer"/> already provides the bass/treble/level envelopes, the beat pulse and
/// the 64-band spectrum; Crystal Nexus additionally derives a mid-band envelope and a
/// downsampled spectrum for its shader uniforms. These functions are pure (no GPU/UI state) so
/// the audio→parameter mapping is unit-testable; the visualization calls them once per frame.
/// No second analysis path is added — everything reads the shared Analyzer.
/// </summary>
public static class CrystalNexusAudio
{
    // Mirror the Analyzer's band layout: the 14 lowest bands (up to ~140 Hz) are bass, the top
    // 20 bands are treble; everything in between is "mids". Kept as constants here so the shader
    // mapping and its unit tests agree with the analyser without reaching into its internals.
    public const int BassBandCount = 14;
    public const int TrebleBandCount = 20;
    public const int MidBandCount = Analyzer.BandCount - BassBandCount - TrebleBandCount;

    /// <summary>Number of spectrum values handed to the shader (downsampled from 64 bands).</summary>
    public const int ShaderBandCount = 16;

    /// <summary>Mid-band envelope 0..1: the mean of the bands between bass and treble.</summary>
    public static float MidLevel(Analyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        return MidLevel(analyzer.Bands);
    }

    /// <summary>Mid-band envelope 0..1 from a raw band array (mean of the mid range).</summary>
    public static float MidLevel(IReadOnlyList<float> bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count < BassBandCount + TrebleBandCount) return 0f;
        float sum = 0;
        for (int b = BassBandCount; b < bands.Count - TrebleBandCount; b++) sum += bands[b];
        return sum / MidBandCount;
    }

    /// <summary>
    /// Downsample the 64-band spectrum to <paramref name="target"/> values (0..1) for the shader
    /// uniforms by averaging contiguous groups (low → high frequency). Returns a new array.
    /// </summary>
    public static float[] DownsampleBands(IReadOnlyList<float> bands, int target)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (target <= 0) return Array.Empty<float>();
        var result = new float[target];
        int n = bands.Count;
        for (int i = 0; i < target; i++)
        {
            int lo = (int)((long)i * n / target);
            int hi = (int)((long)(i + 1) * n / target);
            if (hi <= lo) hi = lo + 1;
            float sum = 0;
            int count = 0;
            for (int b = lo; b < hi && b < n; b++) { sum += bands[b]; count++; }
            result[i] = count > 0 ? sum / count : 0f;
        }
        return result;
    }
}