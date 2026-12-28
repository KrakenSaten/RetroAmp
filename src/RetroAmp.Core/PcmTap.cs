using System.Diagnostics;

namespace RetroAmp.Core;

/// <summary>
/// Ring buffer with the most recently played PCM frames (left/right), normalised to float in -1..1.
/// Ported from the Android reference (playback/AudioTap.kt), decoupled from Media3: the Windows
/// output pipeline (decode -> PCM -> WASAPI) writes from its render thread and the visualisation
/// reads from the UI thread.
///
/// The data is the app's own decoded audio — no microphone involved. Because frames are tapped as
/// they are handed to the output device they run ahead of what is heard; <see cref="Read"/>
/// therefore looks up the frames matching the output's actual playback position, exactly like the
/// Android original does with the AudioSink position. <see cref="OutputLatencyUs"/> back-compensates
/// the device's handoff→heard latency so the window ends at the true heard position (perf/sync M1).
/// </summary>
public sealed class PcmTap : IAudioTap
{
    private const int Size = 1 << 17; // ~3 s at 44.1 kHz; covers the output buffer with good margin
    private const int Mask = Size - 1;
    private const long TimeUnset = -0x8000_0000_0000_0000L; // C.TIME_UNSET equivalent

    private readonly object _lock = new();
    private readonly float[] _left = new float[Size];
    private readonly float[] _right = new float[Size];
    private long _written;          // frames written since the last reset
    private long _anchorFrame = -1; // frame index matching _anchorUs
    private long _anchorUs;
    private int _rate;

    private long _posUs = TimeUnset;
    private long _posWallNs;

    private readonly Func<long> _clockNs;

    public PcmTap(Func<long>? clockNs = null)
    {
        _clockNs = clockNs ?? MonotonicNs;
    }

    private static long MonotonicNs() => Stopwatch.GetTimestamp() * 1_000_000_000L / Stopwatch.Frequency;

    /// <summary>Sample rate of the stream being played; 0 when unknown / not playing. Read by the display.</summary>
    public int SampleRate { get; private set; }

    /// <summary>Channel count of the stream being played; 0 when unknown.</summary>
    public int Channels { get; private set; }

    /// <summary>False when the audio format cannot be tapped; the visualisation then shows "no signal".</summary>
    public bool Supported { get; private set; } = true;

    /// <summary>
    /// Output latency compensation in microseconds: the delay between a frame being handed to the
    /// output device and it being heard. The heard-position estimate subtracts it so the analysis
    /// window ends at the true heard position (Android AudioSink parity). 0 = no compensation (the
    /// estimate ends at the handoff side). Set by the audio output from the measured device
    /// latency — see WasapiOutput.OutputLatencyCompensationUs.
    /// </summary>
    public long OutputLatencyUs { get; set; }

    /// <summary>Called by the output thread when a track starts (or its format changes).</summary>
    public void Configure(int sampleRate, int channels)
    {
        lock (_lock)
        {
            _rate = sampleRate > 0 && channels > 0 ? sampleRate : 0;
            _anchorFrame = -1;
            _posUs = TimeUnset;
        }
        SampleRate = Math.Max(0, sampleRate);
        Channels = Math.Max(0, channels);
        Supported = sampleRate > 0 && channels > 0;
    }

    /// <summary>Called on stop/seek/track change: the position anchor is invalid until the next write.</summary>
    public void Discontinuity()
    {
        lock (_lock)
        {
            _anchorFrame = -1;
            _posUs = TimeUnset;
        }
    }

    /// <summary>Playback position in microseconds (called by the output thread as it consumes frames).</summary>
    public void Position(long us)
    {
        if (us == TimeUnset) return;
        lock (_lock)
        {
            _posUs = us;
            _posWallNs = _clockNs();
        }
    }

    /// <summary>
    /// Copies <paramref name="interleaved"/> samples (any supported PCM width pre-converted to float
    /// in -1..1) into the ring. <paramref name="ptsMs"/> is the presentation time of the first frame.
    /// Called from the output thread only.
    /// </summary>
    public void Write(ReadOnlySpan<float> interleaved, int channels, long ptsMs)
    {
        if (channels <= 0) return;
        lock (_lock)
        {
            if (_rate <= 0) return;
            int frames = interleaved.Length / channels;
            if (frames <= 0) return;

            _anchorFrame = _written;
            _anchorUs = ptsMs * 1000;

            int w = (int)(_written & Mask);
            for (int i = 0; i < frames; i++)
            {
                float l = Clamp(interleaved[i * channels]);
                float r = channels > 1 ? Clamp(interleaved[i * channels + 1]) : l;
                _left[w] = l;
                _right[w] = r;
                w = (w + 1) & Mask;
            }
            _written += frames;
        }
    }

    private static float Clamp(float v) => v > 1f ? 1f : v < -1f ? -1f : v;

    /// <summary>
    /// Fills <paramref name="outL"/>/<paramref name="outR"/> with the most recent frames that were
    /// actually played (the window ends at the heard position). Returns false when no data exists for
    /// the position (stopped, just seeked, tapping off).
    /// </summary>
    public bool Read(float[] outL, float[] outR, bool playing) => Read(outL, outR, outL.Length, playing);

    /// <summary>Like <see cref="Read(float[], float[], bool, bool)"/>, but only the first <paramref name="count"/> slots are filled.</summary>
    public bool Read(float[] outL, float[] outR, int count, bool playing)
    {
        lock (_lock)
        {
            if (_anchorFrame < 0 || _posUs == TimeUnset || _rate <= 0) return false;

            long heardUs = _posUs;
            if (playing)
            {
                long elapsedUs = (_clockNs() - _posWallNs) / 1000;
                // Back-compensate the output latency (perf/sync M1): the window must end where the
                // listener actually is, not where the device was fed. The 120 ms clamp bounds the
                // wall-clock extrapolation between position updates; when Position updates stall the
                // estimate freezes (conservative), and when the compensation exceeds the data before
                // the anchor the existing first<0 guard degrades gracefully to "no data".
                heardUs += Math.Clamp(elapsedUs, 0, 120_000) - OutputLatencyUs;
            }
            long end = _anchorFrame + (heardUs - _anchorUs) * _rate / 1_000_000;
            long first = end - count;
            if (end > _written || first < 0 || first < _written - Size) return false;

            int idx = (int)(first & Mask);
            for (int i = 0; i < count; i++)
            {
                outL[i] = _left[idx];
                outR[i] = _right[idx];
                idx = (idx + 1) & Mask;
            }
            return true;
        }
    }
}
