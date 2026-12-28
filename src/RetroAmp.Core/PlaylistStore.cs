using System.Text;
using System.Text.Json;

namespace RetroAmp.Core;

/// <summary>
/// Player settings, ported from PlaylistStore.Settings in the Android reference.
/// <see cref="VisMode"/> indexes the visualisation modes; the authoritative ordered list is
/// <see cref="Strings.VisModes"/> (kept in sync with VisualizationRegistry — a test asserts it).
/// New modes are always appended last (see the VisMode* constants below), so every previously
/// persisted VisMode value keeps its meaning.
/// </summary>
public sealed record Settings
{
    public float Volume { get; init; } = 0.8f;
    public bool Shuffle { get; init; }
    public bool Repeat { get; init; }
    public bool Remaining { get; init; }
    public int Current { get; init; } = -1;
    public int VisMode { get; init; }
    public int VisPreset { get; init; }
    public bool VisAuto { get; init; } = true;

    /// <summary>
    /// Folder roots the user has added (+ MAPPE). Persisted so imported M3U lists with relative
    /// paths keep resolving after a restart — the Windows equivalent of the SAF tree permissions
    /// the Android original keeps.
    /// </summary>
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();

    public static int VisModeCount => 9;

    /// <summary>Index of the MilkDrop Heritage mode. Appended last (at WP D) so every previously
    /// persisted VisMode keeps its meaning (registry order == Strings.VisModes order; a test
    /// asserts it).</summary>
    public const int VisModeMilkDrop = 4;

    /// <summary>Index of the Crystal Nexus mode (WP F, flagship original). Appended last so every
    /// previously persisted VisMode keeps its meaning.</summary>
    public const int VisModeCrystalNexus = 5;

    /// <summary>Index of the Liquid Chromium mode (WP G). Appended last so every previously
    /// persisted VisMode keeps its meaning.</summary>
    public const int VisModeLiquidChromium = 6;

    /// <summary>WP G: Event Horizon — appended last (index 7); every persisted VisMode below
    /// keeps its meaning.</summary>
    public const int VisModeEventHorizon = 7;

    /// <summary>WP G: Infinite Architecture — appended last (index 8); every persisted VisMode
    /// below keeps its meaning.</summary>
    public const int VisModeInfiniteArchitecture = 8;

    /// <summary>True for the visualization modes that carry a preset/variant pool — MilkDrop
    /// Heritage presets, Crystal Nexus built-in variants and the WP G originals' variant looks.
    /// These are the modes that respond to the [ / ] / R keys, the deck arrows and the AUTO
    /// toggle, and that persist a selection.</summary>
    public static bool IsPresetMode(int visMode) =>
        visMode == VisModeMilkDrop || visMode == VisModeCrystalNexus || visMode == VisModeLiquidChromium
        || visMode == VisModeEventHorizon || visMode == VisModeInfiniteArchitecture;

    /// <summary>Clamps everything into range, like the Android loadSettings does.</summary>
    public Settings Clamped() => new()
    {
        Volume = Math.Clamp(Volume, 0f, 1f),
        Shuffle = Shuffle,
        Repeat = Repeat,
        Remaining = Remaining,
        Current = Current < -1 ? -1 : Current,
        VisMode = Math.Clamp(VisMode, 0, VisModeCount - 1),
        VisPreset = Math.Max(0, VisPreset),
        VisAuto = VisAuto,
        Folders = Folders,
    };
}

/// <summary>
/// Playlist + settings persistence (LoadState/SaveState in the original). The playlist is stored as
/// playlist.m3u and the settings as settings.json in a per-user folder — the Windows equivalent of
/// the app's private storage on Android. Writes are atomic (temp file + move), like Android's AtomicFile.
/// </summary>
public sealed class PlaylistStore
{
    private readonly string _dir;

    public PlaylistStore(string? directory = null)
    {
        _dir = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RetroAmp");
    }

    public string Root => _dir;
    public string PlaylistPath => Path.Combine(_dir, "playlist.m3u");
    public string SettingsPath => Path.Combine(_dir, "settings.json");

    /// <summary>Parsed playlist entries; an unreadable or corrupt file yields an empty list.</summary>
    public IReadOnlyList<M3uEntry> LoadEntries()
    {
        try
        {
            return M3u.Parse(MediaLibrary.DecodeBytes(File.ReadAllBytes(PlaylistPath)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<M3uEntry>();
        }
    }

    public void SavePlaylist(string text)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            AtomicWrite(PlaylistPath, new UTF8Encoding(false).GetBytes(text));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Never crash the player over a failed save; the next save will retry. p14: widened
            // beyond IOException so a locked-down profile (UnauthorizedAccessException) cannot
            // crash the exit path.
        }
    }

    public Settings LoadSettings()
    {
        try
        {
            var s = JsonSerializer.Deserialize<JsonSettings>(File.ReadAllBytes(SettingsPath));
            if (s == null) return new Settings();
            return new Settings
            {
                Volume = s.Volume ?? 0.8f,
                Shuffle = s.Shuffle ?? false,
                Repeat = s.Repeat ?? false,
                Remaining = s.Remaining ?? false,
                Current = s.Current ?? -1,
                VisMode = s.VisMode ?? 0,
                VisPreset = s.VisPreset ?? 0,
                VisAuto = s.VisAuto ?? true,
                Folders = s.Folders ?? (IReadOnlyList<string>)Array.Empty<string>(),
            }.Clamped();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Settings();
        }
    }

    public void SaveSettings(Settings s)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            var json = JsonSerializer.SerializeToUtf8Bytes(new JsonSettings
            {
                Volume = s.Volume,
                Shuffle = s.Shuffle,
                Repeat = s.Repeat,
                Remaining = s.Remaining,
                Current = s.Current,
                VisMode = s.VisMode,
                VisPreset = s.VisPreset,
                VisAuto = s.VisAuto,
                Folders = s.Folders.ToList(),
            }, JsonOptions);
            AtomicWrite(SettingsPath, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // p14: widened beyond IOException (see SavePlaylist).
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Write via a temp file in the same folder, then move over the target (AtomicFile equivalent).</summary>
    private static void AtomicWrite(string path, byte[] bytes)
    {
        string tmp = path + ".tmp";
        // p14: flush to disk before the rename. File.WriteAllBytes leaves the data in the OS cache;
        // a power loss between write and rename can leave a truncated/zero-length target that
        // LoadState then discards as corrupt (graceful, but the playlist/settings are lost).
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private sealed class JsonSettings
    {
        public float? Volume { get; set; }
        public bool? Shuffle { get; set; }
        public bool? Repeat { get; set; }
        public bool? Remaining { get; set; }
        public int? Current { get; set; }
        public int? VisMode { get; set; }
        public int? VisPreset { get; set; }
        public bool? VisAuto { get; set; }
        public List<string>? Folders { get; set; }
    }
}
