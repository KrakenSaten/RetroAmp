namespace RetroAmp.Core;

/// <summary>
/// MilkDrop preset pool (WP D): the bundled RetroAmp presets plus user-imported ones from the
/// app's preset directory (%LOCALAPPDATA%\RetroAmp\presets). Pure file/index logic — no GL,
/// unit-testable. Preset bytes load eagerly (files are small); the engine consumes them via
/// projectm_load_preset_data so no filesystem-encoding issues can occur at render time.
/// </summary>
public sealed class MilkDropPresetPool
{
    /// <summary>User preset directory name under %LOCALAPPDATA%\RetroAmp.</summary>
    public const string UserDirectoryFolder = "presets";

    /// <summary>One preset: display name (file name without extension), source path and bytes.</summary>
    public sealed record Preset(string Name, string FilePath, byte[] Data);

    private readonly List<Preset> _presets;

    private MilkDropPresetPool(List<Preset> presets) => _presets = presets;

    public IReadOnlyList<Preset> Presets => _presets;
    public int Count => _presets.Count;

    /// <summary>Bundled preset directory shipped with the app (content-copied next to the exe).</summary>
    public static string BundledDirectory { get; } = Path.Combine(
        AppContext.BaseDirectory, "Assets", "milkdrop");

    /// <summary>User preset directory under %LOCALAPPDATA% (created on first import).</summary>
    public static string UserPresetDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RetroAmp", UserDirectoryFolder);

    /// <summary>Scan a directory for *.milk (case-insensitive), ordered by name. A missing or
    /// unreadable directory yields nothing — the pool never fails because of the filesystem.</summary>
    public static IEnumerable<Preset> ScanDirectory(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.milk", SearchOption.TopDirectoryOnly)
                              .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }
        foreach (var file in files)
        {
            byte[] data;
            try { data = File.ReadAllBytes(file); }
            catch (IOException) { continue; } // unreadable file: skip, never fail the pool
            yield return new Preset(Path.GetFileNameWithoutExtension(file), file, data);
        }
    }

    /// <summary>Bundled presets first, then user imports. A user import whose name matches a
    /// bundled preset replaces it (the user's version wins).</summary>
    public static MilkDropPresetPool Load(string bundledDirectory, string userDirectory)
    {
        var list = new List<Preset>(ScanDirectory(bundledDirectory));
        foreach (var p in ScanDirectory(userDirectory))
        {
            int existing = list.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) list[existing] = p;
            else list.Add(p);
        }
        return new MilkDropPresetPool(list);
    }

    /// <summary>Wrap-around access; null for an empty pool.</summary>
    public Preset? At(int index) =>
        Count == 0 ? null : _presets[((index % Count) + Count) % Count];

    /// <summary>Copy an external .milk file into the user preset directory and rescan. Returns
    /// the new pool and the imported preset's index, or null when the file was not accepted
    /// (missing, wrong extension, IO/permission failure). The source file is never modified.</summary>
    public static (MilkDropPresetPool Pool, int? Index)? ImportFile(string sourcePath, string bundledDirectory, string userDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath) ||
                !sourcePath.EndsWith(".milk", StringComparison.OrdinalIgnoreCase))
                return null;
            Directory.CreateDirectory(userDirectory);
            string target = Path.Combine(userDirectory, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, target, overwrite: true);
            var pool = Load(bundledDirectory, userDirectory);
            for (int i = 0; i < pool.Count; i++)
            {
                if (string.Equals(pool.Presets[i].FilePath, target, StringComparison.OrdinalIgnoreCase))
                    return (pool, i);
            }
            return (pool, null);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Copy every *.milk file of a directory into the user preset directory and rescan.
    /// Returns the new pool and the imported presets' indices (sorted by file name), or null when
    /// nothing was accepted (missing directory, no *.milk files, IO/permission failure). Source
    /// files are never modified.</summary>
    public static (MilkDropPresetPool Pool, IReadOnlyList<int> Indices)? ImportDirectory(
        string sourceDirectory, string bundledDirectory, string userDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
                return null;
            string[] files;
            try
            {
                files = Directory.EnumerateFiles(sourceDirectory, "*.milk", SearchOption.TopDirectoryOnly)
                                 .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                                 .ToArray();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            if (files.Length == 0) return null;

            Directory.CreateDirectory(userDirectory);
            var targets = new List<string>(files.Length);
            foreach (string file in files)
            {
                string target = Path.Combine(userDirectory, Path.GetFileName(file));
                File.Copy(file, target, overwrite: true);
                targets.Add(target);
            }
            var pool = Load(bundledDirectory, userDirectory);
            var indices = new List<int>(targets.Count);
            foreach (string target in targets)
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    if (string.Equals(pool.Presets[i].FilePath, target, StringComparison.OrdinalIgnoreCase))
                    {
                        indices.Add(i);
                        break;
                    }
                }
            }
            return (pool, indices);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}