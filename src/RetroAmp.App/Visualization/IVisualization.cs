namespace RetroAmp.App.Visualization;

using Avalonia;
using Avalonia.Media;
using RetroAmp.Core;

/// <summary>
/// The three visualization families RetroAmp is organised around. Registry order within a family
/// is the display order; <see cref="VisualizationRegistry"/> maps the persisted <c>VisMode</c> index
/// to an entry.
/// </summary>
public enum VisualizationFamily
{
    /// <summary>The ported classic modes (spectrum, oscilloscope, Iris). CPU-drawn via Avalonia.</summary>
    RetroClassics,
    /// <summary>MilkDrop-compatible heritage presets (engine evaluation in WP D; Iris is the fallback).</summary>
    MilkDropHeritage,
    /// <summary>RetroAmp's own GPU-rendered visuals (Veldrid/D3D11 offscreen, blitted as pixels).</summary>
    RetroAmpOriginals,
}

/// <summary>Immutable per-frame data handed to a visualization.</summary>
public readonly struct VisualizationFrame
{
    public VisualizationFrame(Analyzer analyzer, long nowNs, double dtSeconds,
        double widthDiPs, double heightDiPs, bool playing)
    {
        Analyzer = analyzer;
        NowNs = nowNs;
        DtSeconds = dtSeconds;
        WidthDiPs = widthDiPs;
        HeightDiPs = heightDiPs;
        Playing = playing;
    }

    /// <summary>The shared analysis (bands, waveform, VU, bass/treble/level envelopes, beat).</summary>
    public Analyzer Analyzer { get; }

    /// <summary>Frame timestamp (monotonic ns).</summary>
    public long NowNs { get; }

    /// <summary>Seconds since the previous frame (clamped to 1..100 ms).</summary>
    public double DtSeconds { get; }

    /// <summary>Drawing area size in DIPs (CPU family). GPU family sizes itself from Initialize.</summary>
    public double WidthDiPs { get; }
    public double HeightDiPs { get; }

    /// <summary>True while transport is playing (analysis keeps decaying while paused).</summary>
    public bool Playing { get; }
}

/// <summary>
/// A single visualization entry. Implementations own everything they allocate and must be safe to
/// <see cref="Shutdown"/> and re-<see cref="Initialize"/> (mode switches, resizes, DPI changes).
/// </summary>
public interface IVisualization : IDisposable
{
    /// <summary>Stable identifier (settings/persistence).</summary>
    string Id { get; }

    /// <summary>Display label (Norwegian bokmål, like the rest of the UI).</summary>
    string Name { get; }

    VisualizationFamily Family { get; }

    /// <summary>Author credit; null for the built-in classics.</summary>
    string? Author { get; }

    /// <summary>
    /// (Re)configure for the current surface. Called on mode activation and whenever the physical
    /// size or DPI scale changes. <paramref name="widthPixels"/>/<paramref name="heightPixels"/> are
    /// device pixels of the drawing area.
    /// </summary>
    void Initialize(int widthPixels, int heightPixels, double dpiScale);

    /// <summary>Release surface resources. The entry must remain usable after Initialize again.</summary>
    void Shutdown();
}

/// <summary>CPU family: draws itself into the Avalonia drawing context (the panel's render pass).</summary>
public interface ICpuVisualization : IVisualization
{
    void Render(DrawingContext context, VisualizationFrame frame);
}

/// <summary>
/// Visualizations with preset-like state (MilkDrop Heritage, WP D): the host attaches the
/// shared PCM source before Initialize and pushes the persisted selection + rotation flag on
/// activation and whenever it changes. PcmTap is position-based, so sharing it with the
/// Analyzer is safe by design. Stepping/selection/randomisation run inside the visualization
/// (it owns the live pool); <see cref="PresetAdvanced"/> reports engine-driven changes back so
/// the host can persist them.
/// </summary>
public interface IPresetVisualization : IVisualization
{
    void AttachSource(IAudioTap tap);
    void PushState(int presetIndex, bool autoRotate);

    /// <summary>Raised when the engine changes the preset on its own (auto-rotation, user
    /// stepping); the index is the normalised position in the live pool. Fires on the render
    /// thread — subscribers must marshal.</summary>
    event Action<int>? PresetAdvanced;

    /// <summary>Display name of the currently loaded preset (empty until one is loaded).</summary>
    string CurrentPresetName { get; }

    /// <summary>Step the selection by delta (wraps through the pool).</summary>
    void StepPreset(int delta);

    /// <summary>Select a different preset at random (no-op with a single-preset pool).</summary>
    void RandomPreset();

    /// <summary>Select the preset at <paramref name="index"/> (wraps through the pool).</summary>
    void SelectPreset(int index);

    /// <summary>Rescan the bundled + user preset directories (after a user import).</summary>
    void RefreshPresets();
}

/// <summary>
/// GPU family: renders offscreen into an internal framebuffer and hands the pixels to the host
/// (which blits them into an Avalonia bitmap). Implementations must use a BGRA-order framebuffer
/// (<c>B8_G8_R8_A8_UNorm</c>) so the host can memcpy straight into <c>Bgra32</c>.
/// </summary>
public interface IGpuVisualization : IVisualization
{
    /// <summary>Render one frame into the internal framebuffer (no implicit wait).</summary>
    void RenderFrame(VisualizationFrame frame);

    /// <summary>
    /// Copy the finished framebuffer (BGRA byte order, <see cref="FramebufferWidth"/>*4 bytes per
    /// row, tightly packed) into <paramref name="destination"/>. Blocks until the copy is done.
    /// </summary>
    void ReadPixelsBgra(Span<byte> destination);

    int FramebufferWidth { get; }
    int FramebufferHeight { get; }
}

/// <summary>Thrown when no usable GPU backend could be acquired; hosts fall back gracefully.</summary>
public sealed class GpuUnavailableException : Exception
{
    public GpuUnavailableException(string message, Exception? inner) : base(message, inner) { }
}