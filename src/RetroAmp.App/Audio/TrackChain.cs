using System.Runtime.InteropServices;
using NAudio.Wave;
using RetroAmp.App.Ui;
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

    // Async MP3 seek machinery: a generation counter invalidates in-flight background seeks
    // (newer seek, track change or clear), and the token cancels their discard-read loops.
    private int _seekGeneration;
    private CancellationTokenSource? _seekCts;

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
        get { lock (_lock) return _current == null ? 0 : PositionOf(_current); }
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
            _seekGeneration++; // invalidate any in-flight async seek
            _seekCts?.Cancel();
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

    /// <summary>
    /// Seeks the current track to <paramref name="startMs"/>. Non-MP3 formats use Media Foundation's
    /// Position-based seek (probe-verified sample-accurate for WAV/FLAC/M4A on this machine). MP3 is
    /// different: MF's time-based Position mapping is unreliable for MP3 (probe-verified landings off
    /// by up to minutes), so MP3 seeks run as a background sequential discard-read instead — that is
    /// exactly the decode path playback uses, so the landing is correct by construction. The async
    /// seek installs under a generation guard; a newer seek, track change or clear supersedes it and
    /// playback continues uninterrupted until the new position is installed.
    /// </summary>
    public bool Seek(long startMs)
    {
        lock (_lock)
        {
            if (_current == null) return false;

            if (IsMp3(_current.Track.Location))
            {
                int generation = ++_seekGeneration;
                _prefetch?.Dispose();
                _prefetch = null;
                _predictionDone = false;
                var cts = new CancellationTokenSource();
                _seekCts?.Cancel();
                _seekCts = cts;
                Task.Run(() => SeekWorker(_current.Track, _current.Track.Location, startMs, generation, cts.Token));
                return true;
            }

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

    /// <summary>
    /// Background MP3 seek: builds the decode pipeline outside the lock, discard-reads sequentially
    /// to the target, then installs under a generation guard. Superseded seeks dispose their pipeline
    /// and leave the current track untouched (old audio keeps playing until a valid new position exists).
    /// </summary>
    private void SeekWorker(Track track, string location, long startMs, int generation, CancellationToken ct)
    {
        List<IDisposable>? leftovers = null;
        try
        {
            var (stage, durationMs, hasDuration, sourceChannels, disposables) = BuildPipeline(location, startMs: 0);
            leftovers = disposables;

            long targetBytes = startMs * (long)_outputFormat.SampleRate * _frameBytes / 1000;
            long counted = DiscardThrough(stage, targetBytes, ct);
            ct.ThrowIfCancellationRequested();

            var stream = new TrackStream(track, stage, durationMs, hasDuration, sourceChannels, disposables)
            {
                // Position accounting: the discarded output bytes ARE the landed position —
                // consumed frames at the output rate = bytes / frame size (PositionOf then
                // reports counted ms; keeping the rate factor here would scale it by rate/1000).
                ConsumedFrames = counted / _frameBytes,
            };
            leftovers = null; // ownership moved to the stream (or to the explicit dispose below)

            bool installed = false;
            lock (_lock)
            {
                if (_seekGeneration == generation && _current != null && _current.Track.Id == track.Id)
                {
                    _current.Dispose();
                    _current = stream;
                    _prefetch?.Dispose();
                    _prefetch = null;
                    _predictionDone = false;
                    _advancedTo = null;
                    _tap.Discontinuity();
                    installed = true;
                }
            }
            if (!installed) stream.Dispose();
            Diag.Log($"TrackChain seek '{Path.GetFileName(location)}' -> {startMs} ms: counted {counted}/{targetBytes} bytes, position={(installed ? startMs : -1)} ms, installed={installed}");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer seek or a track change — nothing further to do.
        }
        catch (Exception ex)
        {
            Diag.Log($"TrackChain async seek FAILED '{location}': {ex.Message}");
        }
        finally
        {
            if (leftovers != null)
                foreach (var d in leftovers)
                    try { d.Dispose(); } catch (Exception) { /* best effort */ }
        }
    }

    /// <summary>
    /// Discard-reads through <paramref name="stage"/> until <paramref name="targetBytes"/> output bytes
    /// have been counted. Counting is garbage-tolerant: NAudio/Media Foundation occasionally returns
    /// sample buffers whose tail holds uninitialised floats (probe-verified, non-deterministic on
    /// compressed input); only bytes up to the first clearly invalid sample count as consumed, so the
    /// landing stays aligned with audible audio. A wholly invalid buffer counts in full (stalling would
    /// be worse than a bounded overshoot); five consecutive such buffers abort the seek.
    /// </summary>
    internal static long DiscardThrough(IWaveProvider stage, long targetBytes, CancellationToken ct)
    {
        const int chunk = 4608; // playback-sized reads; large reads are the garbage-prone path
        var buf = new byte[chunk];
        long counted = 0;
        int allBadRun = 0;
        while (counted < targetBytes)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(chunk, targetBytes - counted);
            int got = stage.Read(buf.AsSpan(0, want));
            if (got <= 0) break; // end of track
            int valid = got;
            for (int i = 0; i + 4 <= got; i += 4)
            {
                float v = BitConverter.ToSingle(buf, i);
                if (!float.IsFinite(v) || Math.Abs(v) > 1000f) { valid = i; break; }
            }
            if (valid == 0)
            {
                counted += got; // wholly invalid buffer: take the (bounded) overshoot rather than stall
                if (++allBadRun >= 5) throw new InvalidOperationException("discard-read hit consecutive invalid buffers");
            }
            else
            {
                allBadRun = 0;
                counted += valid;
            }
        }
        return Math.Min(counted, targetBytes);
    }

    private static bool IsMp3(string location) =>
        string.Equals(Path.GetExtension(location), ".mp3", StringComparison.OrdinalIgnoreCase);

    public void ClearTrack()
    {
        lock (_lock)
        {
            _seekGeneration++; // invalidate any in-flight async seek
            _seekCts?.Cancel();
            _current?.Dispose();
            _current = null;
            _prefetch?.Dispose();
            _prefetch = null;
            _predictionDone = false;
            _advancedTo = null;
        }
    }

    /// <summary>
    /// Raised when the predicted next track could not be opened (M1): the failure is surfaced
    /// instead of swallowed, so it is never silent. The engine's skip loop engages when the
    /// current track ends naturally (TrackEnded -> advance -> Open fails -> TrackFailed -> skip),
    /// which keeps a good current track playing to its end instead of cutting it short.
    /// </summary>
    public event Action<Track>? PredictionFailed;

    public int Read(Span<byte> buffer)
    {
        while (true)
        {
            // --- Phase 1 (lock): decide whether to predict the next track. The decision captures
            // validation tokens (the current stream reference + the seek generation) that phase 2
            // uses to publish safely after the open.
            PendingPrediction? pending = null;
            lock (_lock)
            {
                if (_current == null) return 0;

                // Gapless preparation: near the end, open the predicted next track.
                if (_prefetch == null && !_predictionDone && _predictor != null)
                {
                    long remaining = _current.HasDuration
                        ? _current.DurationMs - PositionOf(_current)
                        : long.MaxValue;
                    if (remaining < PrefetchThresholdMs)
                    {
                        Track? next = null;
                        try { next = _predictor(); }
                        catch (Exception) { next = null; }

                        if (next != null && next.Id != _current.Track.Id)
                            pending = new PendingPrediction(next, _current, _seekGeneration);
                        else
                            _predictionDone = true; // nothing follows
                    }
                }
            }

            // --- Phase 2 (no lock): open the predicted track. The open does real file I/O (open +
            // Media Foundation init + resampler setup — 10-150 ms on ARM64 with a cold cache), and
            // holding _lock across it would stall the UI threads that poll PositionMs through the
            // same lock at ~30 Hz — exactly at the gapless handoff, the most perceptually sensitive
            // moment (m2). The result is published under the lock only if the chain still expects
            // this prediction (same current stream, no seek since); a superseded open is dropped.
            if (pending != null)
            {
                var pred = pending.Value; // non-nullable local: member access is not lifted on Nullable<T>
                try
                {
                    var opened = OpenStream(pred.Entry, pred.Entry.Location);
                    lock (_lock)
                    {
                        if (_current == pred.Current && _seekGeneration == pred.Generation && _prefetch == null)
                            _prefetch = opened;
                        else
                            opened.Dispose(); // superseded (track change, clear or seek): drop it
                    }
                }
                catch (Exception ex)
                {
                    // The predicted file is unplayable: surface it (M1) instead of swallowing it,
                    // and stop predicting for the current track.
                    Diag.Log($"TrackChain prediction failed for track {pred.Entry.Id} '{pred.Entry.Location}': {ex.Message}");
                    PredictionFailed?.Invoke(pred.Entry);
                    lock (_lock) _predictionDone = true;
                }
            }

            // --- Phase 3 (lock): read the current block, or promote a prepared next track.
            lock (_lock)
            {
                if (_current == null) return 0;

                int read = _current.Source.Read(buffer);
                if (read > 0)
                {
                    // Tap anchor = the block's FIRST frame (PcmTap.Write contract): capture the
                    // position before consuming, then advance. The handoff probe keeps the
                    // block-END position for continuity with the M0 correlator (its carrier
                    // search expects block-end pts).
                    long ptsStartMs = PositionOf(_current);
                    _current.ConsumedFrames += read / _frameBytes;
                    _tap.Write(MemoryMarshal.Cast<byte, float>(buffer[..read]), _outputFormat.Channels, ptsStartMs);
                    _tap.Position(ptsStartMs * 1000);
                    // Perf/sync M0: handoff timeline (wall time, presentation position, block size)
                    // for the audio→visualisation offset reconstruction. Instrumentation only.
                    if (PerfProbe.Enabled)
                        PerfProbe.Handoff(VisRenderer.NowNs(), PositionOf(_current), read / _frameBytes);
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

    /// <summary>Validation tokens for a prediction opened outside the lock (m2): the publish is
    /// accepted only while the current stream is still the one predicted from and no seek has
    /// superseded the prediction window.</summary>
    private readonly struct PendingPrediction
    {
        public PendingPrediction(Track entry, TrackStream current, int generation)
        {
            Entry = entry;
            Current = current;
            Generation = generation;
        }

        public Track Entry { get; }
        public TrackStream Current { get; }
        public int Generation { get; }
    }

    /// <summary>Opens one track as float32 at the output rate/channels: MF reader -> resample -> adapt.</summary>
    private TrackStream OpenStream(Track track, string path, long startMs = 0)
    {
        var (stage, durationMs, hasDuration, sourceChannels, disposables) = BuildPipeline(path, startMs);
        return new TrackStream(track, stage, durationMs, hasDuration, sourceChannels, disposables)
        {
            // A seek-opened stream starts its consumed-frame count at the seek landing point, so the
            // reported position is absolute (the old code restarted the position at 0 after every seek).
            StartPositionMs = startMs,
        };
    }

    /// <summary>Absolute position (ms) of a stream: seek landing offset + consumed frames.</summary>
    private long PositionOf(TrackStream s) =>
        s.StartPositionMs + s.ConsumedFrames * 1000 / _outputFormat.SampleRate;

    /// <summary>
    /// Builds the decode pipeline for one file: MF reader -> resample -> depth/channel adaptation.
    /// <paramref name="startMs"/> uses Media Foundation's Position-based seek (decoded-output byte
    /// space) — accurate for PCM-like formats, unreliable for MP3 (which seeks via discard-read
    /// instead; see <see cref="Seek"/>). Pass 0 to build from the beginning.
    /// </summary>
    private (IWaveProvider Stage, long DurationMs, bool HasDuration, int SourceChannels, List<IDisposable> Disposables)
        BuildPipeline(string path, long startMs)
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
            return (stage, durationMs, hasDuration, fmt.Channels, disposables);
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

        /// <summary>Position (ms) at which this stream was opened — the landing point of a seek,
        /// 0 for a normal open. Position reporting is absolute, so a seeked track does not restart
        /// its displayed position at zero.</summary>
        public long StartPositionMs;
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
