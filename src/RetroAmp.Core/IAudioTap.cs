namespace RetroAmp.Core;

/// <summary>
/// Contract for the PCM tap that feeds the spectrum analyser. Implemented by the audio pipeline:
/// a ring buffer of recently decoded PCM frames (left/right), read by the UI/visualisation thread.
/// Conceptually ported from the Android reference's <c>AudioTap</c> (playback/AudioTap.kt) but
/// decoupled from Media3/ExoPlayer so the Windows NAudio/WASAPI pipeline can provide it.
/// The analyser reads the frames corresponding to the current playback position.
/// </summary>
public interface IAudioTap
{
    /// <summary>Sample rate (Hz) of the stream being played; 0 when unknown / not playing.</summary>
    int SampleRate { get; }

    /// <summary>
    /// Fills <paramref name="outL"/> and <paramref name="outR"/> (up to their Length) with the most
    /// recently played PCM frames normalised to float in -1..1. Returns false when no data is
    /// available for the current position (stopped, just seeked, or the tap is off).
    /// </summary>
    bool Read(float[] outL, float[] outR, bool playing);
}