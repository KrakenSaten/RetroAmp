using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RetroAmp.App.Visualization;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// Host for RetroAmp's visualisation. The current <c>VisMode</c> selects an entry from the
/// <see cref="VisualizationRegistry"/>: the classic modes draw on the CPU through Avalonia's
/// <see cref="DrawingContext"/>, while GPU visuals (RetroAmp Originals) render offscreen via
/// Veldrid/D3D11 and are blitted in as a pixel buffer. Analysis and drawing run only while the
/// panel is on screen and there is signal; when playback stops the readings fall to rest and then
/// the frame loop halts entirely.
/// </summary>
public sealed class VisualizerPanel : Control
{
    public PlaybackController? Engine { get; set; }
    public EngineState State { get; set; } = new();
    public Action? OnTap { get; set; }

    private Analyzer? _analyzer;
    private readonly DispatcherTimer _timer;
    private bool _running;
    private long _lastTickNs;

    private readonly VisualizationRegistry _registry;
    private IVisualization? _current;
    private int _currentMode = -1;
    private WriteableBitmap? _bitmap;
    /// <summary>Set only when the GPU backend itself is unavailable (D3D11 device creation
    /// failed): every GPU mode then degrades to Iris.</summary>
    private bool _gpuFailed;
    /// <summary>Modes that failed while the backend was healthy (e.g. MilkDrop's WGL FB0
    /// surface defect). Each latches to Iris on its own — other GPU modes keep rendering.</summary>
    private readonly HashSet<int> _failedModes = new();
    private int _pvLastPreset = int.MinValue; // last pushed preset state (IPresetVisualization)
    private bool _pvLastAuto;
    private IPresetVisualization? _pvSubscribed;   // guard: subscribe each preset visual once
    private int _diagLastBeatCount; // perf/sync M0: beat-change detection for PERFBEAT logging
    private bool _diagFirstTick;
    private bool _diagLoopStarted;
    private bool _diagFirstVisual;
    private bool _diagFirstRender;    // perf/sync M0: one-shot "first visualization frame" stage

    public VisualizerPanel() : this(VisualizationRegistry.CreateBuiltIn(), initializeCursor: true) { }

    /// <summary>Test seam: inject a registry (e.g. of fakes) instead of the built-in visuals.
    /// Skips the platform-provided hand cursor (no Avalonia platform locator in unit tests);
    /// everything else — timer, warm-up, decision path — behaves exactly as in production.</summary>
    internal VisualizerPanel(VisualizationRegistry registry) : this(registry, initializeCursor: false) { }

    private VisualizerPanel(VisualizationRegistry registry, bool initializeCursor)
    {
        _registry = registry;
        if (initializeCursor) Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Tick();

        // Warm the GPU backend on a background thread: the one-time (occasionally slow) D3D11
        // driver initialisation must never block the UI thread on the first mode switch.
        _ = Task.Run(() =>
        {
            try
            {
                GpuBackend.Acquire();
                Diag.Log("GPU backend ready (D3D11 warm-up).");
            }
            catch (Exception ex)
            {
                Diag.Log("GPU backend warm-up failed: " + ex.Message);
            }
        });
    }

    /// <summary>Test seam: the visualization currently selected for rendering.</summary>
    internal IVisualization? CurrentForTesting => _current;

    /// <summary>Creates the analyser from the engine's tap (call once after the engine exists).</summary>
    public void InitAnalyzer(PlaybackController engine)
    {
        Engine = engine;
        _analyzer = new Analyzer(engine.Tap);
    }

    /// <summary>Engine-driven preset change (render thread): mirror the normalised index into
    /// the persisted engine state so rotation and imports survive a restart. SetVisPreset is
    /// thread-safe and posts StateChanged to the UI thread.</summary>
    private void OnPresetAdvanced(int index) => Engine?.SetVisPreset(index);

