using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the ported Analyzer (Android reference ui/vis/Analyzer.kt): FFT band discrimination,
/// waveform, VU ballistics, beat detection and the silent-decay path, driven by synthetic taps.
/// </summary>
public class AnalyzerTest
{
    /// <summary>Tap that synthesises a continuous mono signal (duplicated to both channels); generator swappable.</summary>
    private sealed class MutableTap : IAudioTap
    {
        public Func<long, float> Gen = _ => 0f;
        private long _pos;
        public int SampleRate { get; set; } = 44100;
        public bool Read(float[] outL, float[] outR, bool playing)
        {
            for (int i = 0; i < outL.Length; i++)
            {
                float v = Gen(_pos++);
                outL[i] = v;
                outR[i] = v;
            }
            return true;
        }
    }

    private static void Steps(Analyzer a, int frames, bool playing = true, long startNs = 0, int msPerFrame = 16)
    {
        long ns = startNs;
        for (int i = 0; i < frames; i++)
        {
            ns += msPerFrame * 1_000_000L;
            a.Update(ns, playing);
        }
    }

    /// <summary>Band index that covers <paramref name="hz"/> with the same layout formula as the Analyzer.</summary>
    private static int BandFor(int rate, double hz)
    {
        double top = Math.Min(17000.0, rate * 0.46);
        double ratio = Math.Pow(top / 36.0, 1.0 / 64);
        int b = (int)Math.Floor(Math.Log(hz / 36.0) / Math.Log(ratio));
        return Math.Clamp(b, 0, 63);
    }

    [Fact]
    public void SineLightsItsOwnBand()
    {
        const int rate = 44100;
        var tap = new MutableTap { SampleRate = rate, Gen = i => 0.5f * MathF.Sin(2f * MathF.PI * 1000f * i / rate) };
        var a = new Analyzer(tap);
        Steps(a, 8);

        int expected = BandFor(rate, 1000);
        Assert.Equal(34, expected); // sanity: 1 kHz sits in band 34 at 44.1 kHz

        int argmax = 0;
        for (int b = 1; b < 64; b++) if (a.Bands[b] > a.Bands[argmax]) argmax = b;
        Assert.Equal(expected, argmax);

        // The bass end must be much darker than the 1 kHz band.
        Assert.True(a.Bands[0] < a.Bands[expected] * 0.5f, $"band0={a.Bands[0]} band34={a.Bands[expected]}");
    }

