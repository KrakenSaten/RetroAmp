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
    /// <summary>Latches a natural track end so the engine's posted OnTrackEnded still sees
    /// <see cref="OutputState.Ended"/> after _hasItem is cleared (M1). Cleared by Open/Stop/
    /// Clear — a deliberate stop or a new item must never be auto-advanced.</summary>
    private volatile bool _ended;
    private int _perfPolls;            // perf/sync M0: PERFLAT sampling cadence in PositionMs

    public event Action? TrackEnded;
    public event Action? TrackFailed;
    public event Action? MediaOpened;
    public event Action<Track>? TrackAdvanced;

    public IAudioTap Tap => _tap;

    public WasapiOutput()
    {
        _enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        WasapiPlayer? player = null;
        try
        {
            device = AcquireRenderDevice();
            using (var client = device.CreateAudioClient())
            {
                var mix = client.MixFormat;
                _outputFormat = FloatFormat(Math.Max(1, mix.SampleRate), Math.Max(1, mix.Channels));
            }

            var chain = new TrackChain(_tap, _outputFormat);
            chain.PredictionFailed += OnPredictionFailed;
            _tap.OutputLatencyUs = OutputLatencyCompensationUs;
            player = new WasapiPlayerBuilder()
                .WithDevice(device)
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(200)
                .Build();
            player.Init(chain);
            player.PlaybackStopped += OnPlaybackStopped;
            _device = device;
            _chain = chain;
            _player = player;
            if (PerfProbe.Enabled)
                Diag.Log($"PERFDEVICE mix={_outputFormat.SampleRate}Hz/{_outputFormat.Channels}ch"
                    + $" latencyCfgMs={_player.LatencyMilliseconds} lowLatency={_player.LowLatencyActive}");
        }
        catch
        {
            // p5: dispose everything acquired before rethrowing — MainWindow falls back to
            // NullOutput, and a leaked enumerator/device would outlive the failed attempt.
            try { player?.Dispose(); } catch (Exception) { }
            try { device?.Dispose(); } catch (Exception) { }
            try { _enumerator.Dispose(); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>
    /// m3: the user's default render endpoint, with an enumeration fallback for machines with no
    /// default set (or a COM hiccup). The old code took devices[0]: enumeration order is not
    /// guaranteed to place the default device first, so audio could land on the wrong endpoint of
    /// a multi-output machine (HDMI + headphones, virtual cables) with no UI indication.
    /// </summary>
    private MMDevice AcquireRenderDevice()
    {
        try
        {
            var def = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (def != null) return def;
            Diag.Log("No default render endpoint; falling back to device enumeration");
        }
        catch (Exception ex)
        {
            Diag.Log("Default render endpoint unavailable (" + ex.Message + "); falling back to enumeration");
        }
        var devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        if (devices.Count == 0)
            throw new InvalidOperationException("No active audio output device found");
        return devices[0];
    }

    /// <summary>
    /// M1: the predicted next track could not be opened. Surface it (diagnostics) rather than let
    /// the old code swallow it silently. The engine's skip loop engages when the current track ends
    /// naturally (TrackEnded -> advance -> Open fails -> TrackFailed -> skip), so a good current
    /// track keeps playing to its end instead of being cut short by an immediate skip.
    /// </summary>
    private void OnPredictionFailed(Track track)
        => Diag.Log($"WasapiOutput: predicted next track {track.Id} '{track.Title}' is unplayable; will skip when the current track ends");

    public OutputState State
    {
        get
        {
            // The ended latch survives _hasItem being cleared: the engine's OnTrackEnded runs
            // posted on the UI thread and re-reads State there, after the stop event has been
            // handled (M1 — without the latch the State == Ended guard could never be true).
            if (_ended) return OutputState.Ended;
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
            _ended = false; // a new item supersedes any latched natural end
            _chain.SetTrack(track, track.Location);
            _hasItem = true;
            _player.Volume = Math.Clamp(volume, 0f, 1f);
            _player.Play();
            Diag.Log($"Open ok; player state={_player.PlaybackState}");
            // m5: the track opened and is ready — let the engine reset its failure counter and
            // pick up the duration. Raised on the success path only (a failure raises TrackFailed).
            MediaOpened?.Invoke();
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
        // _hasItem/_ended are cleared BEFORE the player stops: a deliberate stop must never be
        // reported as a natural end or a failure, whatever order NAudio raises its event in
        // (m1 — this replaces the stale one-shot _expectStop flag, which Stop()+Clear() pairs
        // could leave armed and which then swallowed the next natural track end).
        _hasItem = false;
        _ended = false;
        _player.Stop();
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
        // Same ordering as Clear(): clear the item/latch before stopping so the resulting event
        // is recognised as a deliberate stop (m1).
        _hasItem = false;
        _ended = false;
        _player.Stop();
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
        // A deliberate Stop()/Clear() clears _hasItem before stopping the player, so an event
        // that arrives with no item is the aftermath of a deliberate stop — swallow it rather
        // than reporting a natural end or failure (m1: replaces the stale one-shot _expectStop
        // flag, which a Stop()+Clear() pair could leave armed and which then swallowed the next
        // natural track end).
        if (!_hasItem)
        {
            Diag.Log("PlaybackStopped (expected stop)");
            return;
        }
        _hasItem = false;
        if (e.Exception != null)
        {
            _ended = false; // a decode failure is not a natural end
            Diag.Log("PlaybackStopped with exception: " + e.Exception);
            TrackFailed?.Invoke();
        }
        else
        {
            // Latch the natural end BEFORE raising TrackEnded: the engine's OnTrackEnded is
            // posted to the UI thread and re-reads State there, after _hasItem is cleared.
            // Without the latch the State == Ended guard could never be true and the natural
            // end would never advance (M1). Open/Stop/Clear clear the latch.
            _ended = true;
            Diag.Log("PlaybackStopped (end of track)");
            TrackEnded?.Invoke();
        }
    }

    private static WaveFormat FloatFormat(int rate, int channels) =>
        new WaveFormatExtensible(rate, 32, channels, useIeeeFloat: true, validBitsPerSample: 32,
            channelMask: channels == 1 ? 4 : channels == 2 ? 3 : 0);

    public void Dispose()
    {
        _hasItem = false; // swallow any PlaybackStopped raised during teardown
        try { _player.PlaybackStopped -= OnPlaybackStopped; } catch (Exception) { }
        try { _player.Dispose(); } catch (Exception) { }
        _chain.PredictionFailed -= OnPredictionFailed;
        _chain.ClearTrack();
        try { _device.Dispose(); } catch (Exception) { }
        try { _enumerator.Dispose(); } catch (Exception) { }
    }
}
