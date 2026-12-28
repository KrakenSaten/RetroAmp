namespace RetroAmp.Core;

public enum PlayState { Stopped, Playing, Paused }

/// <summary>Output-device states, mirroring the ExoPlayer states the Android engine maps from.</summary>
public enum OutputState { Idle, Preparing, Ready, Ended }

/// <summary>Immutable engine snapshot; the UI renders from this.</summary>
public sealed record EngineState
{
    public IReadOnlyList<Track> Tracks { get; init; } = Array.Empty<Track>();
    public int Current { get; init; } = -1;
    public IReadOnlyList<long> Queue { get; init; } = Array.Empty<long>();
    public PlayState PlayState { get; init; } = PlayState.Stopped;
    public float Volume { get; init; } = 0.8f;
    public bool Shuffle { get; init; }
    public bool Repeat { get; init; }
    public bool ShowRemaining { get; init; }
    public string? Message { get; init; }
    public long MessageUntil { get; init; }
    public long PlaySerial { get; init; }
    public int VisMode { get; init; }
    public int VisPreset { get; init; }
    public bool VisAuto { get; init; } = true;

    public Track? CurrentTrack => Current >= 0 && Current < Tracks.Count ? Tracks[Current] : null;
}

/// <summary>Metadata about the track being played (art, artist, album, bitrate), read in the background.</summary>
public sealed record NowPlaying(long TrackId, byte[]? Art, string? Artist, string? Album, int? BitrateKbps);

/// <summary>File metadata reader, implemented by the app layer (NAudio/Media Foundation + shell properties).</summary>
public interface IMetadataReader
{
    long? ReadDurationMs(string path);
    NowPlaying ReadInfo(string path, long trackId);
}

/// <summary>
/// The audio output device, implemented by the app layer (WASAPI via NAudio, with the gapless chain).
/// All members are called from the UI thread except the events, which may fire on the output thread.
/// Documented exception (p17): AddPaths/AddFolder dispatch to a thread-pool task, so the Open call
/// they trigger runs off the UI thread. This is empirically safe (NAudio tolerates it and the
/// owner-verified drag-and-drop flow passes), but it is a latent risk if NAudio's thread-safety
/// assumptions ever change — in that case marshal Open to the UI thread rather than widening this.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>The PCM tap feeding the visualisation analyser.</summary>
    IAudioTap Tap { get; }

    OutputState State { get; }
    bool HasItem { get; }
    bool IsPlaying { get; }
    long PositionMs { get; }
    long? DurationMs { get; }
    int SampleRate { get; }
    int Channels { get; }

    /// <summary>
    /// Prepares and starts the track from the beginning at the given volume. Implementations signal
    /// an open failure through <see cref="TrackFailed"/> rather than throwing (WasapiOutput catches
    /// internally and reports via TrackFailed); the engine's Play keeps a defensive catch purely as
    /// a backstop for unexpected throws, so the normal failure path is TrackFailed, not an exception.
    /// </summary>
    void Open(Track track, float volume);
    void Clear();
    void Resume();
    void Pause();
    void Stop();
    void SeekTo(long ms);
    float Volume { get; set; }

    /// <summary>
    /// Sets the callback the gapless chain uses to predict the next track: when the current track is
    /// about to end, the chain opens the predicted track ahead of time so playback can continue
    /// sample-accurately. Returns null when nothing follows.
    /// </summary>
    void SetTrackPredictor(Func<Track?>? predictor);

    /// <summary>Fired when the stream ends naturally; the engine advances the playlist.</summary>
    event Action? TrackEnded;
    /// <summary>Fired when the track could not be opened or decoded.</summary>
    event Action? TrackFailed;
    /// <summary>
    /// Fired when a track has been opened and is ready (m5): the engine resets its consecutive-
    /// failure counter and picks up any newly known duration. Raised by the output's success path,
    /// never on failure (a failure raises <see cref="TrackFailed"/> instead).
    /// </summary>
    event Action? MediaOpened;
    /// <summary>
    /// Fired when the chain gaplessly advanced to the next track (the output is already playing it);
    /// the engine only syncs its state to this.
    /// </summary>
    event Action<Track>? TrackAdvanced;
}

