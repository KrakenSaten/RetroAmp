namespace RetroAmp.App.Visualization;

using Avalonia;
using Avalonia.Media;
using RetroAmp.App.Ui;

/// <summary>
/// One of the three ported classic modes (0 = spectrum, 1 = oscilloscope, 2 = Iris), drawn on the
/// CPU through the existing <see cref="VisRenderer"/>. Each entry owns its renderer instance so
/// per-mode state (glow trails, ballistics) stays independent.
/// </summary>
public sealed class RetroClassicVisualization : ICpuVisualization
{
    private readonly VisRenderer _renderer = new();
    private readonly int _mode;

    public RetroClassicVisualization(string id, string name, int mode)
    {
        Id = id;
        Name = name;
        _mode = mode;
    }

    public string Id { get; }
    public string Name { get; }
    public VisualizationFamily Family => VisualizationFamily.RetroClassics;
    public string? Author => null;

    public void Initialize(int widthPixels, int heightPixels, double dpiScale)
    {
        // CPU family draws at whatever size the host hands it per frame; nothing to size.
    }

    public void Shutdown()
    {
        // The renderer keeps only managed buffers; nothing to release.
    }

    public void Render(DrawingContext context, VisualizationFrame frame)
    {
        var a = frame.Analyzer;
        double w = frame.WidthDiPs, h = frame.HeightDiPs;
        switch (_mode)
        {
            case 1: _renderer.Scope(context, a, w, h); break;
            case 0: _renderer.Spectrum(context, a, w, h); break;
            default: _renderer.Iris(context, a, w, h); break;
        }
    }

    public void Dispose() { /* nothing unmanaged */ }
}