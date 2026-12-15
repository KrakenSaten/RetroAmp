using System.Runtime.InteropServices;
using NAudio.Wave;
using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// Gapless track chain for the WASAPI output (the Windows counterpart of the way ExoPlayer keeps
/// the next track ready): decodes the current track with Media Foundation, adapts it to a fixed
/// output format (device mix rate/channels, float32), and — when the end of the current track is
/// near — opens the engine-predicted next track ahead of time so playback can continue
/// sample-accurately instead of stopping the device between tracks.
///
/// Every final PCM block is tapped into the <see cref="PcmTap"/> that feeds the visualisation
/// analyser, with the played position so the read window tracks what is actually heard.
/// </summary>
internal sealed class TrackChain : IWaveProvider
{
    /// <summary>Open the next track when less than this remains of the current one.</summary>
    private const int PrefetchThresholdMs = 1500;

    private readonly object _lock = new();
    private readonly PcmTap _tap;
    private readonly WaveFormat _outputFormat;
    private readonly int _frameBytes; // output format is always float32
    private Func<Track?>? _predictor;

    private TrackStream? _current;
    private TrackStream? _prefetch;
    private bool _predictionDone; // nothing more to prepare (failed or nothing follows)
    private Track? _advancedTo;   // gaplessly promoted track, pending engine sync

    public WaveFormat WaveFormat => _outputFormat;

    public TrackChain(PcmTap tap, WaveFormat outputFormat)
    {
        _tap = tap;
        _outputFormat = outputFormat;
        _frameBytes = outputFormat.Channels * 4;
    }

    public void SetPredictor(Func<Track?>? predictor)
    {
        lock (_lock) _predictor = predictor;
    }

    /// <summary>The track the chain gaplessly advanced to; null when there is none pending.</summary>
    public Track? TakeAdvancedTrack()
    {
        lock (_lock)
        {
            var t = _advancedTo;
            _advancedTo = null;
            return t;
        }
    }

    public long PositionMs
    {
        get { lock (_lock) return _current == null ? 0 : _current.ConsumedFrames * 1000 / _outputFormat.SampleRate; }
    }

    public long? DurationMs
    {
        get { lock (_lock) return _current is { HasDuration: true } ? _current.DurationMs : null; }
    }

    /// <summary>Native channel count of the current track (for the STEREO/MONO indicator).</summary>
    public int SourceChannels
    {
        get { lock (_lock) return _current?.SourceChannels ?? 0; }
    }

    /// <summary>Opens <paramref name="track"/> (optionally from <paramref name="startMs"/>) as the current track.</summary>
    public void SetTrack(Track track, string path, long startMs = 0)
    {
        lock (_lock)
        {
            _current?.Dispose();
            _prefetch?.Dispose();
            _prefetch = null;
            _predictionDone = false;
            _advancedTo = null;
            _current = OpenStream(track, path, startMs);
            _tap.Configure(_outputFormat.SampleRate, _outputFormat.Channels);
            _tap.Discontinuity();
        }
    }