/// <summary>
/// The player's logic (playback, playlist, queue, persistence), ported from PlayerEngine in the
/// Android reference (which itself ports MainForm from RetroAmp.cs). Methods must be called on the
/// UI thread; background work (metadata, durations, saving) is dispatched internally.
/// </summary>
public sealed class PlaybackController : IDisposable
{
    public enum AddMode { IfStopped, Always, Never }

    private readonly IAudioOutput _output;
    private readonly IMetadataReader _metadata;
    private readonly PlaylistStore _store;
    private readonly MediaLibrary _library = new();
    private readonly List<string> _knownFolders = new();

    private long _nextId = 1;
    private Task _loadedTask = Task.CompletedTask;
    private volatile bool _loaded;
    private int _failures;
    private CancellationTokenSource? _saveCts;
    /// <summary>Serialises every settings/playlist write incl. its state snapshot (see SaveSettings).</summary>
    private readonly object _storeGate = new();
    /// <summary>Makes EngineState read-modify-write updates atomic (see Update).</summary>
    private readonly object _stateGate = new();
    private CancellationTokenSource? _infoCts;
    private CancellationTokenSource? _durationCts;

    private EngineState _state = new();

    /// <summary>Completes when the initial playlist/settings load has finished.</summary>
    public Task Loaded => _loadedTask;

    /// <summary>The active output's PCM tap — the visualisation analyser reads from here.</summary>
    public IAudioTap Tap => _output.Tap;

    public EngineState State => _state;

    public NowPlaying? NowPlaying { get; private set; }

    /// <summary>Raised on state changes (UI thread).</summary>
    public event Action<EngineState>? StateChanged;

    /// <summary>Raised when metadata for the current track arrives (UI thread).</summary>
    public event Action<NowPlaying?>? NowPlayingChanged;

    private readonly SynchronizationContext? _sync = SynchronizationContext.Current;

    public PlaybackController(IAudioOutput output, IMetadataReader metadata, PlaylistStore store)
    {
        _output = output;
        _metadata = metadata;
        _store = store;
        _output.TrackEnded += OnTrackEnded;
        _output.TrackFailed += OnTrackFailed;
        _output.TrackAdvanced += OnTrackAdvanced;
        _output.MediaOpened += OnMediaOpened; // m5: reset the failure counter + pick up duration on a successful open
        // Gapless preparation: the output chain asks the engine what comes next before the
        // current track runs out, and opens that track ahead of time.
        _output.SetTrackPredictor(PredictNextTrack);
        LoadState();
    }

    /// <summary>Output device sample rate (Hz); 0 when nothing is prepared.</summary>
    public int OutputSampleRate => _output.SampleRate;

    /// <summary>Native channel count of the current track (STEREO/MONO indicator).</summary>
    public int OutputChannels => _output.Channels;

    /// <summary>The track auto-advance would play next, or null. Read from the render thread.</summary>
    private Track? PredictNextTrack()
    {
        var s = _state;
        if (s.Tracks.Count == 0) return null;
        var n = PlaylistOps.Next(s.Tracks, s.Queue, s.Current, s.Shuffle, s.Repeat, true, Random.Shared.Next);
        return n is Play play ? s.Tracks[play.Index] : null;
    }

    /// <summary>The chain gaplessly moved to <paramref name="track"/>; sync the state to it.</summary>
    private void OnTrackAdvanced(Track track) => Post(() =>
    {
        var s = _state;
        int index = s.Tracks.ToList().FindIndex(t => t.Id == track.Id);
        if (index < 0) return; // the track was removed in the meantime; ignore
        Update(st => st with
        {
            Current = index,
            Queue = st.Queue.Where(id => id != track.Id).ToList(),
            PlaySerial = st.PlaySerial + 1,
            MessageUntil = 0,
        });
    });

