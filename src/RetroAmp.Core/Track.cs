using System.Globalization;

namespace RetroAmp.Core;

/// <summary>
/// En låt i spillelisten. Ported from the Android reference (core/Track.kt).
/// On Android <c>uri</c> was a SAF content:// URI; on Windows <see cref="Location"/> is a
/// filesystem path (or a file:// URL / stream URL for M3U entries).
/// </summary>
public sealed record Track(long Id, string Location, string Title, long? DurationMs = null);

/// <summary>Helpers ported from the original Windows player (Fmt / GetFileNameWithoutExtension).</summary>
public static class TrackInfo
{
    /// <summary>Strips directory and extension, like Path.GetFileNameWithoutExtension in the original.</summary>
    public static string TitleFromName(string name)
    {
        int slash = name.LastIndexOfAny(new[] { '/', '\\' });
        string baseName = slash >= 0 ? name.Substring(slash + 1) : name;
        int dot = baseName.LastIndexOf('.');
        return dot > 0 ? baseName.Substring(0, dot) : baseName;
    }

    /// <summary>mm:ss, or h:mm:ss over an hour — same format as Fmt() in the original.</summary>
    public static string FormatTime(long ms)
    {
        long total = Math.Max(0, ms) / 1000;
        long hours = total / 3600;
        long minutes = (total % 3600) / 60;
        long seconds = total % 60;
        return hours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", total / 60, seconds);
    }
}

/// <summary>Audio/playlist extension sets. WMA is playable on Windows via Media Foundation (unlike Android).</summary>
public static class AudioFormats
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "wav", "wma", "m4a", "aac", "flac", "ogg", "oga", "opus",
    };

    public static readonly HashSet<string> PlaylistExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "m3u", "m3u8",
    };

    private static string Ext(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot >= 0 ? name.Substring(dot + 1) : string.Empty;
    }

    public static bool IsAudio(string name) => Extensions.Contains(Ext(name));
    public static bool IsPlaylist(string name) => PlaylistExtensions.Contains(Ext(name));
}