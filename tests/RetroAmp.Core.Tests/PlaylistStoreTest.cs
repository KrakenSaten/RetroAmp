using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the ported PlaylistStore (Android data/PlaylistStore.kt): atomic playlist + settings
/// persistence, corrupt-file resilience and value clamping.
/// </summary>
public class PlaylistStoreTest : IDisposable
{
    private readonly string _dir;

    public PlaylistStoreTest()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroamp-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void PlaylistRoundTripsWithUtf8AndNoBomLeftBehind()
    {
        var store = new PlaylistStore(_dir);
        var tracks = new List<Track>
        {
            new Track(1, @"C:\Musikk\01 Første.mp3", "Første", 187_000),
            new Track(2, @"C:\Musikk\02 Andre.flac", "Andre", null),
        };
        store.SavePlaylist(M3u.Write(tracks));

        var entries = store.LoadEntries();
        Assert.Equal(2, entries.Count);
        Assert.Equal(@"C:\Musikk\01 Første.mp3", entries[0].Location);
        Assert.Equal("Første", entries[0].Title);
        Assert.Equal(187, entries[0].Seconds);
        Assert.Null(entries[1].Seconds);

        // The atomic write must not leave the temp file behind.
        Assert.False(File.Exists(store.PlaylistPath + ".tmp"));
    }

    [Fact]
    public void CorruptPlaylistYieldsEmptyList()
    {
        var store = new PlaylistStore(_dir);
        Directory.CreateDirectory(store.Root);
        File.WriteAllBytes(store.PlaylistPath, new byte[] { 0xFF, 0xFE, 0x00, 0x01, 0x02 });
        // Invalid UTF-8 falls back to Windows-1252, so parsing still succeeds but finds no entries
        // only if the bytes are garbage; force a truly unreadable case with a directory instead.
        File.Delete(store.PlaylistPath);
        Directory.CreateDirectory(store.PlaylistPath); // a directory where a file should be
        Assert.Empty(store.LoadEntries());
    }

    [Fact]
    public void SettingsRoundTripAndClamp()
    {
        var store = new PlaylistStore(_dir);
        store.SaveSettings(new Settings
        {
            Volume = 0.65f,
            Shuffle = true,
            Repeat = true,
            Remaining = true,
            Current = 3,
            VisMode = 2,
            VisPreset = 1,
            VisAuto = false,
            Folders = new[] { @"C:\Musikk" },
        });

        var s = store.LoadSettings();
        Assert.Equal(0.65f, s.Volume, 3);
        Assert.True(s.Shuffle);
        Assert.True(s.Repeat);
        Assert.True(s.Remaining);
        Assert.Equal(3, s.Current);
        Assert.Equal(2, s.VisMode);
        Assert.Equal(1, s.VisPreset);
        Assert.False(s.VisAuto);
        Assert.Equal(new[] { @"C:\Musikk" }, s.Folders);
    }

    [Fact]
    public void OutOfRangeSettingsAreClamped()
    {
        var store = new PlaylistStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.SettingsPath,
            """{"Volume": 5, "Current": -9, "VisMode": 99, "VisPreset": -3}""");

        var s = store.LoadSettings();
        Assert.Equal(1f, s.Volume);
        Assert.Equal(-1, s.Current);
        Assert.Equal(Settings.VisModeCount - 1, s.VisMode);
        Assert.Equal(0, s.VisPreset);
        Assert.Empty(s.Folders);
    }

    [Fact]
    public void GarbageSettingsFileFallsBackToDefaults()
    {
        var store = new PlaylistStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.SettingsPath, "{ not json");
        var s = store.LoadSettings();
        Assert.Equal(0.8f, s.Volume);
        Assert.False(s.Shuffle);
        Assert.Equal(-1, s.Current);
    }

    [Fact]
    public void VisModeCountMatchesModeLabels()
    {
        // The persisted VisMode index space and the display labels must stay in sync —
        // VisualizationRegistry (App layer) is built in the same order.
        Assert.Equal(Strings.VisModes.Length, Settings.VisModeCount);
        Assert.Equal(9, Settings.VisModeCount); // 3 classics + AURORA (WP B) + MILKDROP (WP D) + CRYSTAL NEXUS (WP F) + LIQUID CHROMIUM + EVENT HORIZON + INFINITE ARCHITECTURE (WP G)
        // Modes are appended last so every previously persisted VisMode keeps its meaning.
        Assert.Equal("MILKDROP", Strings.VisModes[Settings.VisModeMilkDrop]);
        Assert.Equal("CRYSTAL NEXUS", Strings.VisModes[Settings.VisModeCrystalNexus]);
        Assert.Equal("LIQUID CHROMIUM", Strings.VisModes[Settings.VisModeLiquidChromium]);
        Assert.Equal("EVENT HORIZON", Strings.VisModes[Settings.VisModeEventHorizon]);
        Assert.Equal("INFINITE ARCHITECTURE", Strings.VisModes[Settings.VisModeInfiniteArchitecture]);
        Assert.Equal(Settings.VisModeInfiniteArchitecture, Strings.VisModes.Length - 1);
        Assert.True(Settings.VisModeMilkDrop < Settings.VisModeCrystalNexus);
        Assert.True(Settings.VisModeCrystalNexus < Settings.VisModeLiquidChromium);
        Assert.True(Settings.VisModeLiquidChromium < Settings.VisModeEventHorizon);
        Assert.True(Settings.VisModeEventHorizon < Settings.VisModeInfiniteArchitecture);
    }

    [Fact]
    public void IsPresetModeCoversPresetAndVariantModes()
    {
        // [ / ] / R + AUTO + persisted selection apply to the preset/variant-carrying modes.
        Assert.True(Settings.IsPresetMode(Settings.VisModeMilkDrop));
        Assert.True(Settings.IsPresetMode(Settings.VisModeCrystalNexus));
        Assert.True(Settings.IsPresetMode(Settings.VisModeLiquidChromium));
        Assert.True(Settings.IsPresetMode(Settings.VisModeEventHorizon));
        Assert.True(Settings.IsPresetMode(Settings.VisModeInfiniteArchitecture));
        Assert.False(Settings.IsPresetMode(0)); // spectrum
        Assert.False(Settings.IsPresetMode(3)); // aurora
        Assert.False(Settings.IsPresetMode(-1));
    }
}