    private void Update(Func<EngineState, EngineState> f)
    {
        // _stateGate: Update runs on the UI thread and on background tasks (initial load, duration
        // probing); the read-modify-write must be atomic or concurrent updates get lost (observed
        // as corrupted state combinations under thread-pool contention). f is a pure record
        // transform; Post is deliberately outside the lock.
        lock (_stateGate)
        {
            var next = f(_state);
            if (!ReferenceEquals(next, _state)) _state = next;
        }
        Post(() => StateChanged?.Invoke(_state));
    }

    private void Post(Action action)
    {
        if (_sync != null) _sync.Post(_ => action(), null);
        else action();
    }

    // ---------- Playback ----------

    public void Play(int index)
    {
        var t = _state.Tracks.ElementAtOrDefault(index);
        if (t == null) return;
        Update(s => s with { Current = index, Queue = s.Queue.Where(id => id != t.Id).ToList(), MessageUntil = 0, PlaySerial = s.PlaySerial + 1 });
        try
        {
            _output.Open(t, _state.Volume);
        }
        catch (Exception e)
        {
            // p1: defensive backstop only. The production IAudioOutput.Open reports a bad track via
            // TrackFailed (it does not throw — see the interface contract), so the normal bad-file
            // path is OnTrackFailed -> skip; this catch fires only on an unexpected throw.
            _output.Stop();
            _output.Clear();
            ShowMessage(Strings.MsgError(e.Message));
        }
        SyncPlayState();
        SaveSettings();
        LoadInfo(t);
    }

