using NAudio.Wave;
using RetroAmp.App.Audio;
using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Audio.Tests;

/// <summary>
/// M2.1 seek regressions on the real output path: a seek must never change the playback state,
/// the reported position must be absolute after a seek, and the MP3 discard-read seek accounting
/// must be garbage-tolerant (NAudio/Media Foundation can return buffers with uninitialised tails).
/// The first two use generated WAV files on the real WASAPI device (non-MP3 = synchronous seek);
/// the discard-accounting tests exercise <see cref="TrackChain.DiscardThrough"/> directly.
/// </summary>
public class SeekBehaviourTest : IDisposable
{
    private readonly string _dir;
    private readonly List<IDisposable> _disposables = new();

    public SeekBehaviourTest()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroamp-seek-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
            try { d.Dispose(); } catch (Exception) { }
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static string MakeToneWav(string dir, string name, double freq, int seconds = 2, int rate = 44100)
    {
        string path = Path.Combine(dir, name);
        var fmt = new WaveFormat(rate, 16, 2);
        using (var w = new WaveFileWriter(path, fmt))
        {
            int frames = rate * seconds;
            var buf = new byte[frames * 4];
            for (int i = 0; i < frames; i++)
            {
                double t = i / (double)rate;
                short l = (short)(Math.Sin(2 * Math.PI * freq * t) * 8000);
                short r = (short)(Math.Sin(2 * Math.PI * freq * 1.5 * t) * 8000);
                BitConverter.GetBytes(l).CopyTo(buf, i * 4);
                BitConverter.GetBytes(r).CopyTo(buf, i * 4 + 2);
            }
            w.Write(buf, 0, buf.Length);
        }
        return path;
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(25);
        Assert.True(condition(), $"Condition not met within {timeoutMs} ms");
    }

    /// <summary>Builds a running engine over a single generated WAV (auto-played).</summary>
    private (PlaybackController Engine, WasapiOutput Output) StartEngine(string wavName)
    {
        string wav = MakeToneWav(_dir, wavName, 440, seconds: 4);
        var output = new WasapiOutput();
        _disposables.Add(output);
        var store = new PlaylistStore(_dir);
        var engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        _disposables.Add(engine);
        engine.Loaded.Wait();
        engine.AddPaths(new[] { wav }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => engine.State.PlayState == PlayState.Playing, 5000);
        Thread.Sleep(200);
        return (engine, output);
    }

    [Fact]
    public async Task SeekWhilePausedStaysPausedAtTheNewPosition()
    {
        // Regression (M2.1): seeking must never start playback by itself. The old code resumed
        // playback whenever the player was not actively playing, so seeking a paused track started it.
        var (engine, output) = StartEngine("paused-seek.wav");

        engine.TogglePause();
        WaitUntil(() => engine.State.PlayState == PlayState.Paused, 5000);

        engine.SeekToFraction(0.5f); // 4 s track -> ~2000 ms; WAV = synchronous seek, landed on return
        Thread.Sleep(300);

        Assert.Equal(PlayState.Paused, engine.State.PlayState); // seek did not resume playback
        Assert.False(output.IsPlaying);
        Assert.InRange(engine.PositionMs(), 1900, 2700);        // absolute position, not 0-based

        engine.Stop();
    }

    [Fact]
    public async Task SeekReportsAbsolutePositionImmediately()
    {
        // Regression (M2.1 slider consistency): the position readout must be absolute after a seek.
        // The old code counted consumed frames from 0 on the reopened stream, so the slider and LCD
        // restarted at zero after every seek and crept up relatively.
        var (engine, _) = StartEngine("abs-seek.wav");

        engine.SeekToFraction(0.5f); // 4 s track, synchronous (WAV) seek — lands before returning
        long landed = engine.PositionMs();
        Assert.InRange(landed, 1900, 2700); // ~2000 ms absolute, not a restart at 0

        // Playback continues from the landed position.
        Thread.Sleep(300);
        Assert.True(engine.PositionMs() >= landed, "Position should keep advancing after the seek");

        engine.Stop();
    }

    [Fact]
    public void DiscardThroughStopsCountingAtGarbage()
    {
        // Garbage-tolerant accounting: one buffer (4608 bytes) whose tail from offset 4000 is
        // garbage (NaN). Only the valid prefix counts, so the landing is 4000 — not the 4608
        // bytes the decoder actually served. (Delivered position and counted position diverge
        // by design: garbage bytes are read but never counted as audible audio.)
        var provider = new ScriptedProvider(totalBytes: 4608, isGarbageAt: off => off >= 4000);
        long counted = TrackChain.DiscardThrough(provider, targetBytes: 1_000_000, CancellationToken.None);
        Assert.Equal(4000, counted);
        Assert.Equal(4608, provider.Served); // the whole buffer was read; counting is the contract
    }

    [Fact]
    public void DiscardThroughCountsCleanStreamExactly()
    {
        // A fully valid stream counts exactly the target — no truncation, no overshoot.
        var provider = new ScriptedProvider(totalBytes: 1_000_000, isGarbageAt: _ => false);
        long counted = TrackChain.DiscardThrough(provider, targetBytes: 50_000, CancellationToken.None);
        Assert.Equal(50_000, counted);
    }

    [Fact]
    public void DiscardThroughAbortsOnConsecutiveInvalidBuffers()
    {
        // Five wholly-invalid buffers in a row abort instead of counting unbounded overshoot.
        var provider = new ScriptedProvider(totalBytes: long.MaxValue / 4, isGarbageAt: _ => true);
        Assert.Throws<InvalidOperationException>(
            () => TrackChain.DiscardThrough(provider, targetBytes: 1_000_000, CancellationToken.None));
    }

    [Fact]
    public void DiscardThroughHonoursCancellation()
    {
        var provider = new ScriptedProvider(totalBytes: 1_000_000, isGarbageAt: _ => false);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => TrackChain.DiscardThrough(provider, targetBytes: 50_000, cts.Token));
    }

    /// <summary>
    /// Float32 wave provider serving scripted bytes: valid 0.1f samples, or garbage (NaN) from the
    /// first offset for which <c>isGarbageAt</c> returns true, until <c>totalBytes</c> then EOS.
    /// </summary>
    private sealed class ScriptedProvider : IWaveProvider
    {
        private readonly long _totalBytes;
        private readonly Func<long, bool> _isGarbageAt;
        private long _served;

        public ScriptedProvider(long totalBytes, Func<long, bool> isGarbageAt)
        {
            _totalBytes = totalBytes;
            _isGarbageAt = isGarbageAt;
        }

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public long Served => _served;

        public int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(buffer.Length, _totalBytes - _served);
            for (int i = 0; i < n; i += 4)
            {
                float v = _isGarbageAt(_served + i) ? float.NaN : 0.1f;
                BitConverter.GetBytes(v).CopyTo(buffer.Slice(i));
            }
            _served += n;
            return n;
        }
    }
}