using NAudio.Wave;
using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// Metadata reader backed by Media Foundation: track duration from the decoded stream length and
/// an average bitrate derived from file size and duration.
///
/// Tag-based fields (artist, album, embedded art) are deferred to M2: this machine has no
/// compressed-audio test files, so shell-property/tag extraction cannot be verified here. The LCD
/// falls back to the drawn disc and plain titles in the meantime — the same fallback the Android
/// original uses when a file carries no metadata.
/// </summary>
public sealed class NaudioMetadataReader : IMetadataReader
{
    public long? ReadDurationMs(string path)
    {
        try
        {
            using var reader = new MediaFoundationReader(path);
            var bytesPerSecond = reader.WaveFormat.AverageBytesPerSecond;
            if (bytesPerSecond <= 0 || reader.Length <= 0) return null;
            long ms = reader.Length * 1000 / bytesPerSecond;
            return ms > 0 ? ms : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public NowPlaying ReadInfo(string path, long trackId)
    {
        int? bitrateKbps = null;
        long? durationMs = ReadDurationMs(path);
        try
        {
            long bytes = new FileInfo(path).Length;
            if (durationMs is > 0 && bytes > 0)
            {
                // Average bitrate: bits / duration. Same rounding as the Android original.
                int kbps = (int)(bytes * 8.0 / durationMs.Value + 0.5);
                if (kbps > 0) bitrateKbps = kbps;
            }
        }
        catch (Exception)
        {
            // File may have vanished; bitrate is best-effort.
        }
        return new NowPlaying(trackId, null, null, null, bitrateKbps);
    }
}
