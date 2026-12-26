using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the MilkDrop preset pool (WP D): directory scanning, bundled/user ordering,
/// user-overrides-bundled replacement, wrap-around access and file import semantics.
/// Pure file/index logic — the GL engine itself is verified by runtime smoke + pixel forensics.
/// </summary>
public class MilkDropPresetPoolTest : IDisposable
{
    private readonly string _root;
    private readonly string _bundled;
    private readonly string _user;

    public MilkDropPresetPoolTest()
    {
        _root = Path.Combine(Path.GetTempPath(), "retroamp-milk-" + Guid.NewGuid().ToString("N"));
        _bundled = Path.Combine(_root, "bundled");
        _user = Path.Combine(_root, "user");
        Directory.CreateDirectory(_bundled);
        Directory.CreateDirectory(_user);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static void WriteMilk(string dir, string name, string content) =>
        File.WriteAllText(Path.Combine(dir, name), content);

    [Fact]
    public void ScansSortedAndSkipsMissingDirectories()
    {
        WriteMilk(_bundled, "b.milk", "B");
        WriteMilk(_bundled, "a.milk", "A");
        WriteMilk(_bundled, "ignored.txt", "X");

        var pool = MilkDropPresetPool.Load(_bundled, Path.Combine(_root, "does-not-exist"));
        Assert.Equal(2, pool.Count);
        Assert.Equal("a", pool.Presets[0].Name);
        Assert.Equal("b", pool.Presets[1].Name);
        Assert.Equal("A", pool.Presets[0].Data is { } d ? System.Text.Encoding.UTF8.GetString(d) : "");
    }

    [Fact]
    public void EmptyDirectoriesYieldEmptyPool()
    {
        var pool = MilkDropPresetPool.Load(Path.Combine(_root, "no1"), Path.Combine(_root, "no2"));
        Assert.Equal(0, pool.Count);
        Assert.Null(pool.At(0));
    }

    [Fact]
    public void UserImportWithSameNameReplacesBundled()
    {
        WriteMilk(_bundled, "Solnedgang.milk", "bundled-bytes");
        WriteMilk(_user, "Solnedgang.milk", "user-bytes");

        var pool = MilkDropPresetPool.Load(_bundled, _user);
        Assert.Equal(1, pool.Count);
        Assert.Equal("user-bytes", System.Text.Encoding.UTF8.GetString(pool.Presets[0].Data));
    }

    [Fact]
    public void AtWrapsInBothDirections()
    {
        // Names sort alphabetically: a < b < c (the pool orders by file name, not insertion).
        WriteMilk(_bundled, "c.milk", "3");
        WriteMilk(_bundled, "a.milk", "1");
        WriteMilk(_bundled, "b.milk", "2");

        var pool = MilkDropPresetPool.Load(_bundled, _user);
        Assert.Equal("a", pool.At(0)!.Name);
        Assert.Equal("c", pool.At(-1)!.Name);  // wraps to the last
        Assert.Equal("a", pool.At(3)!.Name);   // wraps to the first
        Assert.Equal("b", pool.At(7)!.Name);   // 7 % 3 == 1
    }

    [Fact]
    public void ImportFileCopiesWithoutTouchingTheSource()
    {
        string source = Path.Combine(_root, "import-me.milk");
        File.WriteAllText(source, "imported");

        var result = MilkDropPresetPool.ImportFile(source, _bundled, _user);
        Assert.NotNull(result);
        var (pool, index) = result!.Value;
        Assert.Equal(0, index);
        Assert.Equal("import-me", pool.Presets[index!.Value].Name);
        Assert.Equal("imported", System.Text.Encoding.UTF8.GetString(pool.Presets[index.Value].Data));
        Assert.True(File.Exists(source)); // the source file is never modified or moved
        Assert.Equal("imported", File.ReadAllText(Path.Combine(_user, "import-me.milk")));
    }

    [Fact]
    public void ImportRejectsNonMilkAndMissingFiles()
    {
        string txt = Path.Combine(_root, "notes.txt");
        File.WriteAllText(txt, "not a preset");
        Assert.Null(MilkDropPresetPool.ImportFile(txt, _bundled, _user));
        Assert.Null(MilkDropPresetPool.ImportFile(Path.Combine(_root, "ghost.milk"), _bundled, _user));
        Assert.Null(MilkDropPresetPool.ImportFile("", _bundled, _user));
    }

    [Fact]
    public void UnreadableFilesAreSkippedNotFatal()
    {
        WriteMilk(_bundled, "good.milk", "G");
        // A directory named like a preset file: EnumerateFiles matches it, ReadAllBytes fails.
        Directory.CreateDirectory(Path.Combine(_bundled, "bad.milk"));

        var pool = MilkDropPresetPool.Load(_bundled, _user);
        Assert.Equal(1, pool.Count);
        Assert.Equal("good", pool.Presets[0].Name);
    }

    [Fact]
    public void ImportDirectoryCopiesAllMilkAndReturnsIndices()
    {
        string source = Path.Combine(_root, "source-folder");
        Directory.CreateDirectory(source);
        WriteMilk(source, "b.milk", "B");
        WriteMilk(source, "a.milk", "A");
        File.WriteAllText(Path.Combine(source, "ignored.txt"), "X");
        WriteMilk(_bundled, "z-bundled.milk", "Z");

        var result = MilkDropPresetPool.ImportDirectory(source, _bundled, _user);
        Assert.NotNull(result);
        var (pool, indices) = result!.Value;
        // Pool order: bundled "z-bundled" first, then the user imports sorted by name (a, b).
        Assert.Equal(3, pool.Count);
        Assert.Equal(2, indices.Count);
        Assert.Equal(1, indices[0]);
        Assert.Equal(2, indices[1]);
        Assert.Equal("A", System.Text.Encoding.UTF8.GetString(pool.Presets[indices[0]].Data));
        Assert.True(File.Exists(Path.Combine(source, "a.milk"))); // the source folder is never modified
        Assert.Equal("A", File.ReadAllText(Path.Combine(_user, "a.milk")));
    }

    [Fact]
    public void ImportDirectoryRejectsMissingAndEmptyFolders()
    {
        Assert.Null(MilkDropPresetPool.ImportDirectory(Path.Combine(_root, "ghost"), _bundled, _user));
        Assert.Null(MilkDropPresetPool.ImportDirectory("", _bundled, _user));

        string empty = Path.Combine(_root, "empty-folder");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "notes.txt"), "X");
        Assert.Null(MilkDropPresetPool.ImportDirectory(empty, _bundled, _user));
    }
}