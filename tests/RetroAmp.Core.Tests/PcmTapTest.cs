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

    // ---- perf/sync M1: output-latency compensation (PcmTap.OutputLatencyUs) ----

    [Fact]
    public void LatencyCompensationShiftsTheWindowToTheHeardPosition()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(10000), 2, ptsMs: 0);
        tap.Position(0); // anchor: frame 0 at 0 us, wall clock 0
        tap.OutputLatencyUs = 50_000; // 50 ms handoff→heard latency

        // +100 ms heard: uncompensated the window would end at frame 4410 (handoff side);
        // compensated it ends at the true heard position 100 - 50 = 50 ms -> frame 2205.
        clock.Ns = 100_000_000L;
        var l = new float[100];
        var r = new float[100];
        Assert.True(tap.Read(l, r, true));
        Assert.Equal(2105 / 32768f, l[0], 5);  // window [2105, 2205)
        Assert.Equal(2204 / 32768f, l[99], 5);
    }

    [Fact]
    public void LatencyCompensationReadsDataWrittenBeforeTheCurrentAnchor()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(10000), 2, ptsMs: 0);   // block A: frames 0..9999 at 0..226 ms
        tap.Position(0);
        tap.Write(RampFrames(10000), 2, ptsMs: 226); // block B: anchor moves to frame 10000 @ 226 ms
        tap.Position(226_000);
        tap.OutputLatencyUs = 200_000; // 200 ms

        // +50 ms heard: 226 + 50 - 200 = 76 ms -> end = 10000 + (76-226)*44.1 = 3385,
        // window [3285, 3385) — inside block A: the compensation must read pre-anchor ring data.
        clock.Ns = 50_000_000L;
        var l = new float[100];
        var r = new float[100];
        Assert.True(tap.Read(l, r, true));
        Assert.Equal(3285 / 32768f, l[0], 5);
        Assert.Equal(3384 / 32768f, l[99], 5);
    }

    [Fact]
    public void LatencyCompensationIsIgnoredWhenPaused()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(10000), 2, ptsMs: 0);
        tap.Position(200_000); // heard 200 ms -> end frame 8820, window [7820, 8820)
        tap.OutputLatencyUs = 200_000;

        clock.Ns = 50_000_000L; // wall time advances, but paused: no extrapolation, no compensation
        var l = new float[100];
        var r = new float[100];
        Assert.True(tap.Read(l, r, playing: false));
        Assert.Equal(8720 / 32768f, l[0], 5); // window [8720, 8820)
    }

    [Fact]
    public void LatencyCompensationCombinesWithTheHeardAdvanceClamp()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(10000), 2, ptsMs: 0);
        tap.Position(0);
        tap.Write(RampFrames(10000), 2, ptsMs: 226);
        tap.Position(226_000);
        tap.OutputLatencyUs = 200_000;

        // +300 ms elapsed clamps to 120 ms BEFORE the compensation: heard = 226 + 120 - 200 =
        // 146 ms -> end = 10000 + (146-226)*44.1 = 6472, window [6372, 6472).
        clock.Ns = 300_000_000L;
        var l = new float[100];
        var r = new float[100];
        Assert.True(tap.Read(l, r, true));
        Assert.Equal(6372 / 32768f, l[0], 5);
        Assert.Equal(6471 / 32768f, l[99], 5);
    }

    [Fact]
    public void LatencyLargerThanAvailableDataDegradesGracefully()
    {
        var clock = new Clock();
        var tap = new PcmTap(clock.Now);
        tap.Configure(44100, 2);
        tap.Write(RampFrames(100), 2, ptsMs: 0); // only 100 frames before the anchor
        tap.Position(0);
        tap.OutputLatencyUs = 200_000;

        // heard = 10 - 200 = -190 ms -> first < 0: the guard returns "no data" (visualisation
        // decays) instead of reading out of range or throwing.
        clock.Ns = 10_000_000L;
        var l = new float[100];
        var r = new float[100];
        Assert.False(tap.Read(l, r, true));
    }
}