    [Fact]
    public void SineBandFollowsSampleRateChange()
    {
        // 48 kHz: top is still 17 kHz, so 1 kHz stays in the same band — the layout must be recomputed anyway.
        var tap = new MutableTap { SampleRate = 48000, Gen = i => 0.5f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f) };
        var a = new Analyzer(tap);
        Steps(a, 8);
        int argmax = 0;
        for (int b = 1; b < 64; b++) if (a.Bands[b] > a.Bands[argmax]) argmax = b;
        Assert.Equal(BandFor(48000, 1000), argmax);
    }

    [Fact]
    public void WaveformIsTriggeredAndClamped()
    {
        const int rate = 44100;
        var tap = new MutableTap { SampleRate = rate, Gen = i => 0.8f * MathF.Sin(2f * MathF.PI * 220f * i / rate) };
        var a = new Analyzer(tap);
        Steps(a, 10);

        float maxAbs = 0;
        int signChanges = 0;
        for (int k = 0; k < a.Wave.Length; k++)
        {
            Assert.InRange(a.Wave[k], -1f, 1f);
            maxAbs = Math.Max(maxAbs, MathF.Abs(a.Wave[k]));
            if (k > 0 && (a.Wave[k] >= 0) != (a.Wave[k - 1] >= 0)) signChanges++;
        }
        Assert.True(maxAbs > 0.5f, $"wave too quiet: {maxAbs}");
        Assert.True(signChanges >= 2, $"wave should oscillate: {signChanges} crossings");

        // AGC boosts quiet parts (gain capped at 8x, like the original): a quiet 0.05 signal
        // must end up amplified towards the cap instead of staying at its raw level.
        var quiet = new MutableTap { SampleRate = rate, Gen = i => 0.05f * MathF.Sin(2f * MathF.PI * 220f * i / rate) };
        var a2 = new Analyzer(quiet);
        Steps(a2, 190); // ~3 s for the AGC to adapt (slow attack for quiet signals, like the original)
        float quietMax = 0;
        for (int k = 0; k < a2.Wave.Length; k++) quietMax = Math.Max(quietMax, MathF.Abs(a2.Wave[k]));
        Assert.True(quietMax > 0.3f, $"AGC should boost quiet signal towards the 8x cap: {quietMax}");
    }

    [Fact]
    public void VuRisesWithLoudSignalAndDecaysToSilent()
    {
        const int rate = 44100;
        var tap = new MutableTap { SampleRate = rate, Gen = i => 0.9f * MathF.Sin(2f * MathF.PI * 440f * i / rate) };
        var a = new Analyzer(tap);
        Steps(a, 10);

        Assert.True(a.VuL > 0.4f, $"VU should rise: {a.VuL}");
        Assert.True(a.VuR > 0.4f);
        Assert.True(a.Level > 0.0f);
        Assert.False(a.Silent);

        // Stop playback: everything must fall to rest and go silent.
        Steps(a, 120, playing: false, startNs: 10 * 16_000_000L);
        Assert.True(a.VuL < 0.01f, $"VU should decay: {a.VuL}");
        Assert.True(a.Bands.Max() < 0.01f);
        Assert.True(a.Silent, "analyser should report silent when everything has fallen still");
    }

    [Fact]
    public void BeatTriggersOnBassPulses()
    {
        const int rate = 44100;
        const int onSamples = 4410 * 2;   // ~100 ms bass burst
        const int periodSamples = 4410 * 2; // ~200 ms period -> 5 beats/s
        // Several bass tones so the 14-band bass average passes the 0.3 gate (like real bass-heavy music).
        double[] freqs = { 45, 60, 75, 90, 105, 120, 135 };

        var tap = new MutableTap
        {
            SampleRate = rate,
            Gen = i =>
            {
                if (i % periodSamples >= onSamples) return 0f;
                float v = 0;
                foreach (var f in freqs) v += 0.3f * MathF.Sin(2f * MathF.PI * (float)f * i / rate);
                return v;
            },
        };
        var a = new Analyzer(tap);
        Steps(a, 190); // ~3 s -> ~15 pulses

        Assert.True(a.BeatCount >= 2, $"expected beats, got {a.BeatCount}");
        Assert.InRange(a.Beat, 0f, 1f);
        Assert.True(a.Bass > 0.0f);
    }

    [Fact]
    public void ComplexSignalStaysInRangeAndFinite()
    {
        const int rate = 44100;
        var rnd = new Random(42);
        var tap = new MutableTap
        {
            SampleRate = rate,
            Gen = i =>
                0.4f * MathF.Sin(2f * MathF.PI * 80f * i / rate)
                + 0.3f * MathF.Sin(2f * MathF.PI * 950f * i / rate)
                + 0.1f * MathF.Sin(2f * MathF.PI * 7000f * i / rate)
                + 0.05f * (float)(rnd.NextDouble() * 2 - 1),
        };
        var a = new Analyzer(tap);
        Steps(a, 60);

        foreach (float v in a.Bands) { Assert.False(float.IsNaN(v)); Assert.InRange(v, 0f, 1f); }
        foreach (float v in a.Peaks) { Assert.False(float.IsNaN(v)); Assert.InRange(v, 0f, 1f); }
        foreach (float v in a.Wave) { Assert.False(float.IsNaN(v)); Assert.InRange(v, -1f, 1f); }
        foreach (var t in a.Trail) foreach (float v in t) { Assert.False(float.IsNaN(v)); Assert.InRange(v, -1f, 1f); }
        Assert.InRange(a.VuL, 0f, 1f);
        Assert.InRange(a.VuR, 0f, 1f);
        Assert.InRange(a.Level, 0f, 1f);
        Assert.InRange(a.Bass, 0f, 1f);
        Assert.InRange(a.Treble, 0f, 1f);
        Assert.InRange(a.Beat, 0f, 1f);
        Assert.True(a.HasSignal);
    }

    [Fact]
    public void UnknownSampleRateMeansNoSignal()
    {
        var tap = new MutableTap { SampleRate = 0 };
        var a = new Analyzer(tap);
        Steps(a, 5);
        Assert.False(a.HasSignal);
        Assert.True(a.Silent);
    }

    [Fact]
    public void LowAndHighTonesBothRegister()
    {
        // The band tilt keeps both ends of the spectrum alive: a 50 Hz and a 12 kHz tone must each
        // light their own band despite the tilt compensation being tuned for pink-noise-like music.
        const int rate = 44100;
        var hi = new MutableTap { SampleRate = rate, Gen = i => 0.2f * MathF.Sin(2f * MathF.PI * 12000f * i / rate) };
        var aHi = new Analyzer(hi);
        Steps(aHi, 8);
        var lo = new MutableTap { SampleRate = rate, Gen = i => 0.2f * MathF.Sin(2f * MathF.PI * 50f * i / rate) };
        var aLo = new Analyzer(lo);
        Steps(aLo, 8);

        int hiBand = BandFor(rate, 12000);
        int loBand = BandFor(rate, 50);
        Assert.True(aHi.Bands[hiBand] > 0.3f, $"high tone should register: {aHi.Bands[hiBand]}");
        Assert.True(aLo.Bands[loBand] > 0.3f, $"low tone should register: {aLo.Bands[loBand]}");
    }
}
