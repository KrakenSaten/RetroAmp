using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the ported PlaybackController (Android playback/PlayerEngine.kt) using a fake output
/// device, fake metadata reader and a real temp-folder PlaylistStore.
/// </summary>
public class PlaybackControllerTest : IDisposable
{
    private sealed class FakeOutput : IAudioOutput
    {
        public IAudioTap Tap { get; } = new PcmTap();
        public OutputState State { get; set; } = OutputState.Idle;
        public bool HasItem { get; set; }
        public bool IsPlaying { get; set; }
        public long PositionMs { get; set; }
        public long? DurationMs { get; set; } = 187_000;
        public int SampleRate { get; set; } = 44100;
        public int Channels { get; set; } = 2;
        public float Volume { get; set; } = 1f;

        public Track? LastOpened;
        public int OpenCount;
        public int StopCount;
        public int ClearCount;
        public bool ThrowOnOpen;

        public event Action? TrackEnded;
        public event Action? TrackFailed;
        public event Action? MediaOpened; // declared to satisfy IAudioOutput; the fake does not raise it (see RaiseMediaOpened)
        public event Action<Track>? TrackAdvanced;

        public void SetTrackPredictor(Func<Track?>? predictor) { Predictor = predictor; }
        public Func<Track?>? Predictor { get; set; }
        public void RaiseAdvanced(Track track) => TrackAdvanced?.Invoke(track);
        public void RaiseMediaOpened() => MediaOpened?.Invoke();

        public void Open(Track track, float volume)
        {
            if (ThrowOnOpen) throw new InvalidOperationException("boom");
            LastOpened = track;
            OpenCount++;
            HasItem = true;
            State = OutputState.Ready;
            IsPlaying = true;
            PositionMs = 0;
            Volume = volume;
        }
        public void Clear() { ClearCount++; HasItem = false; State = OutputState.Idle; IsPlaying = false; }
        public void Resume() { IsPlaying = true; }
        public void Pause() { IsPlaying = false; }
        public void Stop() { StopCount++; IsPlaying = false; State = OutputState.Idle; }
        public void SeekTo(long ms) { PositionMs = ms; }
        public void Dispose() { }

        public void RaiseEnded() { State = OutputState.Ended; TrackEnded?.Invoke(); }
        public void RaiseFailed() { TrackFailed?.Invoke(); }
    }

    private sealed class FakeMetadata : IMetadataReader
    {
        public long? ReadDurationMs(string path) => 187_000;
        public NowPlaying ReadInfo(string path, long trackId) => new(trackId, null, "Artist", "Album", 320);
    }

    /// <summary>A probe that finds nothing: keeps track durations null so the ScanDurations probe
    /// cannot mask the MediaOpened duration pickup under test (m5).</summary>
    private sealed class NullMetadata : IMetadataReader
    {
        public long? ReadDurationMs(string path) => null;
        public NowPlaying ReadInfo(string path, long trackId) => new(trackId, null, null, null, 0);
    }

    private readonly string _dir;
    private readonly FakeOutput _output = new();
    private readonly PlaylistStore _store;
    private readonly PlaybackController _engine;

