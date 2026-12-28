using System.Text;

namespace RetroAmp.Core;

/// <summary>One parsed M3U entry: a location plus optional title/duration from a preceding #EXTINF.</summary>
public sealed record M3uEntry(string Location, string? Title, int? Seconds);

/// <summary>
/// M3U/M3U8 parse + write, ported from the original (LoadM3u / SaveState). The Windows playlist format
/// (M3U with #EXTINF) is preserved so playlists from the original Windows player can be imported.
/// </summary>
public static class M3u
{
    public static List<M3uEntry> Parse(string text)
    {
        var outList = new List<M3uEntry>();
        int? seconds = null;
        string? title = null;

        foreach (var raw in text.Split('\n'))
        {
            // Trim whitespace/CR, then strip a leading UTF-8 BOM if present.
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = line.IndexOf(',');
                if (comma > 8) // "#EXTINF:" is 8 chars
                {
                    var secText = line.Substring(8, comma - 8).Trim();
                    seconds = int.TryParse(secText, out int s) && s > 0 ? s : (int?)null;
                    var t = line.Substring(comma + 1).Trim();
                    title = t.Length == 0 ? null : t;
                }
                continue;
            }

            if (line.StartsWith("#")) continue;

            outList.Add(new M3uEntry(line, title, seconds));
            seconds = null;
            title = null;
        }

        return outList;
    }

    /// <summary>Same format as SaveState in the original; writes each track's Location (a file path on Windows).</summary>
    public static string Write(IReadOnlyList<Track> tracks)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n");
        foreach (var t in tracks)
        {
            long seconds = t.DurationMs.HasValue ? t.DurationMs.Value / 1000 : -1;
            sb.Append("#EXTINF:").Append(seconds).Append(',').Append(t.Title.Replace('\n', ' ')).Append('\n');
            sb.Append(SanitizeLocation(t.Location)).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// p10: replaces C0 control characters (newline, carriage return, tab, …) with spaces. Newline
    /// characters are legal in NTFS file names and would corrupt the line-based M3U format; titles
    /// are already newline-flattened above, locations were written raw. Allocates only when needed.
    /// </summary>
    private static string SanitizeLocation(string location)
    {
        StringBuilder? sb = null;
        for (int i = 0; i < location.Length; i++)
        {
            char c = location[i];
            if (c < ' ')
            {
                sb ??= new StringBuilder(location.Length).Append(location, 0, i);
                sb.Append(' ');
            }
            else
            {
                sb?.Append(c);
            }
        }
        return sb?.ToString() ?? location;
    }

    /// <summary>True for non-file, non-content URLs (e.g. http:// radio streams).</summary>
    public static bool IsStream(string location) =>
        location.Contains("://") &&
        !location.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
        !location.StartsWith("content://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Resolves file paths from an M3U list (e.g. "C:\Musikk\Album\01.mp3" from the Windows version) against
/// the files in folders the user has added, by matching as many trailing path segments as possible.
/// Ported from the Android PathIndex; on Windows this maps imported M3U entries to real files.
/// </summary>
public sealed class PathIndex<T>
{
    private readonly Dictionary<string, List<(List<string> Segments, T Item)>> _byName = new();

    public PathIndex(IEnumerable<(List<string> Segments, T Item)> files)
    {
        foreach (var f in files)
        {
            if (f.Segments.Count == 0) continue;
            string key = f.Segments[f.Segments.Count - 1];
            if (!_byName.TryGetValue(key, out var list))
            {
                list = new List<(List<string>, T)>();
                _byName[key] = list;
            }
            list.Add(f);
        }
    }

    public bool IsEmpty => _byName.Count == 0;

    public T? Resolve(string path)
    {
        var segments = Segments(path);
        if (segments.Count == 0) return default;
        if (!_byName.TryGetValue(segments[segments.Count - 1], out var candidates)) return default;

        T? best = default;
        int bestScore = -1;
        foreach (var c in candidates)
        {
            int score = SuffixScore(segments, c.Segments);
            if (score > bestScore) { bestScore = score; best = c.Item; }
        }
        return best;
    }

    /// <summary>Splits a path into lowercase segments, dropping drive letters, "." and "..".</summary>
    public static List<string> Segments(string path)
    {
        string p = path;
        if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring(7);
            try { p = Uri.UnescapeDataString(p); }
            catch (UriFormatException) { /* keep the raw remainder */ }
        }

        var parts = p.Replace('\\', '/')
                     .Split('/')
                     .Where(s => s.Length > 0 && s != "." && s != "..")
                     .Select(s => s.ToLowerInvariant())
                     .ToList();

        if (parts.Count > 0 && System.Text.RegularExpressions.Regex.IsMatch(parts[0], "^[a-z]:$"))
            parts.RemoveAt(0);

        return parts;
    }

    /// <summary>Number of matching trailing segments between two segment lists.</summary>
    public static int SuffixScore(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        int n = 0;
        while (n < a.Count && n < b.Count && a[a.Count - 1 - n] == b[b.Count - 1 - n]) n++;
        return n;
    }
}