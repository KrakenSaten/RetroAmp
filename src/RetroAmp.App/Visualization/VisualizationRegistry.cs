namespace RetroAmp.App.Visualization;

using RetroAmp.App.Visualization.MilkDrop;
using RetroAmp.Core;

/// <summary>
/// The ordered list of visualizations RetroAmp offers. The index in this list IS the persisted
/// <c>VisMode</c> value (see <see cref="Strings.VisModes"/> — the two must stay in sync; a test
/// asserts it). Later work packages extend this: MilkDrop Heritage presets (WP D) and further
/// RetroAmp Originals (WP F), plus favourites/locking (WP I).
/// </summary>
public sealed class VisualizationRegistry
{
    private readonly List<IVisualization> _entries;

    private VisualizationRegistry(List<IVisualization> entries) => _entries = entries;

    /// <summary>Built-in entries in display order: the three classics, then the GPU original.</summary>
    public static VisualizationRegistry CreateBuiltIn()
    {
        var list = new List<IVisualization>(Strings.VisModes.Length);
        // The classics: one entry per retro mode, each with its own renderer state (afterglow etc.).
        for (int i = 0; i < 3 && i < Strings.VisModes.Length; i++)
            list.Add(new RetroClassicVisualization($"classic{i}", Strings.VisModes[i], i));
        // GPU family: the first RetroAmp Original.
        list.Add(new AuroraVisual());
        // WP D: MilkDrop Heritage — native libprojectM 4.1.8 on a dedicated render thread
        // (hidden window + WGL). App-local DLLs in native/win-arm64; presets bundled + user dir.
        list.Add(new MilkDropVisual(Strings.VisModes[Settings.VisModeMilkDrop]));
        // WP F: Crystal Nexus — RetroAmp's flagship original (D3D11/Veldrid offscreen with a
        // built-in variant pool). Appended last so every previously persisted VisMode keeps its
        // meaning (registry order == Strings.VisModes order; a test asserts it).
        list.Add(new CrystalNexusVisual());
        // WP G: Liquid Chromium — reflective fluid-metallic sculpture (D3D11/Veldrid offscreen,
        // built-in variant pool). Appended last for the same reason.
        list.Add(new LiquidChromiumVisual());

        // WP G: Event Horizon (mode index 7 — appended last; persisted VisMode values 0-6 keep
        // their meanings). Built-in variant pool; GPU path with per-mode fault isolation.
        list.Add(new EventHorizonVisual());

        // WP G: Infinite Architecture (mode index 8 — appended last; persisted VisMode values
        // 0-7 keep their meanings). Built-in variant pool; GPU path with per-mode isolation.
        list.Add(new InfiniteArchitectureVisual());
        return new VisualizationRegistry(list);
    }

    /// <summary>Test seam: a registry over caller-supplied entries (fakes), in display order.</summary>
    internal static VisualizationRegistry CreateForTesting(params IVisualization[] entries)
        => new VisualizationRegistry(entries.ToList());

    public IReadOnlyList<IVisualization> Entries => _entries;
    public int Count => _entries.Count;

    /// <summary>The entry for a <c>VisMode</c> index (clamped into range).</summary>
    public IVisualization At(int modeIndex) => _entries[Math.Clamp(modeIndex, 0, _entries.Count - 1)];

    public VisualizationFamily FamilyOf(int modeIndex) => At(modeIndex).Family;
}