    /// <summary>Reopens the current track from <paramref name="startMs"/> (seek).</summary>
    public bool Seek(long startMs)
    {
        lock (_lock)
        {
            if (_current == null) return false;
            try
            {
                var fresh = OpenStream(_current.Track, _current.Track.Location, startMs);
                _current.Dispose();
                _current = fresh;
                _prefetch?.Dispose();
                _prefetch = null;
                _predictionDone = false;
                _advancedTo = null;
                _tap.Discontinuity();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public void ClearTrack()
    {
        lock (_lock)
        {
            _current?.Dispose();
            _current = null;
            _prefetch?.Dispose();
            _prefetch = null;
            _predictionDone = false;
            _advancedTo = null;
        }
    }

    public int Read(Span<byte> buffer)
    {
        lock (_lock)
        {
            while (true)
            {
                if (_current == null) return 0;

                // Gapless preparation: near the end, open the predicted next track.
                if (_prefetch == null && !_predictionDone && _predictor != null)
                {
                    long remaining = _current.HasDuration
                        ? _current.DurationMs - _current.ConsumedFrames * 1000 / _outputFormat.SampleRate
                        : long.MaxValue;
                    if (remaining < PrefetchThresholdMs)
                    {
                        Track? next = null;
                        try { next = _predictor(); }
                        catch (Exception) { next = null; }

                        if (next != null && next.Id != _current.Track.Id)
                        {
                            try { _prefetch = OpenStream(next, next.Location); }
                            catch (Exception) { _predictionDone = true; } // bad file: stop predicting
                        }
                        else
                        {
                            _predictionDone = true; // nothing follows
                        }
                    }
                }

                int read = _current.Source.Read(buffer);
                if (read > 0)
                {
                    _current.ConsumedFrames += read / _frameBytes;
                    long ptsMs = _current.ConsumedFrames * 1000 / _outputFormat.SampleRate;
                    _tap.Write(MemoryMarshal.Cast<byte, float>(buffer[..read]), _outputFormat.Channels, ptsMs);
                    _tap.Position(ptsMs * 1000);
                    return read;
                }

                // End of the current track: promote the prepared next track without stopping the device.
                if (_prefetch != null)
                {
                    var promoted = _prefetch;
                    _prefetch = null;
                    _predictionDone = false;
                    _current.Dispose();
                    _current = promoted;
                    _advancedTo = promoted.Track;
                    _tap.Discontinuity();
                    continue;
                }
                return 0; // true end -> the player stops -> TrackEnded
            }
        }
    }

    /// <summary>Opens one track as float32 at the output rate/channels: MF reader -> resample -> adapt.</summary>
    private TrackStream OpenStream(Track track, string path, long startMs = 0)
    {
        var reader = new MediaFoundationReader(path,
            new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
        try
        {
            var fmt = reader.WaveFormat;
            long durationMs = 0;
            bool hasDuration = false;
            if (reader.Length > 0 && fmt.AverageBytesPerSecond > 0)
            {
                durationMs = reader.Length * 1000 / fmt.AverageBytesPerSecond;
                hasDuration = true;
            }

            // Seek to the start position in native bytes (MediaFoundationReader.Position is settable).
            if (startMs > 0 && fmt.AverageBytesPerSecond > 0)
            {
                long startBytes = startMs * fmt.AverageBytesPerSecond / 1000;
                try { reader.Position = Math.Min(startBytes, Math.Max(0, reader.Length - 1)); }
                catch (Exception) { /* stay at the beginning */ }
            }

            IWaveProvider stage = reader;
            var disposables = new List<IDisposable> { reader };

            if (fmt.SampleRate != _outputFormat.SampleRate)
            {
                var resampled = new MediaFoundationResampler(reader, FloatFormat(_outputFormat.SampleRate, fmt.Channels));
                disposables.Add(resampled);
                stage = resampled;
            }

            // Depth/channel adaptation to the fixed output format (float32, mix channels).
            if (!IsFloat32(stage.WaveFormat))
                stage = new PcmToFloatProvider(stage);
            if (stage.WaveFormat.Channels != _outputFormat.Channels)
                stage = new FloatChannelAdapter(stage, _outputFormat.Channels);

            Diag.Log($"TrackChain opened '{path}': {fmt.SampleRate} Hz, {fmt.Channels} ch, {fmt.BitsPerSample} bit, {(hasDuration ? durationMs + " ms" : "no duration")}");
            return new TrackStream(track, stage, durationMs, hasDuration, fmt.Channels, disposables);
        }
        catch (Exception ex)
        {
            Diag.Log($"TrackChain FAILED to open '{path}': {ex.Message}");
            reader.Dispose();
            throw;
        }
    }

    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private static bool IsFloat32(WaveFormat f)
    {
        if (f.BitsPerSample != 32) return false;
        return f.Encoding == WaveFormatEncoding.IeeeFloat ||
               (f is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubFormat);
    }

    private static WaveFormat FloatFormat(int rate, int channels) =>
        new WaveFormatExtensible(rate, 32, channels, useIeeeFloat: true, validBitsPerSample: 32,
            channelMask: channels == 1 ? 4 : channels == 2 ? 3 : 0);

    /// <summary>
    /// Converts little-endian PCM (16/24/32-bit) to float32 at the same rate/channels. NAudio's
    /// WaveToSampleProvider only accepts float sources, so the conversion happens here at byte level.
    /// </summary>
    private sealed class PcmToFloatProvider : IWaveProvider
    {
        private readonly IWaveProvider _source;
        private readonly int _bytesPerSample;
        private readonly int _channels;
        private readonly WaveFormat _format;
        private readonly byte[] _raw = new byte[1 << 16];

        public PcmToFloatProvider(IWaveProvider source)
        {
            _source = source;
            var f = source.WaveFormat;
            if (f.BitsPerSample is not (16 or 24 or 32))
                throw new NotSupportedException($"Cannot convert {f.BitsPerSample}-bit PCM to float");
            _bytesPerSample = f.BitsPerSample / 8;
            _channels = f.Channels;
            _format = FloatFormat(f.SampleRate, f.Channels);
        }

        public WaveFormat WaveFormat => _format;

        public int Read(Span<byte> buffer)
        {
            int frameBytes = _bytesPerSample * _channels;
            int maxFrames = Math.Min(buffer.Length / (4 * _channels), _raw.Length / frameBytes);
            if (maxFrames == 0) return 0;
            int read = _source.Read(_raw.AsSpan(0, maxFrames * frameBytes));
            int frames = read / frameBytes;
            int outPos = 0;
            for (int i = 0; i < frames; i++)
            {
                for (int c = 0; c < _channels; c++)
                {
                    int off = i * frameBytes + c * _bytesPerSample;
                    float sample = _bytesPerSample switch
                    {
                        2 => BitConverter.ToInt16(_raw, off) / 32768f,
                        4 => BitConverter.ToInt32(_raw, off) / 2147483648f,
                        _ => Read24(_raw, off) / 8388608f,
                    };
                    BitConverter.GetBytes(sample).CopyTo(buffer[outPos..]);
                    outPos += 4;
                }
            }
            return frames * _channels * 4;
        }

        private static int Read24(byte[] b, int off)
        {
            int v = b[off] | (b[off + 1] << 8) | (b[off + 2] << 16);
            return (v ^ 0x800000) - 0x800000; // sign-extend 24-bit
        }
    }

    /// <summary>
    /// Channel-count converter on interleaved float32 bytes: mono->stereo duplication and
    /// stereo->mono averaging (the cases that occur in practice).
    /// </summary>
    private sealed class FloatChannelAdapter : IWaveProvider
    {
        private readonly IWaveProvider _source;
        private readonly int _srcChannels;
        private readonly int _targetChannels;
        private readonly WaveFormat _format;
        private readonly float[] _scratch = new float[4096];

        public FloatChannelAdapter(IWaveProvider source, int targetChannels)
        {
            _source = source;
            _srcChannels = source.WaveFormat.Channels;
            _targetChannels = targetChannels;
            if (!((_srcChannels == 1 && targetChannels == 2) || (_srcChannels == 2 && targetChannels == 1) || _srcChannels == targetChannels))
                throw new NotSupportedException($"Cannot adapt {_srcChannels} channels to {targetChannels}");
            _format = FloatFormat(source.WaveFormat.SampleRate, targetChannels);
        }

        public WaveFormat WaveFormat => _format;

        public int Read(Span<byte> buffer)
        {
            if (_srcChannels == _targetChannels)
                return _source.Read(buffer);

            int srcFrames = buffer.Length / (4 * _srcChannels);
            int read = _source.Read(MemoryMarshal.AsBytes(_scratch.AsSpan(0, srcFrames * _srcChannels)));
            int frames = read / (4 * _srcChannels);
            int outPos = 0;
            for (int i = 0; i < frames; i++)
            {
                if (_srcChannels == 1)
                {
                    float v = _scratch[i];
                    BitConverter.GetBytes(v).CopyTo(buffer[outPos..]); outPos += 4;
                    BitConverter.GetBytes(v).CopyTo(buffer[outPos..]); outPos += 4;
                }
                else
                {
                    float v = (_scratch[i * 2] + _scratch[i * 2 + 1]) * 0.5f;
                    BitConverter.GetBytes(v).CopyTo(buffer[outPos..]); outPos += 4;
                }
            }
            return outPos;
        }
    }

    private sealed class TrackStream : IDisposable
    {
        public Track Track;
        public IWaveProvider Source;
        public long DurationMs;
        public bool HasDuration;
        public long ConsumedFrames; // frames consumed at the output rate
        public int SourceChannels;  // native channels of the decoded stream
        private readonly List<IDisposable> _disposables;

        public TrackStream(Track track, IWaveProvider source, long durationMs, bool hasDuration,
            int sourceChannels, List<IDisposable> disposables)
        {
            Track = track;
            Source = source;
            DurationMs = durationMs;
            HasDuration = hasDuration;
            SourceChannels = sourceChannels;
            _disposables = disposables;
        }

        public void Dispose()
        {
            foreach (var d in _disposables)
            {
                try { d.Dispose(); }
                catch (Exception) { /* best effort */ }
            }
        }
    }
}
