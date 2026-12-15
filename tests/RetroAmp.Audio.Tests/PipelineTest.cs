using NAudio.Wave;
using RetroAmp.App.Audio;
using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Audio.Tests;

/// <summary>
/// End-to-end pipeline tests: Media Foundation decode -> gapless chain -> PCM tap -> WASAPI.
/// These need an active audio output device (the M0 probe proved WASAPI works headless on this
/// machine) and run against generated WAV files — no external test data required.
/// </summary>
public class PipelineTest : IDisposable
{
    private readonly string _dir;
    private readonly List<IDisposable> _disposables = new();

    public PipelineTest()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroamp-audio-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
        {
            try { d.Dispose(); }
            catch (Exception) { }
        }
        try { Directory.Delete(_dir, true); }
        catch (Exception) { }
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

    [Fact]
    public async Task PlaysWavThroughWasapiWithTapAndAutoStopsAtEnd()
    {
        string wav = MakeToneWav(_dir, "tone.wav", 440, seconds: 1);
        using var output = new WasapiOutput();
        _disposables.Add(output);
        var store = new PlaylistStore(_dir);
        var engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        _disposables.Add(engine);
        await engine.Loaded;

        engine.AddPaths(new[] { wav }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => engine.State.PlayState == PlayState.Playing, 5000);

        // Position advances while playing.
        long p0 = engine.PositionMs();
        Thread.Sleep(250);
        Assert.True(engine.PositionMs() > p0, $"Position should advance: {p0} -> {engine.PositionMs()}");

        // The tap receives the decoded PCM (non-zero samples for a tone).
        var left = new float[4096];
        var right = new float[4096];
        bool gotData = false;
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && !gotData)
        {
            if (output.Tap.Read(left, right, true))
                gotData = left.Any(s => Math.Abs(s) > 0.001f) || right.Any(s => Math.Abs(s) > 0.001f);
            if (!gotData) Thread.Sleep(20);
        }
        Assert.True(gotData, "PCM tap should receive the tone");

        // One track, repeat off: the engine stops when it ends.
        WaitUntil(() => engine.State.PlayState == PlayState.Stopped, 8000);
    }

    [Fact]
    public async Task GaplessChainAdvancesToNextTrackWithoutStopping()
    {
        string wav1 = MakeToneWav(_dir, "one.wav", 440, seconds: 1);
        string wav2 = MakeToneWav(_dir, "two.wav", 660, seconds: 1);
        using var output = new WasapiOutput();
        _disposables.Add(output);
        var store = new PlaylistStore(_dir);
        var engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        _disposables.Add(engine);
        await engine.Loaded;

        int endedCount = 0;
        output.TrackEnded += () => Interlocked.Increment(ref endedCount);

        engine.AddPaths(new[] { wav1, wav2 }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => engine.State.PlayState == PlayState.Playing, 5000);

        // Polling the position delivers the chain's gapless advance to the engine.
        bool sawSecondTrack = false;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            engine.PositionMs(); // delivers TrackAdvanced when the chain promotes
            if (engine.State.Current == 1) sawSecondTrack = true;
            if (engine.State.PlayState == PlayState.Stopped) break;
            Thread.Sleep(20);
        }

        Assert.True(sawSecondTrack, "Chain should gaplessly advance to the second track");
        WaitUntil(() => engine.State.PlayState == PlayState.Stopped, 8000);
        Assert.Equal(1, Volatile.Read(ref endedCount)); // only the very end fires TrackEnded
    }

    [Fact]
    public async Task SeekRepositionsPlayback()
    {
        string wav = MakeToneWav(_dir, "seek.wav", 440, seconds: 3);
        using var output = new WasapiOutput();
        _disposables.Add(output);
        var store = new PlaylistStore(_dir);
        var engine = new PlaybackController(output, new NaudioMetadataReader(), store);
        _disposables.Add(engine);
        await engine.Loaded;

        engine.AddPaths(new[] { wav }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => engine.State.PlayState == PlayState.Playing, 5000);
        Thread.Sleep(200);

        engine.SeekToFraction(0.5f); // 3 s track -> ~1500 ms
        WaitUntil(() => engine.PositionMs() >= 1400, 5000);
        Assert.True(engine.PositionMs() < 3000, "Seek should land near 1500 ms");

        engine.Stop();
    }

    [Fact]
    public void MetadataReaderReturnsDurationAndBitrate()
    {
        string wav = MakeToneWav(_dir, "meta.wav", 440, seconds: 2);
        var reader = new NaudioMetadataReader();

        long? duration = reader.ReadDurationMs(wav);
        Assert.NotNull(duration);
        Assert.InRange(duration!.Value, 1900, 2100);

        var info = reader.ReadInfo(wav, 1);
        Assert.Equal(1, info.TrackId);
        Assert.NotNull(info.BitrateKbps);
        // 16-bit stereo 44.1 kHz = 1411.2 kbps payload; file adds a small header.
        Assert.InRange(info.BitrateKbps!.Value, 1300, 1500);
    }
}