    /// <summary>The current preset's display name (empty when the mode has no presets or none
    /// is loaded yet).</summary>
    public string PresetDisplayName => (_current as IPresetVisualization)?.CurrentPresetName ?? "";

    /// <summary>Step the current preset visualization's selection (no-op outside preset modes).</summary>
    public void StepPreset(int delta) { if (_current is IPresetVisualization pv) pv.StepPreset(delta); }

    /// <summary>Randomise the current preset visualization's selection.</summary>
    public void RandomPreset() { if (_current is IPresetVisualization pv) pv.RandomPreset(); }

    /// <summary>Rescan the preset pool (after a user import) and optionally select the imported
    /// preset's index.</summary>
    public void RefreshPresets(int? selectIndex = null)
    {
        if (_current is not IPresetVisualization pv) return;
        pv.RefreshPresets();
        if (selectIndex is int i) pv.SelectPreset(i);
    }

    private void Tick()
    {
        var analyzer = _analyzer;
        if (analyzer == null) { StopLoop(); return; }
        // m10: don't render into an invisible surface. While the window is minimised the frame loop
        // idles (analysis, GPU render and blit are all skipped) and resumes on restore. There is no
        // top-level in the test seam, so this never gates there.
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is Window w && w.WindowState == WindowState.Minimized)
        {
            _lastTickNs = VisRenderer.NowNs(); // avoid a dt spike on the first frame after restore
            return;
        }
        bool perf = PerfProbe.Enabled;
        long t0 = perf ? VisRenderer.NowNs() : 0;
        bool playing = State.PlayState == PlayState.Playing;
        long now = VisRenderer.NowNs();
        double dt = _lastTickNs == 0 ? 0.016 : Math.Clamp((now - _lastTickNs) / 1e9, 0.001, 0.1);
        _lastTickNs = now;
        if (!_diagFirstTick) { _diagFirstTick = true; Diag.Stage("first-frame-tick"); }

        long tAnalyzer = perf ? VisRenderer.NowNs() : 0;
        analyzer.Update(now, playing);
        if (perf) PerfProbe.AnalyzerNs(VisRenderer.NowNs() - tAnalyzer);
        EnsureCurrentVisual();
        if (perf && analyzer.BeatCount != _diagLastBeatCount)
        {
            _diagLastBeatCount = analyzer.BeatCount;
            PerfProbe.Beat(analyzer.BeatCount, now);
        }

        if (_current is IGpuVisualization gpu)
            BlitGpu(gpu, MakeFrame(analyzer, now, dt, playing));

