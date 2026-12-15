using System.Text;
using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the ported MediaLibrary (Android data/MediaLibrary.kt): recursive folder scan order,
/// file/M3U resolution and the Windows-1252 fallback. Uses real temp directories.
/// </summary>
public class MediaLibraryTest : IDisposable
{
    private readonly string _root;

    public MediaLibraryTest()
    {
        _root = Path.Combine(Path.GetTempPath(), "retroamp-lib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string WriteFile(string relative, string content = "x")
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void ScanTreeSortsLikeAddFolder()
    {
        WriteFile(@"b\Z.mp3");
        WriteFile(@"a\one.mp3");
        WriteFile(@"top.mp3");
        WriteFile(@"notes.txt");           // not audio
        WriteFile(@"list.m3u", "#EXTM3U"); // playlist, not audio
        WriteFile(@"a\sub\deep.flac");
        WriteFile(@"b\y.WAV");             // case-insensitive extension match

        var found = new MediaLibrary().ScanTree(_root);

        // Files of each level first (case-insensitive by name), then subfolders in order.
        Assert.Equal(
            new[] { "top.mp3", @"a\one.mp3", @"a\sub\deep.flac", @"b\y.WAV", @"b\Z.mp3" },
            found.Select(f => Path.GetRelativePath(_root, f.Path)).ToArray());
        Assert.All(found, f => Assert.False(string.IsNullOrEmpty(f.Title)));
        Assert.Equal("one", found.First(f => f.Path.EndsWith("one.mp3")).Title);
    }

    [Fact]
    public void ResolveFilesSeparatesAudioPlaylistsAndFolders()
    {
        string audio = WriteFile(@"music\song.mp3");
        string m3u = WriteFile(@"music\list.m3u", "#EXTM3U\n" + audio + "\n");
        string folder = Path.Combine(_root, "music");

        var resolved = new MediaLibrary().ResolveFiles(new[] { audio, m3u, folder }, Array.Empty<string>());

        Assert.Equal(1, resolved.SkippedFolders);
        Assert.Equal(0, resolved.Unresolved);
        // The M3U points at an existing absolute path, so it resolves directly.
        Assert.Equal(2, resolved.Tracks.Count);
        Assert.Contains(resolved.Tracks, t => t.Path == audio);
        Assert.Equal(0, new MediaLibrary().ResolveFiles(Array.Empty<string>(), Array.Empty<string>()).Tracks.Count);
    }

    [Fact]
    public void ImportM3uResolvesRelativeToKnownFolders()
    {
        // M3U with a relative entry that only resolves through the folder index (like the SAF import).
        WriteFile(@"Album\01 Intro.mp3");
        string m3u = WriteFile(@"playlist.m3u", "#EXTM3U\r\n#EXTINF:215,Intro\r\nAlbum\\01 Intro.mp3\r\nhttp://radio/stream\r\n");

        PathIndex<FoundFile> index = null;
        var imported = new MediaLibrary().ImportM3u(m3u, new[] { _root }, ref index);

        Assert.Equal(1, imported.Tracks.Count);
        Assert.Equal("01 Intro", Path.GetFileNameWithoutExtension(imported.Tracks[0].Path));
        Assert.Equal(0, imported.Unresolved); // the http stream is skipped, not unresolved
    }

    [Fact]
    public void ImportM3uCountsUnresolvedAndSkipsStreams()
    {
        string m3u = WriteFile("playlist.m3u",
            "#EXTM3U\n" + Path.Combine(_root, "missing.mp3") + "\n" +
            "http://stream/x.mp3\n" +
            "content://somewhere/1\n");

        PathIndex<FoundFile> index = null;
        var imported = new MediaLibrary().ImportM3u(m3u, Array.Empty<string>(), ref index);

        Assert.Empty(imported.Tracks);
        Assert.Equal(2, imported.Unresolved); // missing file + content:// entry; stream skipped
    }

    [Fact]
    public void DecodeFallsBackToWindows1252()
    {
        // "ÆØÅ" in Windows-1252 (invalid UTF-8) plus a valid UTF-8 string.
        byte[] cp1252 = { 0xC6, 0xD8, 0xC5, 0x20, 0x74 };
        Assert.Equal("ÆØÅ t", MediaLibrary.DecodeBytes(cp1252));

        byte[] utf8 = Encoding.UTF8.GetBytes("ÆØÅ t");
        Assert.Equal("ÆØÅ t", MediaLibrary.DecodeBytes(utf8));
    }

    [Fact]
    public void NormalizePathsHandlesSlashesAndFileUrls()
    {
        string native = Path.Combine("C:", "Musikk", "a.mp3");
        Assert.Equal(native, MediaLibrary.NormalizePath(@"C:\Musikk\a.mp3"));
        Assert.Equal(native, MediaLibrary.NormalizePath("C:/Musikk/a.mp3"));
        Assert.Equal(native, MediaLibrary.NormalizePath("file:///C:/Musikk/a.mp3"));
    }
}
