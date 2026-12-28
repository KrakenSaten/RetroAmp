using System.Text;

namespace RetroAmp.Core;

/// <summary>A music file found by a scan or resolved from an M3U list.</summary>
/// <param name="Path">Filesystem path (the Windows equivalent of the Android SAF URI).</param>
/// <param name="Title">Display title (file name without extension).</param>
public sealed record FoundFile(string Path, string Title);

/// <summary>
/// Access to the music files on disk: recursive folder scan, file resolution and M3U import.
/// Ported from the Android reference (data/MediaLibrary.kt), replacing SAF with plain filesystem access.
/// All methods do I/O and should be called off the UI thread.
/// </summary>
public sealed class MediaLibrary
{
    public sealed record Resolved(IReadOnlyList<FoundFile> Tracks, int SkippedFolders, int Unresolved);
    public sealed record Imported(IReadOnlyList<FoundFile> Tracks, int Unresolved);

    private const int MaxDepth = 32;

    /// <summary>
    /// All audio files in a folder and its subfolders, sorted like AddFolder in the original:
    /// files of each level first (case-insensitive by name), then each subfolder in turn.
    /// </summary>
    public IReadOnlyList<FoundFile> ScanTree(string root)
    {
        var outList = new List<FoundFile>();
        if (!Directory.Exists(root)) return outList;
        Walk(root, outList, 0);
        return outList;
    }