        InvalidateVisual();
        if (perf)
        {
            long tickTotal = VisRenderer.NowNs() - t0;
            PerfProbe.TickDone(_currentMode, _current?.Name ?? "?", tickTotal);
        }
        if (!playing && analyzer.Silent) StopLoop();
    }

    /// <summary>Start/stop the frame loop according to the current state (call on state changes).</summary>
    public void UpdateLoop()
    {
        var analyzer = _analyzer;
        if (analyzer == null) return;
        // Mode switches must take effect (and GPU visuals resize) even while the loop is stopped.
        EnsureCurrentVisual();
        bool playing = State.PlayState == PlayState.Playing;
        if (playing || !analyzer.Silent)
        {
            if (!_running)
            {
                if (!_diagLoopStarted) { _diagLoopStarted = true; Diag.Stage("frame-loop-started"); }
                _running = true;
                _timer.Start();
            }
        }
        else StopLoop();
    }

    private void StopLoop()
    {
        _running = false;
        _timer.Stop();
    }

    private VisualizationFrame MakeFrame(Analyzer analyzer, long now, double dt, bool playing) =>
        new(analyzer, now, dt, Math.Max(16, Bounds.Width - 20), Math.Max(16, Bounds.Height - 20), playing);

    /// <summary>
    /// Select the visualization for the current mode and (re)initialise it for the current size.
    /// A GPU failure latches with scoped reach: backend unavailability degrades every GPU mode
    /// to Iris, while a single visualization's failure degrades only that mode (see
    /// <see cref="LatchGpuFailure"/>).
    /// </summary>
    private void EnsureCurrentVisual()
    {
        if (_analyzer == null) return;

        int mode = Math.Clamp(State.VisMode, 0, _registry.Count - 1);
        IVisualization next = _registry.At(mode);
        // Fault isolation: Iris replaces a GPU mode only when the backend is gone globally
        // (_gpuFailed) or that specific mode failed earlier this session (_failedModes).
        if (next is IGpuVisualization && (_gpuFailed || _failedModes.Contains(mode))) next = _registry.At(2);

        if (!ReferenceEquals(next, _current))
        {
            if (_current != null)
            {
                try { _current.Shutdown(); }
                catch (Exception ex) { Diag.Log("Vis shutdown failed: " + ex.Message); }
            }
            _current = next;
            _currentMode = -1;
        }

        // Preset visuals (MilkDrop, WP D): wire the shared PCM source on activation, listen for
        // engine-driven preset changes (auto-rotation) and push the persisted selection/rotation
        // whenever the owner changes it ([ / ] / R keys, deck buttons, settings).
        if (_current is IPresetVisualization pv)
        {
            if (_currentMode == -1)
            {
                pv.AttachSource(_analyzer.Tap);
                if (!ReferenceEquals(_pvSubscribed, pv))
                {
                    if (_pvSubscribed != null) _pvSubscribed.PresetAdvanced -= OnPresetAdvanced;
                    pv.PresetAdvanced += OnPresetAdvanced;
                    _pvSubscribed = pv;
                }
                _pvLastPreset = int.MinValue;
                _pvLastAuto = false;
            }
            if (State.VisPreset != _pvLastPreset || State.VisAuto != _pvLastAuto)
            {
                _pvLastPreset = State.VisPreset;
                _pvLastAuto = State.VisAuto;
                pv.PushState(State.VisPreset, State.VisAuto);
            }
        }

        if (_current is not IGpuVisualization gpu)
        {
            _currentMode = mode; // CPU visuals are size-independent
            return;
        }

        // Physical size of the drawing area: panel bounds minus the bezel/clip insets (3 + 7 per
        // side), in device pixels — the GPU renders 1:1, the host blits at DIP scale.
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int pw = (int)Math.Round(Math.Max(16, Bounds.Width - 20) * scale);
        int ph = (int)Math.Round(Math.Max(16, Bounds.Height - 20) * scale);
        if (_currentMode == mode && gpu.FramebufferWidth == pw && gpu.FramebufferHeight == ph) return;

        try
        {
            gpu.Initialize(pw, ph, scale);
            _currentMode = mode;
        }
        catch (Exception ex)
        {
            // A visualization fault must never crash the app or touch playback. Scope the
            // latch: backend unavailable -> every GPU mode degrades; otherwise only this
            // mode degrades (MilkDrop's WGL FB0 defect must not kill the D3D11 modes).
            LatchGpuFailure(mode, next.Name, ex);
            var fallback = _registry.At(2);
            _current = fallback;
            _currentMode = 2;
        }
        if (!_diagFirstVisual) { _diagFirstVisual = true; Diag.Stage("first-visual-ready"); }
    }

    /// <summary>Records a GPU visualization failure and decides the latch scope. The global
    /// latch (_gpuFailed — every GPU mode renders Iris) is reserved for true backend
    /// unavailability: GpuBackend.IsReady is false only when D3D11 device creation failed.
    /// A failure of a single visualization (MilkDrop's WGL FB0 surface defect, a shader or
    /// driver issue in one engine) latches only that mode for the session.</summary>
    private void LatchGpuFailure(int mode, string visualName, Exception ex)
    {
        bool backendReady = GpuBackend.IsReady;
        if (backendReady) _failedModes.Add(mode);
        else _gpuFailed = true;
        Diag.Log($"GPU visual '{visualName}' (mode {mode}) failed"
            + (backendReady ? "" : " — GPU backend unavailable")
            + ", falling back to IRIS: " + ex.Message);
    }

    /// <summary>Render one GPU frame and copy it into the blit bitmap. Failures latch to Iris.</summary>
    private unsafe void BlitGpu(IGpuVisualization gpu, VisualizationFrame frame)
    {
        try
        {
            bool perf = PerfProbe.Enabled;
            long t0 = perf ? VisRenderer.NowNs() : 0;
            gpu.RenderFrame(frame);
            long t1 = perf ? VisRenderer.NowNs() : 0;
            int bw = gpu.FramebufferWidth, bh = gpu.FramebufferHeight;
            if (bw <= 0 || bh <= 0)
            {
                if (perf) PerfProbe.GpuStages(t1 - t0, 0);
                return;
            }
            if (_bitmap == null || _bitmap.PixelSize.Width != bw || _bitmap.PixelSize.Height != bh)
            {
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(bw, bh), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);
            }
            using (var locked = _bitmap.Lock())
            {
                // The GPU framebuffer is tightly packed BGRA; Avalonia's Bgra8888 buffer must match.
                if (locked.RowBytes != bw * 4)
                    throw new InvalidOperationException($"Unexpected bitmap stride {locked.RowBytes} (expected {bw * 4}).");
                gpu.ReadPixelsBgra(new Span<byte>((void*)locked.Address, locked.RowBytes * bh));
            }
            if (perf) PerfProbe.GpuStages(t1 - t0, VisRenderer.NowNs() - t1);
        }
        catch (Exception ex)
        {
            // Never let a visualization fault kill the frame loop or playback. Scope the
            // latch like EnsureCurrentVisual: per-mode unless the backend itself is gone.
            int mode = _currentMode >= 0 ? _currentMode : Math.Clamp(State.VisMode, 0, _registry.Count - 1);
            LatchGpuFailure(mode, gpu.Name, ex);
        }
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
        if (!_diagFirstRender) { _diagFirstRender = true; Diag.Stage("first-panel-render"); }
        bool perfRender = PerfProbe.Enabled;
        long tRender = perfRender ? VisRenderer.NowNs() : 0;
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

        using (context.PushClip(area.Inflate(-7)))
        {
            double iw = area.Width - 14, ih = area.Height - 14;
            using (context.PushTransform(Matrix.CreateTranslation(7, 7)))
            {
                var current = _current;
                if (current is ICpuVisualization cpu)
                {
                    bool perf = PerfProbe.Enabled;
                    long t0 = perf ? VisRenderer.NowNs() : 0;
                    cpu.Render(context, new VisualizationFrame(analyzer, VisRenderer.NowNs(), 0.016,
                        iw, ih, State.PlayState == PlayState.Playing));
                    if (perf) PerfProbe.CpuDrawNs(VisRenderer.NowNs() - t0);
                }
                else if (current is IGpuVisualization && _bitmap != null)
                {
                    context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height), new Rect(0, 0, iw, ih));
                }
            }
        }

        // Mode label top-left (Iris label while the selected mode is latched to the fallback).
        bool playing = State.PlayState == PlayState.Playing;
        bool latchedToIris = _gpuFailed || _failedModes.Contains(State.VisMode);
        int labelMode = latchedToIris && State.VisMode >= 3 ? 2 : Math.Clamp(State.VisMode, 0, Strings.VisModes.Length - 1);
        string label = playing && !analyzer.HasSignal ? Strings.VisNoSignal : Strings.VisModes[labelMode];
        var lt = LcdDisplay.LcdText(label, Dims.Mono, 9, RetroColors.LcdHint, bold: true);
        context.DrawText(lt, new Point(0, -2));

        base.Render(context);
        if (perfRender) PerfProbe.PanelRenderNs(VisRenderer.NowNs() - tRender);
    }
}