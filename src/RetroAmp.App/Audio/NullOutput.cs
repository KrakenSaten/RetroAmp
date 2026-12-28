using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// Fallback output used when the machine has no active audio render device: the UI still runs.
/// It can never play, so Open is a no-op — raising TrackFailed per attempt would make the engine
/// walk the whole playlist flashing one error per track. MainWindow surfaces the no-audio-device
/// condition once at startup instead (m9).
/// </summary>
public sealed class NullOutput : IAudioOutput
{
    private readonly PcmTap _tap = new();

    public IAudioTap Tap => _tap;
    public OutputState State => OutputState.Idle;
    public bool HasItem => false;
    public bool IsPlaying => false;
    public long PositionMs => 0;
    public long? DurationMs => null;
    public int SampleRate => 0;
    public int Channels => 0;
    public float Volume { get; set; }

#pragma warning disable CS0067 // Interface events that a silent output never raises.
    public event Action? TrackEnded;
    public event Action? TrackFailed;
    public event Action? MediaOpened;
    public event Action<Track>? TrackAdvanced;
#pragma warning restore CS0067

    public void Open(Track track, float volume) { } // m9: no-op — see the class remarks
    public void Clear() { }
    public void Resume() { }
    public void Pause() { }
    public void Stop() { }
    public void SeekTo(long ms) { }
    public void SetTrackPredictor(Func<Track?>? predictor) { }
    public void Dispose() { }
}