    private void LoadInfo(Track t)
    {
        _infoCts?.Cancel();
        if (NowPlaying?.TrackId != t.Id)
        {
            NowPlaying = null;
            Post(() => NowPlayingChanged?.Invoke(null));
        }
        var cts = new CancellationTokenSource();
        _infoCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                var info = await Task.Run(() => _metadata.ReadInfo(t.Location, t.Id), cts.Token);
                if (cts.IsCancellationRequested) return;
                if (_state.CurrentTrack?.Id == t.Id)
                {
                    NowPlaying = info;
                    Post(() => NowPlayingChanged?.Invoke(info));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Metadata is best-effort; the LCD falls back to the drawn disc / plain title.
            }
        });
    }

    /// <summary>Play/pause button: starts when stopped, otherwise toggles pause. False = open files.</summary>
    public bool PlayPausePressed(int selectedIndex)
    {
        if (_state.PlayState == PlayState.Stopped) return PlayPressed(selectedIndex);
        TogglePause();
        return true;
    }

    public void CycleVisMode()
    {
        int m = (_state.VisMode + 1) % Strings.VisModes.Length;
        Update(s => s with { VisMode = m });
        ShowMessage(Strings.VisModes[m]);
        SaveSettings();
    }

    /// <summary>Next/previous visualisation preset among <paramref name="count"/> options.</summary>
    public void StepVisPreset(int delta, int count)
    {
        if (count <= 0) return;
        Update(s => s with { VisPreset = ((s.VisPreset + delta) % count + count) % count });
        SaveSettings();
    }

    /// <summary>Select a preset by absolute index (clamped at 0). The MilkDrop engine normalises
    /// the index against its live pool and reports the position it actually loaded via the
    /// visualization's PresetAdvanced event; the host mirrors that here so engine-driven rotation
    /// and user imports survive a restart.</summary>
    public void SetVisPreset(int index)
    {
        Update(s => s with { VisPreset = Math.Max(0, index) });
        SaveSettings();
    }

    public void ToggleVisAuto()
    {
        Update(s => s with { VisAuto = !s.VisAuto });
        SaveSettings();
    }

    /// <summary>The ▶ button. Returns false when the playlist is empty and a file should be opened (as in the original).</summary>
    public bool PlayPressed(int selectedIndex)
    {
        switch (_state.PlayState)
        {
            case PlayState.Paused:
                _output.Resume();
                SyncPlayState(); // keep engine state (and the UI glyph) in step with the actual output state
                return true;
            case PlayState.Playing:
                _output.SeekTo(0);
                return true;
        }
        if (_state.Tracks.Count == 0) return false;
        Play(_state.Current >= 0 ? _state.Current : Math.Max(0, selectedIndex));
        return true;
    }

    public void TogglePause()
    {
        switch (_state.PlayState)
        {
            case PlayState.Playing: _output.Pause(); break;
            case PlayState.Paused: _output.Resume(); break;
        }
        SyncPlayState();
    }

    public void Stop()
    {
        _output.Stop();
        SyncPlayState();
    }

    public void Next(bool auto)
    {
        var s = _state;
        var n = PlaylistOps.Next(s.Tracks, s.Queue, s.Current, s.Shuffle, s.Repeat, auto, Random.Shared.Next);
        switch (n)
        {
            case RetroAmp.Core.Play play:
                Update(st => st with { Queue = play.Queue });
                Play(play.Index);
                break;
            case RetroAmp.Core.Stop:
                Update(st => st with { Queue = Array.Empty<long>() });
                Stop();
                break;
            case None:
                break;
        }
    }

    public void Prev()
    {
        var s = _state;
        if (s.PlayState != PlayState.Stopped && _output.PositionMs > 3000)
        {
            _output.SeekTo(0);
            return;
        }
        if (s.Tracks.Count == 0) return;
        Play(PlaylistOps.PreviousIndex(s.Tracks.Count, s.Current));
    }

    public long PositionMs() => _output.PositionMs;

    public long? DurationMs() => _output.DurationMs is > 0 ? _output.DurationMs : null;

    public void SeekToFraction(float fraction)
    {
        if (_state.PlayState == PlayState.Stopped) return;
        var total = DurationMs();
        if (total == null) return;
        _output.SeekTo((long)(Math.Clamp(fraction, 0f, 1f) * total));
    }

    public void SeekBy(int seconds)
    {
        if (_state.PlayState == PlayState.Stopped) return;
        var total = DurationMs();
        if (total == null) return;
        long endMs = Math.Max(0L, total.Value - 500);
        _output.SeekTo(Math.Clamp(_output.PositionMs + seconds * 1000L, 0L, endMs));
    }

    public void SetVolume(float value, bool announce, bool persist = true)
    {
        float v = Math.Clamp(value, 0f, 1f);
        _output.Volume = v;
        Update(s => s with { Volume = v });
        if (announce) ShowMessage(Strings.MsgVolume((int)Math.Round(v * 100)));
        // m4: a volume drag fires this on every pointer move. Persisting each move meant dozens of
        // synchronous settings.json writes per second on the UI thread. The scrub path passes
        // persist:false (the knob/LCD still update live via Update+announce); the commit path and
        // the wheel/keyboard changes persist. Dispose->SaveNow flushes the final volume on exit, so
        // a scrub that was never committed (e.g. capture lost) is not lost.
        if (persist) SaveSettings();
    }

    public void ChangeVolume(float delta) => SetVolume(_state.Volume + delta, announce: true);

    public void ToggleShuffle() { Update(s => s with { Shuffle = !s.Shuffle }); SaveSettings(); }
    public void ToggleRepeat() { Update(s => s with { Repeat = !s.Repeat }); SaveSettings(); }
    public void ToggleRemaining() { Update(s => s with { ShowRemaining = !s.ShowRemaining }); SaveSettings(); }

    public void ShowMessage(string text, int durationMs = 1600)
    {
        Update(s => s with { Message = text, MessageUntil = Environment.TickCount64 + durationMs });
    }

    private void SyncPlayState()
    {
        var ps = !_output.HasItem || _output.State is OutputState.Idle or OutputState.Ended
            ? PlayState.Stopped
            : _output.IsPlaying ? PlayState.Playing : PlayState.Paused;
        if (ps != _state.PlayState) Update(s => s with { PlayState = ps });
    }

    private void OnTrackEnded() => Post(() =>
    {
        if (_output.State == OutputState.Ended) Next(auto: true);
        SyncPlayState();
    });

    // m5: the output raised MediaOpened (a track opened and is ready) — reset the consecutive-
    // failure counter and pick up any newly known duration. Posted so it runs on the UI thread.
    private void OnMediaOpened() => Post(NotifyMediaOpened);

    private void OnTrackFailed() => Post(() =>
    {
        var s = _state;
        string title = s.CurrentTrack?.Title ?? "";
        _failures++;
        if (_failures < s.Tracks.Count) Next(auto: true);
        else { Stop(); _failures = 0; }
        ShowMessage(Strings.MsgCannotPlay(title));
    });

    /// <summary>Called when the output reports a track opened and is ready (via the
    /// <see cref="IAudioOutput.MediaOpened"/> event, m5): resets the consecutive-failure counter so
    /// scattered bad files cannot accumulate towards a hard stop, and picks up a newly known
    /// duration for the current track.</summary>
    public void NotifyMediaOpened()
    {
        _failures = 0;
        var d = DurationMs();
        if (d == null) return;
        var t = _state.CurrentTrack;
        if (t == null) return;
        if (t.DurationMs != d)
        {
            Update(s => s with
            {
                Tracks = s.Tracks.Select(tr => tr.Id == t.Id ? tr with { DurationMs = d } : tr).ToList(),
            });
            ScheduleSave();
        }
    }

    // ---------- Playlist ----------

    /// <summary>Files or M3U lists chosen in the file dialog, shared from other apps, or dropped into the window.</summary>
    public void AddPaths(IReadOnlyList<string> paths, AddMode mode)
    {
        if (paths.Count == 0) return;
        _ = Task.Run(async () =>
        {
            var resolved = await Task.Run(() => _library.ResolveFiles(paths, _knownFolders));
            await _loadedTask;
            AppendAndMaybePlay(resolved.Tracks, mode);
            if (resolved.Unresolved > 0) ShowMessage(Strings.MsgM3uUnresolved(resolved.Unresolved), 5000);
            else if (resolved.SkippedFolders > 0) ShowMessage(Strings.MsgFoldersSkipped, 4000);
            else if (resolved.Tracks.Count == 0) ShowMessage(Strings.MsgNoneFound, 3000);
        });
    }

    /// <summary>A folder chosen with + MAPPE (recursive, like AddFolder in the original).</summary>
    public void AddFolder(string folder)
    {
        ShowMessage(Strings.MsgScanning, 60_000);
        _ = Task.Run(async () =>
        {
            var found = await Task.Run(() => _library.ScanTree(folder));
            await _loadedTask;
            lock (_knownFolders)
            {
                if (!_knownFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _knownFolders.Add(folder);
            }
            Update(s => s with { MessageUntil = 0 });
            AppendAndMaybePlay(found, AddMode.IfStopped);
            ShowMessage(found.Count == 0 ? Strings.MsgNoneFound : Strings.MsgAdded(found.Count), 3000);
        });
    }

    private void AppendAndMaybePlay(IReadOnlyList<FoundFile> found, AddMode mode)
    {
        if (found.Count == 0) return;
        int first = _state.Tracks.Count;
        var added = found.Select(f => new Track(_nextId++, f.Path, f.Title)).ToList();
        Update(s => s with { Tracks = s.Tracks.Concat(added).ToList() });
        ScheduleSave();
        ScanDurations();
        bool play = mode switch
        {
            AddMode.Always => true,
            AddMode.IfStopped => _state.PlayState == PlayState.Stopped,
            AddMode.Never => false,
            _ => false,
        };
        if (play) Play(first);
    }

    public void RemoveIds(IReadOnlySet<long> remove)
    {
        if (remove.Count == 0) return;
        var s = _state;
        var currentTrack = s.CurrentTrack;
        if (currentTrack != null && remove.Contains(currentTrack.Id))
        {
            _output.Stop();
            _output.Clear();
        }
        var tracks = s.Tracks.Where(t => !remove.Contains(t.Id)).ToList();
        int current = currentTrack == null || remove.Contains(currentTrack.Id)
            ? -1
            : tracks.FindIndex(t => t.Id == currentTrack.Id);
        Update(st => st with { Tracks = tracks, Current = current, Queue = st.Queue.Where(id => !remove.Contains(id)).ToList() });
        SyncPlayState();
        ScheduleSave();
    }

    public void Clear()
    {
        _output.Stop();
        _output.Clear();
        Update(s => s with { Tracks = Array.Empty<Track>(), Current = -1, Queue = Array.Empty<long>() });
        NowPlaying = null;
        Post(() => NowPlayingChanged?.Invoke(null));
        SyncPlayState();
        ScheduleSave();
    }

    /// <summary>Moves tracks in front of position <paramref name="insertAt"/>; returns the new index of the first moved track.</summary>
    public int MoveTracks(IReadOnlyCollection<int> indices, int insertAt)
    {
        var s = _state;
        var moved = PlaylistOps.Move(s.Tracks, indices, insertAt);
        if (moved.FirstIndex < 0) return -1;
        var playing = s.CurrentTrack;
        Update(st => st with
        {
            Tracks = moved.Items,
            Current = playing == null ? -1 : moved.Items.ToList().FindIndex(t => t.Id == playing.Id),
        });
        ScheduleSave();
        return moved.FirstIndex;
    }

    /// <summary>Queues the tracks, or removes them again if they are already queued (ToggleQueue in the original).</summary>
    public void ToggleQueue(IReadOnlyList<long> trackIds)
    {
        if (trackIds.Count == 0) return;
        var q = _state.Queue.ToList();
        foreach (var id in trackIds) if (!q.Remove(id)) q.Add(id);
        Update(s => s with { Queue = q });
        ShowMessage(q.Count == 0 ? Strings.MsgQueueEmpty : Strings.MsgQueued(q.Count));
    }

    public void SeekMessage(float fraction)
    {
        if (_state.PlayState == PlayState.Stopped) return;
        var total = DurationMs();
        if (total == null) return;
        ShowMessage(Strings.MsgSeek(TrackInfo.FormatTime((long)(fraction * total)), TrackInfo.FormatTime(total.Value)));
    }

    // ---------- Track durations ----------

    /// <summary>Reads the duration of tracks missing it, in the background (ScanDurations in the original).</summary>
    private void ScanDurations()
    {
        _durationCts?.Cancel();
        var pending = _state.Tracks.Where(t => t.DurationMs == null).Select(t => (t.Id, t.Location)).ToList();
        if (pending.Count == 0) return;
        var cts = new CancellationTokenSource();
        _durationCts = cts;
        _ = Task.Run(async () =>
        {
            var found = new Dictionary<long, long>();
            long lastFlush = Environment.TickCount64;
            void Flush()
            {
                if (found.Count == 0) return;
                var batch = new Dictionary<long, long>(found);
                found.Clear();
                Update(s => s with
                {
                    Tracks = s.Tracks.Select(t =>
                        batch.TryGetValue(t.Id, out long d) && t.DurationMs == null ? t with { DurationMs = d } : t).ToList(),
                });
                ScheduleSave();
                lastFlush = Environment.TickCount64;
            }

            foreach (var (id, location) in pending)
            {
                if (cts.IsCancellationRequested) return;
                long? d = null;
                try { d = await Task.Run(() => _metadata.ReadDurationMs(location), cts.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception) { continue; }
                if (d == null) continue;
                found[id] = d.Value;
                if (Environment.TickCount64 - lastFlush > 300) Flush();
            }
            Flush();
        });
    }

    // ---------- Persistence ----------

    private void LoadState()
    {
        _loadedTask = Task.Run(async () =>
        {
            var (entries, settings) = await Task.Run(() => (_store.LoadEntries(), _store.LoadSettings()));
            lock (_knownFolders)
            {
                foreach (var f in settings.Folders)
                    if (!string.IsNullOrWhiteSpace(f) && !_knownFolders.Contains(f, StringComparer.OrdinalIgnoreCase))
                        _knownFolders.Add(f);
            }

            var tracks = new List<Track>();
            foreach (var e in entries)
            {
                string location = MediaLibrary.NormalizePath(e.Location);
                // Windows playlist entries are file paths: keep the ones that still exist (the Android
                // original keeps content:// URIs, which are always resolvable through SAF).
                if (!File.Exists(location)) continue;
                string title = e.Title ?? TrackInfo.TitleFromName(Path.GetFileName(location));
                tracks.Add(new Track(_nextId++, location, title, e.Seconds is int s ? s * 1000L : null));
            }

            try { _output.Volume = settings.Volume; }
            catch (Exception) { /* device not ready yet; volume is re-applied on Open */ }

            Update(s => s with
            {
                Tracks = tracks.Concat(s.Tracks).ToList(),
                Current = settings.Current is int c && c >= 0 && c < tracks.Count ? c : -1,
                Volume = settings.Volume,
                Shuffle = settings.Shuffle,
                Repeat = settings.Repeat,
                ShowRemaining = settings.Remaining,
                VisMode = settings.VisMode,
                VisPreset = settings.VisPreset,
                VisAuto = settings.VisAuto,
            });
            _loaded = true;
            ScanDurations();
        });
    }

    private void SaveSettings()
    {
        // _storeGate serialises every persistence write and the state snapshot inside it: a slow
        // in-flight write can then never complete after a newer one and roll settings back
        // (observed as intermittent loss of volume/repeat under thread-pool contention, where the
        // duration-probe flush and UI-thread saves raced).
        lock (_storeGate)
        {
            lock (_knownFolders)
            {
                _store.SaveSettings(_state.ToSettings(_knownFolders.ToList()));
            }
        }
    }

    private void ScheduleSave()
    {
        _saveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token);
                lock (_storeGate)
                {
                    var text = M3u.Write(_state.Tracks);
                    _store.SavePlaylist(text);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        SaveSettings();
    }

    /// <summary>Saves immediately (when the app is closing).</summary>
    public void SaveNow()
    {
        if (!_loaded) return;
        _saveCts?.Cancel();
        lock (_storeGate)
        {
            var text = M3u.Write(_state.Tracks);
            SaveSettings();
            try { _store.SavePlaylist(text); }
            catch (Exception) { /* best effort on exit */ }
        }
    }

    public void Dispose()
    {
        SaveNow();
        _infoCts?.Cancel();
        _durationCts?.Cancel();
        _saveCts?.Cancel();
        _output.TrackEnded -= OnTrackEnded;
        _output.TrackFailed -= OnTrackFailed;
        _output.TrackAdvanced -= OnTrackAdvanced;
        _output.MediaOpened -= OnMediaOpened;
        _output.SetTrackPredictor(null);
        _output.Dispose();
    }
}

internal static class SettingsProjection
{
    public static Settings ToSettings(this EngineState s, IReadOnlyList<string> folders) => new()
    {
        Volume = s.Volume,
        Shuffle = s.Shuffle,
        Repeat = s.Repeat,
        Remaining = s.ShowRemaining,
        Current = s.Current,
        VisMode = s.VisMode,
        VisPreset = s.VisPreset,
        VisAuto = s.VisAuto,
        Folders = folders,
    };
}
