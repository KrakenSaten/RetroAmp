using NAudio.CoreAudioApi;
using NAudio.Wave;
using RetroAmp.App.Ui;
using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// WASAPI output implementing <see cref="IAudioOutput"/>: Media Foundation decode -> gapless track
/// chain -> PCM tap -> <see cref="WasapiPlayer"/> (shared mode, event sync) on the default render
/// device. The chain keeps the predicted next track ready so tracks can continue sample-accurately.
/// </summary>
public sealed class WasapiOutput : IAudioOutput
{
    /// <summary>
    /// Heard-position latency compensation (µs) for the PCM tap (perf/sync M1). NAudio does not
    /// expose the live device-buffer fill of its internal client, so this is the M0-measured
    /// handoff→heard latency on the owner's device: loopback calibration (synthetic bursts at
    /// known times, recorded from the device output, 95 s run) gave median 205.1 ms with a
    /// p5–p95 of 204.4–205.7 ms — configured latency 200 ms plus ~5 ms margin. Derivation, the
    /// capture-side uncertainty band and the post-fix verification: task t_b0d71d2d completion
    /// record (docs/PERF_SYNC.md).
    /// </summary>
    private const long OutputLatencyCompensationUs = 205_000;

    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDevice _device;
    private readonly WasapiPlayer _player;
    private readonly TrackChain _chain;
    private readonly PcmTap _tap = new();
    private readonly WaveFormat _outputFormat;

    private volatile bool _hasItem;
    private volatile bool _expectStop; // Stop()/Clear() called deliberately; ignore the resulting event
    private int _perfPolls;            // perf/sync M0: PERFLAT sampling cadence in PositionMs

    public event Action? TrackEnded;
    public event Action? TrackFailed;
    public event Action<Track>? TrackAdvanced;

    public IAudioTap Tap => _tap;

    public WasapiOutput()
    {
        _enumerator = new MMDeviceEnumerator();
        var devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        if (devices.Count == 0)
            throw new InvalidOperationException("No active audio output device found");
        _device = devices[0];

        using (var client = _device.CreateAudioClient())
        {
            var mix = client.MixFormat;
            _outputFormat = FloatFormat(Math.Max(1, mix.SampleRate), Math.Max(1, mix.Channels));
        }

        _chain = new TrackChain(_tap, _outputFormat);
        _tap.OutputLatencyUs = OutputLatencyCompensationUs;
        _player = new WasapiPlayerBuilder()
            .WithDevice(_device)
            .WithSharedMode()
            .WithEventSync()
            .WithLatency(200)
            .Build();
        _player.Init(_chain);
        _player.PlaybackStopped += OnPlaybackStopped;
        if (PerfProbe.Enabled)
            Diag.Log($"PERFDEVICE mix={_outputFormat.SampleRate}Hz/{_outputFormat.Channels}ch"
                + $" latencyCfgMs={_player.LatencyMilliseconds} lowLatency={_player.LowLatencyActive}");
    }

    public OutputState State
    {
        get
        {
            if (!_hasItem) return OutputState.Idle;
            return _player.PlaybackState == PlaybackState.Stopped ? OutputState.Ended : OutputState.Ready;
        }
    }

    public bool HasItem => _hasItem;
    public bool IsPlaying => _player.PlaybackState == PlaybackState.Playing;

    public long PositionMs
    {
        get
        {
            // The UI polls this continuously; use it to deliver gapless advances to the engine.
            var advanced = _chain.TakeAdvancedTrack();
            if (advanced != null) TrackAdvanced?.Invoke(advanced);
            // Perf/sync M0: sample the player's own latency tracking (~2/s) to decompose the
            // handoff→heard offset. Gated; the UI poll path stays untouched when disabled.
            if (PerfProbe.Enabled && ++_perfPolls % 120 == 0)
            {
                try
                {
                    Diag.Log($"PERFLAT currentMs={_player.CurrentLatency.TotalMilliseconds:F2}"
                        + $" avgMs={_player.AverageLatency.TotalMilliseconds:F2}"
                        + $" cfgMs={_player.LatencyMilliseconds}"
                        + $" playerPos={_player.GetPosition()}");
                }
                catch (Exception ex)
                {
                    Diag.Log("PERFLAT query failed: " + ex.Message);
                }
            }
            return _chain.PositionMs;
        }
    }

    public long? DurationMs => _chain.DurationMs;

    /// <summary>Device output rate (the chain's fixed format).</summary>
    public int SampleRate => _outputFormat.SampleRate;

    /// <summary>Native channel count of the current track (STEREO/MONO indicator).</summary>
    public int Channels => _chain.SourceChannels;

    public float Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0f, 1f);
    }

    public void Open(Track track, float volume)
    {
        Diag.Log($"Open track {track.Id} '{track.Title}' at '{track.Location}' vol={volume:F2}");
        try
        {
            _chain.SetTrack(track, track.Location);
            _hasItem = true;
            _player.Volume = Math.Clamp(volume, 0f, 1f);
            _player.Play();
            Diag.Log($"Open ok; player state={_player.PlaybackState}");
        }
        catch (Exception ex)
        {
            // A track that cannot be opened must reach the engine's error path, not the UI thread.
            Diag.Log("Open FAILED: " + ex);
            _hasItem = false;
            TrackFailed?.Invoke();
        }
    }

    public void Clear()
    {
        _expectStop = true;
        _player.Stop();
        _hasItem = false;
        _chain.ClearTrack();
        _tap.Discontinuity();
    }

    public void Resume()
    {
        if (_hasItem)
        {
            _player.Play();
            Diag.Log("PlayState: Playing (resumed)");
        }
    }

    public void Pause()
    {
        if (_hasItem)
        {
            _player.Pause();
            Diag.Log("PlayState: Paused");
        }
    }

    public void Stop()
    {
        _expectStop = true;
        _player.Stop();
        _hasItem = false;
        _chain.ClearTrack();
        _tap.Discontinuity();
    }

    public void SeekTo(long ms)
    {
        if (!_hasItem) return;
        if (_chain.Seek(Math.Max(0, ms)))
        {
            // Preserve the playback state: seeking must never start playback by itself
            // (a paused track stays paused at the new position). Only a stopped player
            // — no audio flowing at all — is restarted at the seeked position.
            if (_player.PlaybackState == PlaybackState.Stopped) _player.Play();
        }
    }

    public void SetTrackPredictor(Func<Track?>? predictor) => _chain.SetPredictor(predictor);

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_expectStop)
        {
            _expectStop = false;
            Diag.Log("PlaybackStopped (expected stop)");
            return;
        }
        _hasItem = false;
        if (e.Exception != null)
        {
            Diag.Log("PlaybackStopped with exception: " + e.Exception);
            TrackFailed?.Invoke();
        }
        else
        {
            Diag.Log("PlaybackStopped (end of track)");
            TrackEnded?.Invoke();
        }
    }

    private static WaveFormat FloatFormat(int rate, int channels) =>
        new WaveFormatExtensible(rate, 32, channels, useIeeeFloat: true, validBitsPerSample: 32,
            channelMask: channels == 1 ? 4 : channels == 2 ? 3 : 0);

    public void Dispose()
    {
        _expectStop = true;
        try { _player.PlaybackStopped -= OnPlaybackStopped; } catch (Exception) { }
        try { _player.Dispose(); } catch (Exception) { }
        _chain.ClearTrack();
        try { _device.Dispose(); } catch (Exception) { }
        try { _enumerator.Dispose(); } catch (Exception) { }
    }
}
