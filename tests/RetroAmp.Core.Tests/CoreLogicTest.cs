using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Port of the Android reference's CoreLogicTest.kt (10 tests). These lock the ported playlist/queue/
/// shuffle/repeat/move logic, time+title formatting, M3U round-trip, Windows-playlist parsing and
/// PathIndex suffix resolution — the behavioural core that must match the original player exactly.
/// </summary>
public class CoreLogicTest
{
    private static List<Track> Tracks(int n) =>
        Enumerable.Range(1, n).Select(i => new Track(i, $"content://x/{i}", $"T{i}")).ToList();

    [Fact]
    public void FormatTimeMatchesOriginal()
    {
        Assert.Equal("00:00", TrackInfo.FormatTime(0));
        Assert.Equal("03:07", TrackInfo.FormatTime(187_000));
        Assert.Equal("59:59", TrackInfo.FormatTime(3_599_999));
        Assert.Equal("1:02:03", TrackInfo.FormatTime(3_723_000));
    }

    [Fact]
    public void TitleStripsExtensionOnly()
    {
        Assert.Equal("01 Intro", TrackInfo.TitleFromName("01 Intro.mp3"));
        Assert.Equal("a.b", TrackInfo.TitleFromName("a.b.flac"));
        Assert.Equal("noext", TrackInfo.TitleFromName("noext"));
        Assert.Equal("song", TrackInfo.TitleFromName(@"C:\Music\song.wav"));
    }

    [Fact]
    public void NextPlaysQueueFirstAndSkipsMissingIds()
    {
        var n = PlaylistOps.Next(Tracks(5), new long[] { 99, 4, 2 }, 0, false, false, false, _ => 0);
        var play = Assert.IsType<Play>(n);
        Assert.Equal(3, play.Index);
        Assert.Equal(new long[] { 2 }, play.Queue);
    }

    [Fact]
    public void NextStopsAtEndUnlessRepeatOrManual()
    {
        var t = Tracks(3);
        Assert.IsType<Stop>(PlaylistOps.Next(t, Array.Empty<long>(), 2, false, false, true, _ => 0));

        var repeat = Assert.IsType<Play>(PlaylistOps.Next(t, Array.Empty<long>(), 2, false, true, true, _ => 0));
        Assert.Equal(0, repeat.Index);

        var manual = Assert.IsType<Play>(PlaylistOps.Next(t, Array.Empty<long>(), 2, false, false, false, _ => 0));
        Assert.Equal(0, manual.Index);

        Assert.IsType<None>(PlaylistOps.Next(new List<Track>(), Array.Empty<long>(), -1, false, false, true, _ => 0));
    }

    [Fact]
    public void ShuffleNeverRepeatsCurrent()
    {
        var seq = new Queue<int>(new[] { 1, 1, 1, 4 });
        var n = PlaylistOps.Next(Tracks(5), Array.Empty<long>(), 1, true, false, true, _ => seq.Dequeue());
        var play = Assert.IsType<Play>(n);
        Assert.Equal(4, play.Index);
    }

    [Fact]
    public void PreviousWrapsAround()
    {
        Assert.Equal(4, PlaylistOps.PreviousIndex(5, 0));
        Assert.Equal(4, PlaylistOps.PreviousIndex(5, -1));
        Assert.Equal(1, PlaylistOps.PreviousIndex(5, 2));
    }

    [Fact]
    public void MoveMatchesOriginalMoveTracks()
    {
        var list = new[] { "a", "b", "c", "d", "e" };

        // Alt+Down on "b" and "c": MoveTracks(sel, max + 2)
        var m1 = PlaylistOps.Move(list, new[] { 1, 2 }, 4);
        Assert.Equal(new[] { "a", "d", "b", "c", "e" }, m1.Items);
        Assert.Equal(2, m1.FirstIndex);

        // Alt+Up on "d": MoveTracks(sel, min - 1)
        var m2 = PlaylistOps.Move(list, new[] { 3 }, 2);
        Assert.Equal(new[] { "a", "b", "d", "c", "e" }, m2.Items);
        Assert.Equal(2, m2.FirstIndex);

        // Drop after the last element
        var m3 = PlaylistOps.Move(list, new[] { 0 }, 5);
        Assert.Equal(new[] { "b", "c", "d", "e", "a" }, m3.Items);

        Assert.Equal(-1, PlaylistOps.Move(list, new[] { 9 }, 0).FirstIndex);
    }

    [Fact]
    public void M3uRoundTrip()
    {
        var t = new List<Track>
        {
            new Track(1, "content://a/1", "Første", 187_000),
            new Track(2, "content://a/2", "Andre", null),
        };
        var parsed = M3u.Parse(M3u.Write(t));
        Assert.Equal(
            new[] { new M3uEntry("content://a/1", "Første", 187), new M3uEntry("content://a/2", "Andre", null) },
            parsed);
    }

    [Fact]
    public void M3uParsesWindowsPlaylist()
    {
        var text = "\uFEFF#EXTM3U\r\n#EXTINF:215,Artist - Song\r\nC:\\Musikk\\Album\\01 Song.mp3\r\n\r\nrelative\\02.flac\r\nhttp://radio/stream\r\n";
        var e = M3u.Parse(text);
        Assert.Equal(3, e.Count);
        Assert.Equal(new M3uEntry(@"C:\Musikk\Album\01 Song.mp3", "Artist - Song", 215), e[0]);
        Assert.Null(e[1].Seconds);
        Assert.True(M3u.IsStream(e[2].Location));
    }

    [Fact]
    public void PathIndexPrefersLongestSuffix()
    {
        var index = new PathIndex<string>(new[]
        {
            (new List<string> { "musikk", "a", "01.mp3" }, "A"),
            (new List<string> { "musikk", "b", "01.mp3" }, "B"),
            (new List<string> { "musikk", "b", "02.mp3" }, "B2"),
        });

        Assert.Equal("B", index.Resolve(@"C:\Users\x\Musikk\B\01.mp3"));
        Assert.Equal("A", index.Resolve("a/01.mp3"));
        Assert.Equal("B2", index.Resolve("file:///storage/Musikk/b/02.mp3"));
        Assert.Null(index.Resolve(@"C:\annet\03.mp3"));
    }
}