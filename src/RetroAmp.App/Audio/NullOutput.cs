using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// Fallback output used when the machine has no active audio render device: the UI still runs and
/// every attempt to play reports failure through the engine's normal error path (LCD message),
/// so the user sees why nothing is heard instead of a crash.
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

    public void Open(Track track, float volume) => TrackFailed?.Invoke();
    public void Clear() { }
    public void Resume() { }
    public void Pause() { }
    public void Stop() { }
    public void SeekTo(long ms) { }
    public void SetTrackPredictor(Func<Track?>? predictor) { }
    public void Dispose() { }
}