    public PlaybackControllerTest()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroamp-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new PlaylistStore(_dir);
        _engine = new PlaybackController(_output, new FakeMetadata(), _store);
        _engine.Loaded.Wait(); // let the initial LoadState settle
    }

    public void Dispose()
    {
        _engine.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(5);
        Assert.True(condition(), "condition not met in time");
    }

    private string MakeTrackFile(string name)
    {
        string path = Path.Combine(_dir, "music", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "not really audio");
        return path;
    }

    [Fact]
    public void AddPathsAppendsAndPlaysFirstWhenStopped()
    {
        string a = MakeTrackFile("a.mp3");
        string b = MakeTrackFile("b.flac");

        _engine.AddPaths(new[] { a, b }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => _engine.State.Tracks.Count == 2);
        // AppendAndMaybePlay commits the track list before Play(first) flips the play state (the
        // auto-play runs on the add task); wait for the transition instead of racing it.
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);

        Assert.Equal(PlayState.Playing, _engine.State.PlayState);
        Assert.Equal(0, _engine.State.Current);
        Assert.Equal(a, _engine.State.Tracks[0].Location);
        Assert.Equal("a", _engine.State.Tracks[0].Title);
        Assert.Equal(1, _output.OpenCount);
        Assert.Equal(a, _output.LastOpened?.Location);
    }

    [Fact]
    public void AddFolderScansRecursivelyAndNeverPlaysWhenPlaying()
    {
        string folder = Path.Combine(_dir, "album");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2.mp3"), "x");
        File.WriteAllText(Path.Combine(folder, "1.mp3"), "x");
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "x");

        _engine.AddFolder(folder);
        WaitUntil(() => _engine.State.Tracks.Count == 2);

        // Sorted like AddFolder: files of the level first, case-insensitive by name.
        Assert.Equal("1", _engine.State.Tracks[0].Title);
        Assert.Equal("2", _engine.State.Tracks[1].Title);
        // IfStopped + nothing playing -> plays the first added track.
        Assert.Equal(0, _engine.State.Current);
        Assert.Equal(PlayState.Playing, _engine.State.PlayState);
    }

    [Fact]
    public void NextPrevQueueAndRepeatFollowTheOriginalRules()
    {
        var paths = Enumerable.Range(1, 3).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 3);
        Assert.Equal(PlayState.Stopped, _engine.State.PlayState); // Never mode: no auto-play

        _engine.Play(0);
        Assert.Equal(0, _engine.State.Current);

        _engine.Next(auto: false);
        Assert.Equal(1, _engine.State.Current);

        _engine.Next(auto: true);
        Assert.Equal(2, _engine.State.Current);

        // Auto-advance past the end without repeat stops (current index is kept, like the original).
        _output.RaiseEnded();
        WaitUntil(() => _engine.State.PlayState == PlayState.Stopped);
        Assert.Equal(2, _engine.State.Current);

        // Queue takes priority.
        _engine.Play(0);
        _engine.ToggleQueue(new long[] { _engine.State.Tracks[2].Id });
        Assert.Single(_engine.State.Queue);
        _engine.Next(auto: false);
        Assert.Equal(2, _engine.State.Current);
        Assert.Empty(_engine.State.Queue);

        // Repeat wraps around.
        _engine.ToggleRepeat();
        _engine.Play(2);
        _engine.Next(auto: true);
        Assert.Equal(0, _engine.State.Current);

        // Prev wraps to the end.
        _engine.Play(0);
        _engine.Prev();
        Assert.Equal(2, _engine.State.Current);
    }

    [Fact]
    public void FailedTrackIsSkippedWithMessage()
    {
        var paths = Enumerable.Range(1, 2).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 2);

        _engine.Play(0);
        _output.RaiseFailed();
        WaitUntil(() => _engine.State.Current == 1);
        Assert.Contains("KAN IKKE SPILLE AV", _engine.State.Message ?? "");
    }

    // ---- M1 regression tests: the natural-end playback state machine (no real audio) ----
    // M1's defect was that a naturally-ending track never advanced: WasapiOutput cleared its item
    // before raising TrackEnded, so the engine's `State == Ended` guard could never be true and
    // playback parked in Stopped. These three pin the engine-side contract for the audit's three
    // scenarios — when the output reports a natural end (State==Ended + TrackEnded), playback
    // advances / skips / loops instead of stopping. (The WasapiOutput `_ended` latch that makes
    // State report Ended is device-level code covered by the PipelineTest gapless tests.)

    [Fact]
    public void UnplayableTrackMidPlaylistSkipsToNextPlayable()
    {
        // M1 scenario (a): an unplayable track mid-playlist must be skipped so playback continues
        // with the next playable track instead of stopping. Models the predictor-failure path: the
        // track that cannot play reports failure and the engine advances past it.
        var paths = Enumerable.Range(1, 3).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 3);

        _engine.Play(0);
        _output.RaiseEnded();                        // track 1 ends naturally -> advance
        WaitUntil(() => _engine.State.Current == 1); // now on track 2
        _output.RaiseFailed();                       // track 2 is unplayable
        WaitUntil(() => _engine.State.Current == 2); // skipped to track 3
        Assert.Equal(PlayState.Playing, _engine.State.PlayState); // playback continues, not stopped
    }

    [Fact]
    public void NaturalEndAutoAdvancesToNextTrack()
    {
        // M1 scenario (b): a track that ends on its own — which is what an unknown-duration track
        // does in the gapless chain (no prefetch can be prepared, so it runs to its true end) —
        // must auto-advance to the next track. Before the fix the dead State==Ended guard parked
        // the engine in Stopped here.
        var paths = Enumerable.Range(1, 3).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 3);

        _engine.Play(0);
        _output.RaiseEnded(); // track 1 reaches its natural end
        WaitUntil(() => _engine.State.Current == 1);
        Assert.Equal(PlayState.Playing, _engine.State.PlayState);
        Assert.Equal(2, _output.OpenCount); // the next track was opened
    }

    [Fact]
    public void SingleTrackWithRepeatLoopsInsteadOfStopping()
    {
        // M1 scenario (c): a single-track playlist with REPEAT must loop on natural end, not stop.
        // The chain's self-exclusion guard means the track always ends naturally here, so this
        // exercises exactly the TrackEnded -> advance path that was dead before the fix.
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 1);
        _engine.ToggleRepeat();
        _engine.Play(0);
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);
        int opens = _output.OpenCount;

        _output.RaiseEnded(); // natural end with REPEAT on
        WaitUntil(() => _output.OpenCount > opens); // re-opened (looped), not stopped
        Assert.Equal(0, _engine.State.Current);
        Assert.Equal(PlayState.Playing, _engine.State.PlayState);
    }

    [Fact]
    public void MediaOpenedPicksUpDurationReportedByTheOutput()
    {
        // m5: NotifyMediaOpened is wired to the output's MediaOpened success signal. A probe that
        // finds nothing (NullMetadata) keeps track durations null, so the duration pickup can only
        // come from the MediaOpened signal — isolating the wiring. (NotifyMediaOpened's other half
        // is the _failures counter reset; the skip-vs-hard-stop outcomes converge under the fake,
        // so that half is verified by inspection rather than a cheap assertion.)
        string dir = Path.Combine(Path.GetTempPath(), "retroamp-m5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new PlaylistStore(dir);
            var output = new FakeOutput();
            using var engine = new PlaybackController(output, new NullMetadata(), store);

            string trackPath = Path.Combine(dir, "a.mp3");
            File.WriteAllText(trackPath, "not really audio");
            engine.AddPaths(new[] { trackPath }, PlaybackController.AddMode.Never);
            WaitUntil(() => engine.State.Tracks.Count == 1);
            engine.Play(0);
            WaitUntil(() => engine.State.Current == 0);
            Assert.Null(engine.State.Tracks[0].DurationMs); // the probe found nothing

            output.RaiseMediaOpened(); // the output reports the track ready with its duration
            WaitUntil(() => engine.State.Tracks[0].DurationMs == 187_000);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void OpenFailureShowsErrorAndStops()
    {
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 1);

        _output.ThrowOnOpen = true;
        _engine.Play(0);
        Assert.Contains("FEIL", _engine.State.Message ?? "");
        Assert.Equal(1, _output.StopCount);
    }

    [Fact]
    public void VolumeShuffleRepeatAndRemainingToggleAndPersist()
    {
        _engine.SetVolume(0.5f, announce: true);
        Assert.Equal(0.5f, _engine.State.Volume);
        Assert.Equal(0.5f, _output.Volume);
        Assert.Contains("VOLUM: 50%", _engine.State.Message ?? "");

        _engine.ChangeVolume(0.2f);
        Assert.Equal(0.7f, _engine.State.Volume, 3);

        _engine.ToggleShuffle();
        _engine.ToggleRepeat();
        _engine.ToggleRemaining();
        Assert.True(_engine.State.Shuffle);
        Assert.True(_engine.State.Repeat);
        Assert.True(_engine.State.ShowRemaining);

        _engine.SaveNow();
        var s = _store.LoadSettings();
        Assert.Equal(0.7f, s.Volume, 3);
        Assert.True(s.Shuffle);
        Assert.True(s.Repeat);
        Assert.True(s.Remaining);
    }

    [Fact]
    public void RemoveAndMoveKeepThePlaylistCoherent()
    {
        var paths = Enumerable.Range(1, 4).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 4);

        _engine.Play(1); // track "2" is current
        long id2 = _engine.State.Tracks[1].Id;

        // Move the block {0,1} in front of position 3 (Alt+Down style): [c,a,b,d], first moved at 1.
        int first = _engine.MoveTracks(new[] { 0, 1 }, 3);
        Assert.Equal(1, first);
        Assert.Equal(id2, _engine.State.Tracks[2].Id); // current track followed the move
        Assert.Equal(2, _engine.State.Current);

        // Remove the current track -> playback stops and current becomes -1.
        _engine.RemoveIds(new HashSet<long> { id2 });
        Assert.Equal(-1, _engine.State.Current);
        Assert.Equal(3, _engine.State.Tracks.Count);
    }

    [Fact]
    public void PlaylistRoundTripsThroughTheStore()
    {
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 1);

        _engine.SaveNow();
        Assert.True(File.Exists(_store.PlaylistPath));

        // A fresh controller on the same folder restores the track (the file exists) and the settings.
        _engine.SetVolume(0.42f, announce: false);
        _engine.ToggleRepeat();
        _engine.SaveNow();
        using var second = new PlaybackController(new FakeOutput(), new FakeMetadata(), _store);
        WaitUntil(() => second.State.Tracks.Count == 1);
        Assert.Equal("a", second.State.Tracks[0].Title);
        Assert.Equal(a, second.State.Tracks[0].Location);
        Assert.Equal(0.42f, second.State.Volume, 3);
        Assert.True(second.State.Repeat);
    }

    [Fact]
    public void MissingFilesAreDroppedOnLoad()
    {
        string existing = MakeTrackFile("here.mp3");
        _store.SavePlaylist(M3u.Write(new[] { new Track(1, existing, "here", null) }));

        using var second = new PlaybackController(new FakeOutput(), new FakeMetadata(), _store);
        WaitUntil(() => second.State.Tracks.Count == 1);
        Assert.Equal("here", second.State.Tracks[0].Title);
    }

    [Fact]
    public void GaplessAdvanceSyncsStateToTheChain()
    {
        var paths = Enumerable.Range(1, 2).Select(i => MakeTrackFile($"{i}.mp3")).ToList();
        _engine.AddPaths(paths, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 2);

        _engine.Play(0);
        var predictor = _output.Predictor;
        Assert.NotNull(predictor);

        // The predictor offers what auto-advance would play next.
        var predicted = predictor!();
        Assert.Equal(_engine.State.Tracks[1].Id, predicted!.Id);

        // The chain gaplessly moves to the predicted track; the engine must sync to it.
        _output.RaiseAdvanced(predicted);
        Assert.Equal(1, _engine.State.Current);
        Assert.Equal(PlayState.Playing, _engine.State.PlayState);

        // Advancing again past the end yields nothing (repeat off, auto on).
        Assert.Null(predictor());
    }

    [Fact]
    public void SeekAndDurationHelpers()
    {
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => _engine.State.Tracks.Count == 1);

        Assert.Equal(187_000L, _engine.DurationMs());
        _engine.SeekToFraction(0.5f);
        Assert.Equal(93_500L, _output.PositionMs);
        _engine.SeekBy(-5);
        Assert.Equal(88_500L, _output.PositionMs);
        _engine.SeekMessage(0.25f);
        Assert.Contains("SPOL TIL", _engine.State.Message ?? "");

        // Prev within the first 3 s restarts the track instead of going back.
        _engine.Play(0);
        _output.PositionMs = 5000;
        _engine.Prev();
        Assert.Equal(0L, _output.PositionMs);
        Assert.Equal(0, _engine.State.Current);
    }

    [Fact]
    public void PlayPausePressedWithEmptyPlaylistAsksForFiles()
    {
        // The transport button doubles as the "open files" affordance when nothing is loaded.
        Assert.False(_engine.PlayPausePressed(0));
    }

    [Fact]
    public void PlayPauseButtonTogglesWithoutRestartingPlayback()
    {
        // Regression (M2.1): the transport button must behave exactly like the glyph, the Space
        // key, the media keys and the tray menu — pause while playing, never restart the track.
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.Never);
        WaitUntil(() => _engine.State.Tracks.Count == 1);
        Assert.Equal(PlayState.Stopped, _engine.State.PlayState);

        // Stopped: starts playback.
        Assert.True(_engine.PlayPausePressed(0));
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);

        // Playing: pauses at the current position — no SeekTo(0) restart.
        _output.PositionMs = 42_000;
        Assert.True(_engine.PlayPausePressed(0));
        WaitUntil(() => _engine.State.PlayState == PlayState.Paused);
        Assert.Equal(42_000L, _output.PositionMs); // the position survived the pause

        // Paused: resumes.
        Assert.True(_engine.PlayPausePressed(0));
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);
    }

    [Fact]
    public void PlayPressedFromPausedResyncsStateImmediately()
    {
        // Regression (M2.1): resuming through the play path must update the engine state in the
        // same call — the glyph/LED must not stay on "paused" while audio is actually playing.
        string a = MakeTrackFile("a.mp3");
        _engine.AddPaths(new[] { a }, PlaybackController.AddMode.IfStopped);
        WaitUntil(() => _engine.State.Tracks.Count == 1);
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);

        _engine.TogglePause();
        WaitUntil(() => _engine.State.PlayState == PlayState.Paused);

        _engine.PlayPressed(0);
        WaitUntil(() => _engine.State.PlayState == PlayState.Playing);
        Assert.True(_output.IsPlaying);
    }

    [Fact]
    public void CycleVisModeWrapsThroughAllModes()
    {
        // M3 WP B/D: cycling must visit every mode and wrap from the last back to the first
        // (the mode count grew with each visualization work package; Strings.VisModes leads).
        int count = Strings.VisModes.Length;
        for (int expected = 1; expected < count; expected++)
        {
            _engine.CycleVisMode();
            WaitUntil(() => _engine.State.VisMode == expected);
        }
        _engine.CycleVisMode();
        WaitUntil(() => _engine.State.VisMode == 0);
    }

    [Fact]
    public void StepVisPresetWrapsInBothDirections()
    {
        // The count-based stepping (WP B API) wraps forward and backward through the options.
        _engine.StepVisPreset(1, 5);
        WaitUntil(() => _engine.State.VisPreset == 1);
        _engine.StepVisPreset(-1, 5);
        WaitUntil(() => _engine.State.VisPreset == 0);
        _engine.StepVisPreset(-1, 5);
        WaitUntil(() => _engine.State.VisPreset == 4);
    }

    [Fact]
    public async System.Threading.Tasks.Task SetVisPresetPersistsAndClamps()
    {
        // WP D: the MilkDrop engine mirrors its normalised pool index into the state via
        // SetVisPreset (PresetAdvanced event → panel); it must persist and clamp at 0.
        _engine.SetVisPreset(3);
        WaitUntil(() => _engine.State.VisPreset == 3);

        // SaveSettings is synchronous: a fresh controller over the same store sees the selection.
        var reloaded = new PlaybackController(new FakeOutput(), new FakeMetadata(), _store);
        await reloaded.Loaded;
        Assert.Equal(3, reloaded.State.VisPreset);
        reloaded.Dispose();

        // Out-of-range indices clamp at 0 (the engine only ever reports valid pool positions).
        _engine.SetVisPreset(-2);
        WaitUntil(() => _engine.State.VisPreset == 0);
    }
}
