namespace RetroAmp.Core;

/// <summary>
/// Shared spectrum-band maths for the WP G original visualizations (Liquid Chromium, Event
/// Horizon, Infinite Architecture): the mid-band envelope and the 64→N band downsample the
/// shader uniforms need. Pure (no GPU/UI state) so the audio→parameter mapping is unit-testable.
/// Mirrors the helpers in <see cref="CrystalNexusAudio"/> (WP F) — kept separate so the
/// verified Crystal Nexus path stays byte-for-byte unchanged.
/// </summary>
public static class VisSpectrum
{
    // Mirror the Analyzer's band layout: the 14 lowest bands (up to ~140 Hz) are bass, the top
    // 20 bands are treble; everything in between is "mids".
    public const int BassBandCount = CrystalNexusAudio.BassBandCount;
    public const int TrebleBandCount = CrystalNexusAudio.TrebleBandCount;
    public const int MidBandCount = Analyzer.BandCount - BassBandCount - TrebleBandCount;

    /// <summary>Number of spectrum values the WP G shader uniforms carry (downsampled from 64 bands).</summary>
    public const int ShaderBandCount = 16;

    /// <summary>Mid-band envelope 0..1: the mean of the bands between bass and treble.</summary>
    public static float MidLevel(IReadOnlyList<float> bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count < BassBandCount + TrebleBandCount) return 0f;
        float sum = 0;
        for (int b = BassBandCount; b < bands.Count - TrebleBandCount; b++) sum += bands[b];
        return sum / MidBandCount;
    }

    /// <summary>Mid-band envelope 0..1 from the shared Analyzer's band array.</summary>
    public static float MidLevel(Analyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        return MidLevel(analyzer.Bands);
    }

    /// <summary>
    /// Downsample the 64-band spectrum to <paramref name="target"/> values (0..1) for the shader
    /// uniforms by averaging contiguous groups (low → high frequency). Returns a new array.
    /// </summary>
    public static float[] DownsampleBands(IReadOnlyList<float> bands, int target)
    {
        var result = new float[Math.Max(0, target)];
        DownsampleBands(bands, result);
        return result;
    }

    /// <summary>
    /// Zero-allocation overload: downsample into a caller-owned buffer (the render-loop hot path
    /// reuses one array per visual instead of allocating every frame).
    /// </summary>
    public static void DownsampleBands(IReadOnlyList<float> bands, Span<float> destination)
    {
        ArgumentNullException.ThrowIfNull(bands);
        int n = bands.Count;
        int target = destination.Length;
        for (int i = 0; i < target; i++)
        {
            int lo = (int)((long)i * n / target);
            int hi = (int)((long)(i + 1) * n / target);
            if (hi <= lo) hi = lo + 1;
            float sum = 0;
            int count = 0;
            for (int b = lo; b < hi && b < n; b++) { sum += bands[b]; count++; }
            destination[i] = count > 0 ? sum / count : 0f;
        }
    }
}