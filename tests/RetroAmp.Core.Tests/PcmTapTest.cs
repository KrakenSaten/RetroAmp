using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the ported AudioTap (Android playback/AudioTap.kt) as PcmTap: ring buffer, position
/// anchor, heard-position read window and the mono->stereo duplication. Uses an injected clock.
/// At 44.1 kHz, 1 ms of heard time = 44.1 frames; the heard advance is clamped to 120 ms.
/// </summary>
public class PcmTapTest
{
    private sealed class Clock
    {
        public long Ns;
        public long Now() => Ns;
    }

    private static float[] RampFrames(int frames)
    {
        // Frame k gets value k/32768f on both channels, so read windows can be verified exactly.
        var block = new float[frames * 2];
        for (int i = 0; i < frames; i++) { block[i * 2] = i / 32768f; block[i * 2 + 1] = i / 32768f; }
        return block;
    }

    [Fact]
    public void ReadReturnsFalseWithoutData()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);

        var l = new float[Analyzer.FftSize];
        var r = new float[Analyzer.FftSize];
        Assert.False(tap.Read(l, r, true)); // nothing written yet
    }

    [Fact]
    public void ReadFollowsHeardPosition()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);

        var block = RampFrames(1000);
        tap.Write(block, 2, ptsMs: 0);
        tap.Position(0); // anchor: frame 0 at 0 us, wall clock 0

        var l = new float[100];
        var r = new float[100];

        // Heard position 0 ms: window would end at frame 0 -> first < 0 -> no data.
        Assert.False(tap.Read(l, r, true));

        // The heard advance is clamped to 120 ms (5292 frames at 44.1 kHz) > 1000 written -> no data.
        clock.Ns = 500_000_000L;
        Assert.False(tap.Read(l, r, true));

        // Fresh tap, 10 ms heard: end = 441, window = frames [341, 441).
        clock.Ns = 0;
        var tap2 = new PcmTap(clock.Now);
        tap2.Configure(44100, 2);
        tap2.Write(RampFrames(1000), 2, ptsMs: 0);
        tap2.Position(0);
        clock.Ns = 10_000_000L; // +10 ms
        Assert.True(tap2.Read(l, r, true));
        Assert.Equal(341 / 32768f, l[0], 5);
        Assert.Equal(440 / 32768f, l[99], 5);
    }

    [Fact]
    public void PausedPlaybackDoesNotAdvanceTheWindow()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(10000), 2, ptsMs: 0);
        tap.Position(200_000); // heard 200 ms -> end frame 8820, window [7820, 8820)

        clock.Ns = 50_000_000L; // wall time advances...
        var l = new float[1000];
        var r = new float[1000];
        Assert.True(tap.Read(l, r, playing: false));
        Assert.Equal(7820 / 32768f, l[0], 5);

        clock.Ns = 150_000_000L; // ...but with playing=false the paused window must not move
        Assert.True(tap.Read(l, r, playing: false));
        Assert.Equal(7820 / 32768f, l[0], 5);
    }

    [Fact]
    public void MonoIsDuplicatedToBothChannels()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 1);
        var block = new float[3000];
        for (int i = 0; i < 3000; i++) block[i] = i / 32768f;
        tap.Write(block, 1, ptsMs: 0);
        tap.Position(0);
        clock.Ns = 50_000_000L; // +50 ms -> heard frame 2205, window [157, 2205)

        var l = new float[Analyzer.FftSize];
        var r = new float[Analyzer.FftSize];
        Assert.True(tap.Read(l, r, true));
        for (int i = 0; i < 100; i++) Assert.Equal(l[i], r[i]);
    }

    [Fact]
    public void ReadWindowWrapsAroundTheRing()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 1);

        // Write more than the ring size (1<<17) so frames wrap inside the buffer.
        int total = (1 << 17) + 3000;
        var block = new float[total];
        for (int i = 0; i < total; i++) block[i] = i % 1000 / 32768f;
        tap.Write(block, 1, ptsMs: 0);

        // Position the heard clock so the window straddles the wrap point (index 1<<17).
        long posUs = (long)((total - 1024) * 1_000_000L / 44100);
        tap.Position(posUs);
        clock.Ns = 0;

        var l = new float[Analyzer.FftSize];
        var r = new float[Analyzer.FftSize];
        Assert.True(tap.Read(l, r, playing: false));
        // Mirror the tap's frame arithmetic: end = posUs * rate / 1e6 (integer), window = [end-2048, end).
        int end = (int)(posUs * 44100L / 1_000_000L);
        int start = end - Analyzer.FftSize;
        Assert.True(end > (1 << 17) && start < (1 << 17), "test must actually cross the wrap point");
        for (int i = 0; i < Analyzer.FftSize; i++)
        {
            long frame = start + i;
            Assert.Equal(frame % 1000 / 32768f, l[i], 5);
        }
    }

    [Fact]
    public void DiscontinuityAndConfigureResetTheAnchor()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(new float[200], 2, 0); // 100 frames
        tap.Position(0);
        clock.Ns = 1_000_000L; // +1 ms -> end frame 44, window [34, 44)

        var l = new float[10];
        Assert.True(tap.Read(l, l, true));

        tap.Discontinuity();
        Assert.False(tap.Read(l, l, true));

        tap.Write(new float[200], 2, 500); // next 100 frames, pts 500 ms
        tap.Position(500_000);
        clock.Ns += 1_000_000L;
        Assert.True(tap.Read(l, l, true));

        tap.Configure(0, 0);
        Assert.Equal(0, tap.SampleRate);
        Assert.False(tap.Supported);
        Assert.False(tap.Read(l, l, true));
    }

    [Fact]
    public void SamplesAreClampedToUnitRange()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        // 4 stereo frames: (5,-5), (0.5,-0.5), (0,0), (0,0) — interleaved.
        tap.Write(new float[] { 5f, -5f, 0.5f, -0.5f, 0f, 0f, 0f, 0f }, 2, 0);
        tap.Position(0);
        clock.Ns = 100_000L; // +100 us -> end frame 4, window = all 4 frames

        var l = new float[4];
        var r = new float[4];
        Assert.True(tap.Read(l, r, true));
        Assert.Equal(1f, l[0]);   // left of frame 0, clamped
        Assert.Equal(0.5f, l[1]); // left of frame 1
        Assert.Equal(-1f, r[0]);  // right of frame 0, clamped
        Assert.Equal(-0.5f, r[1]);
    }
}
