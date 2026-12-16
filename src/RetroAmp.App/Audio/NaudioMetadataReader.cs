using NAudio.Wave;
using RetroAmp.Core;

namespace RetroAmp.App.Audio;

/// <summary>
/// Metadata reader backed by Media Foundation plus the hand-rolled <see cref="TagReader"/>:
/// track duration from the decoded stream length, an average bitrate derived from file size and
/// duration, and artist/album/embedded artwork from the file's ID3/FLAC/MP4 tags.
///
/// Parity with the Android original's <c>PlayerEngine.NowPlaying</c> (art/artist/album/bitrate):
/// the controller calls <see cref="ReadInfo"/> on a background task and raises
/// <c>NowPlayingChanged</c>; the LCD renders the art (ArtView) or falls back to the drawn disc
/// when a file carries no embedded picture — the same fallback the Android original uses.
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
        // Tag metadata is best-effort and never throws (TagReader swallows I/O/parse failures).
        var tags = TagReader.Read(path);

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

        return new NowPlaying(trackId, tags.Art, tags.Artist, tags.Album, bitrateKbps);
    }
}