    private static void Walk(string dir, List<FoundFile> outList, int depth)
    {
        if (depth > MaxDepth) return;

        var files = new List<(string Name, string Path)>();
        var dirs = new List<(string Name, string Path)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(f);
                if (AudioFormats.IsAudio(name)) files.Add((name, f));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Missing access or a failing provider; skip the folder like the original does.
        }
        try
        {
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                // m8: skip reparse points (symlinks/junctions) — a cyclic junction or a link back
                // into the scanned tree would otherwise be followed up to MaxDepth, multiplying the
                // directory count (combinatorial blow-up) and duplicating tracks.
                try
                {
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
                string? name = null;
                try { name = Path.GetFileName(d.TrimEnd(Path.DirectorySeparatorChar)); } catch { }
                if (!string.IsNullOrEmpty(name)) dirs.Add((name!, d));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
        }

        foreach (var f in files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            outList.Add(new FoundFile(f.Path, TrackInfo.TitleFromName(f.Name)));
        foreach (var d in dirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            Walk(d.Path, outList, depth + 1);
    }

    /// <summary>
    /// Selected files or M3U lists (the file dialog, another app, or dropped into the window):
    /// audio files are added directly, M3U lists are imported, folders are counted as skipped
    /// (use + MAPPE for folders, like the original).
    /// </summary>
    public Resolved ResolveFiles(IReadOnlyList<string> paths, IReadOnlyList<string> knownFolders)
    {
        var tracks = new List<FoundFile>();
        int folders = 0;
        int unresolved = 0;
        PathIndex<FoundFile>? index = null;

        foreach (string path in paths)
        {
            if (Directory.Exists(path)) { folders++; continue; }
            string name;
            try { name = Path.GetFileName(path); }
            catch (ArgumentException) { continue; } // invalid path characters

            if (AudioFormats.IsPlaylist(name))
            {
                var result = ImportM3u(path, knownFolders, ref index);
                tracks.AddRange(result.Tracks);
                unresolved += result.Unresolved;
            }
            else if (AudioFormats.IsAudio(name))
            {
                // p19: defensive existence check — the directory branch above verifies
                // Directory.Exists; callers currently pre-filter with File.Exists, but a phantom
                // entry would otherwise linger until restart (LoadState drops missing files).
                if (FileExists(path))
                    tracks.Add(new FoundFile(path, TrackInfo.TitleFromName(name)));
            }
        }
        return new Resolved(tracks, folders, unresolved);
    }

    /// <summary>
    /// Reads an M3U list. File-system entries are used directly when they exist; otherwise they are
    /// looked up among the files in the folders the user has added (PathIndex suffix matching, as the
    /// Android import does for SAF-granted trees). Streams (http) are skipped, like in the original.
    /// </summary>
    public Imported ImportM3u(string path, IReadOnlyList<string> knownFolders, ref PathIndex<FoundFile>? index)
    {
        string text;
        try
        {
            text = DecodeBytes(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException)
        {
            return new Imported(Array.Empty<FoundFile>(), 0);
        }

        var tracks = new List<FoundFile>();
        int unresolved = 0;
        foreach (var entry in M3u.Parse(text))
        {
            string loc = entry.Location;
            if (loc.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                // Android SAF URIs cannot be played on Windows; treat as unresolved.
                unresolved++;
            }
            else if (M3u.IsStream(loc))
            {
                // Streams are skipped, like in the original.
            }
            else
            {
                string candidate = NormalizePath(loc);
                if (!FileExists(candidate) && !Path.IsPathRooted(candidate))
                {
                    // m6: externally-created M3Us often carry relative entries; resolve them against
                    // the playlist's own directory before the PathIndex suffix-match fallback.
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        string relative = Path.Combine(dir, candidate);
                        if (FileExists(relative)) candidate = relative;
                    }
                }
                if (FileExists(candidate))
                {
                    tracks.Add(new FoundFile(candidate, entry.Title ?? TrackInfo.TitleFromName(candidate)));
                }
                else
                {
                    index ??= BuildIndex(knownFolders);
                    var found = index.Resolve(candidate);
                    if (found != null) tracks.Add(found);
                    else unresolved++;
                }
            }
        }
        return new Imported(tracks, unresolved);
    }

    private static PathIndex<FoundFile> BuildIndex(IReadOnlyList<string> knownFolders)
    {
        var lib = new MediaLibrary();
        var files = new List<(List<string> Segments, FoundFile Item)>();
        foreach (string folder in knownFolders)
        {
            foreach (var f in lib.ScanTree(folder))
                files.Add((PathIndex<FoundFile>.Segments(f.Path), f));
        }
        return new PathIndex<FoundFile>(files);
    }

    private static bool FileExists(string path)
    {
        try { return File.Exists(path); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// M3U entries from the original Windows player may use backslashes, forward slashes or file:// URLs;
    /// normalise to a native path so File.Exists and PathIndex see the same shape.
    /// </summary>
    public static string NormalizePath(string location)
    {
        string p = location;
        if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring(7);
            try { p = Uri.UnescapeDataString(p); }
            catch (UriFormatException) { /* keep the raw remainder */ }
            if (p.Length > 0 && p[0] == '/') p = p.Substring(1); // file:///C:/... -> C:/...
        }
        return p.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// Projects a StorageProvider path (a file:// <see cref="Uri"/>) to a local filesystem path.
    /// Note: <see cref="Uri.IsFile"/> is a <em>scheme</em> check — it is true for every file:// URI,
    /// folders included — so it must not be used to tell files from folders. Picker results are
    /// therefore accepted unconditionally and only the local path is extracted.
    /// </summary>
    public static string? ProjectStoragePath(Uri? uri)
    {
        return uri is { } p ? (p.IsFile ? p.LocalPath : p.ToString()) : null;
    }

    /// <summary>UTF-8 when valid, else Windows-1252 (common for older .m3u files from Windows).</summary>
    public static string DecodeBytes(byte[] bytes)
    {
        try
        {
            var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return decoder.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Decode1252(bytes);
        }
    }

    // Windows-1252 differs from ISO-8859-1 only in the 0x80..0x9F range; hand-rolling it avoids
    // the System.Text.Encoding.CodePages package dependency.
    private static readonly char[] _cp1252High =
    {
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178',
    };

    private static string Decode1252(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        foreach (byte b in bytes)
            sb.Append(b < 0x80 ? (char)b : b < 0xA0 ? _cp1252High[b - 0x80] : (char)b);
        return sb.ToString();
    }
}
