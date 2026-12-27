using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Unit tests for the shared WP G spectrum-band maths (<see cref="VisSpectrum"/>): the mid-band
/// envelope and the 64→N downsample (array + zero-allocation span overload) that the Liquid
/// Chromium, Event Horizon and Infinite Architecture shaders consume. Pure logic; the GPU
/// rendering itself is verified via the probe harness/live smoke.
/// </summary>
public class VisSpectrumTest
{
    [Fact]
    public void MidLevelAveragesTheMidBandRange()
    {
        // 64 bands: bass = first 14, treble = last 20, mids = the 30 in between.
        var bands = new float[Analyzer.BandCount];
        for (int i = 0; i < bands.Length; i++) bands[i] = 0.5f;
        // Make bass and treble distinctive so a wrong range would show up.
        for (int i = 0; i < VisSpectrum.BassBandCount; i++) bands[i] = 0.0f;
        for (int i = Analyzer.BandCount - VisSpectrum.TrebleBandCount; i < bands.Length; i++) bands[i] = 1.0f;

        Assert.Equal(0.5f, VisSpectrum.MidLevel(bands), 3);
        Assert.Equal(Analyzer.BandCount,
            VisSpectrum.BassBandCount + VisSpectrum.TrebleBandCount + VisSpectrum.MidBandCount);
    }

    [Fact]
    public void MidLevelReturnsZeroWhenBandsAreTooFew()
    {
        Assert.Equal(0f, VisSpectrum.MidLevel(new float[10]));
        Assert.Equal(0f, VisSpectrum.MidLevel(Array.Empty<float>()));
    }

    [Fact]
    public void MidLevelReadsTheAnalyzerBands()
    {
        var tap = new ZeroTap();
        var analyzer = new Analyzer(tap);
        for (int i = 0; i < Analyzer.BandCount; i++) analyzer.Bands[i] = 0.25f;
        // Bass and treble bands zeroed via reflection-free path: set the full array, then only
        // the mid range matters — fill mids distinctly.
        for (int i = 0; i < VisSpectrum.BassBandCount; i++) analyzer.Bands[i] = 0f;
        for (int i = Analyzer.BandCount - VisSpectrum.TrebleBandCount; i < Analyzer.BandCount; i++) analyzer.Bands[i] = 1f;
        Assert.Equal(0.25f, VisSpectrum.MidLevel(analyzer), 3);
    }

    [Fact]
    public void DownsampleBandsAveragesContiguousGroups()
    {
        var bands = new float[64];
        for (int i = 0; i < 64; i++) bands[i] = i; // 0..63
        var result = VisSpectrum.DownsampleBands(bands, 16);
        Assert.Equal(16, result.Length);
        // Each output averages 4 contiguous inputs: [0]=avg(0..3)=1.5, [15]=avg(60..63)=61.5.
        Assert.Equal(1.5f, result[0], 3);
        Assert.Equal(61.5f, result[15], 3);
        // Monotonic increase for a monotonic input.
        for (int i = 1; i < result.Length; i++) Assert.True(result[i] > result[i - 1]);
    }

    [Fact]
    public void DownsampleBandsHandlesEdgeTargets()
    {
        var bands = new float[64];
        Assert.Empty(VisSpectrum.DownsampleBands(bands, 0));
        Assert.Single(VisSpectrum.DownsampleBands(bands, 1)); // whole range averaged
        Assert.Equal(64, VisSpectrum.DownsampleBands(bands, 64).Length); // identity length
    }

    [Fact]
    public void SpanOverloadMatchesTheArrayOverload()
    {
        // The zero-allocation hot-path overload must be byte-identical to the allocating one.
        var bands = new float[64];
        var rnd = new Random(7);
        for (int i = 0; i < 64; i++) bands[i] = (float)rnd.NextDouble();
        foreach (int target in new[] { 1, 4, 16, 32, 64 })
        {
            var expected = VisSpectrum.DownsampleBands(bands, target);
            var actual = new float[target];
            VisSpectrum.DownsampleBands(bands, actual);
            Assert.Equal(expected, actual);
        }
    }

    private sealed class ZeroTap : IAudioTap
    {
        public int SampleRate => 44100;
        public bool Read(float[] outL, float[] outR, bool playing)
        {
            Array.Clear(outL);
            Array.Clear(outR);
            return playing;
        }
    }
}