using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// RetroAmp's visualisation, ported from the Android reference's ClassicVisualizer: three modes
/// driven by the same real audio data (Analyzer): 0 = spectrum with LED segments and peak hold,
/// 1 = neon oscilloscope with afterglow, 2 = "Iris": magic eye, radial spectrum and two VU gauges.
/// (No MilkDrop/projectM on Windows — native dependency.)
///
/// Analysis and drawing run only while the panel is on screen; when playback stops the readings
/// fall to rest and then the frame loop halts entirely.
/// </summary>
public sealed class VisualizerPanel : Control
{
    public PlaybackController? Engine { get; set; }
    public EngineState State { get; set; } = new();
    public Action? OnTap { get; set; }

    private Analyzer? _analyzer;
    private readonly VisRenderer _renderer = new();
    private readonly DispatcherTimer _timer;
    private bool _running;

    public VisualizerPanel()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Creates the analyser from the engine's tap (call once after the engine exists).</summary>
    public void InitAnalyzer(PlaybackController engine)
    {
        Engine = engine;
        _analyzer = new Analyzer(engine.Tap);
    }

    private void Tick()
    {
        var analyzer = _analyzer;
        if (analyzer == null) { StopLoop(); return; }
        bool playing = State.PlayState == PlayState.Playing;
        analyzer.Update(VisRenderer.NowNs(), playing);
        InvalidateVisual();
        if (!playing && analyzer.Silent) StopLoop();
    }

    /// <summary>Start/stop the frame loop according to the current state (call on state changes).</summary>
    public void UpdateLoop()
    {
        var analyzer = _analyzer;
        if (analyzer == null) return;
        bool playing = State.PlayState == PlayState.Playing;
        if (playing || !analyzer.Silent)
        {
            if (!_running) { _running = true; _timer.Start(); }
        }
        else StopLoop();
    }

    private void StopLoop()
    {
        _running = false;
        _timer.Stop();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        // At release the button state is already up; use the button that started the press.
        if (e.InitialPressMouseButton == MouseButton.Left) OnTap?.Invoke();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        double w = b.Width, h = b.Height;
        if (w < 16 || h < 16) { base.Render(context); return; }

        LcdDisplay.DrawBezel(context, new Rect(0, 0, w, h), 6);
        // Glass background (no scanlines for the visualiser, like the original).
        double inset = 3;
        var area = new Rect(inset, inset, w - 2 * inset, h - 2 * inset);
        var glass = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        glass.GradientStops.Add(new GradientStop(RetroColors.LcdGlassTop, 0));
        glass.GradientStops.Add(new GradientStop(RetroColors.LcdGlassBottom, 1));
        context.DrawRectangle(glass, null, area, 4);

        var analyzer = _analyzer;
        if (analyzer == null) { base.Render(context); return; }

        int mode = State.VisMode;
        using (context.PushClip(area.Inflate(-7)))
        {
            double iw = area.Width - 14, ih = area.Height - 14;
            using (context.PushTransform(Matrix.CreateTranslation(7, 7)))
            {
                switch (mode)
                {
                    case 1: _renderer.Scope(context, analyzer, iw, ih); break;
                    case 0: _renderer.Spectrum(context, analyzer, iw, ih); break;
                    default: _renderer.Iris(context, analyzer, iw, ih); break; // also the fallback when MilkDrop is missing
                }
            }
        }

        // Mode label top-left.
        bool playing = State.PlayState == PlayState.Playing;
        string label = playing && !analyzer.HasSignal ? Strings.VisNoSignal : Strings.VisModes[Math.Clamp(mode, 0, 2)];
        var lt = LcdDisplay.LcdText(label, Dims.Mono, 9, RetroColors.LcdHint, bold: true);
        context.DrawText(lt, new Point(0, -2));

        base.Render(context);
    }
}
