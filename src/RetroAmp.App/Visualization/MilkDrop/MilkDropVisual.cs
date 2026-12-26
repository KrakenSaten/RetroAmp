using RetroAmp.Core;

namespace RetroAmp.App.Visualization.MilkDrop;

/// <summary>
/// MilkDrop Heritage visualization (WP D): an <see cref="IGpuVisualization"/> adapter on top of
/// <see cref="MilkDropEngine"/>. The engine renders natively on its own thread (hidden window +
/// WGL + libprojectM 4.1.8); this class only hands the host the latest published frame, so the
/// existing VisualizerPanel blit path works unchanged. Fault isolation per WP B policy: an
/// engine failure surfaces as <see cref="GpuUnavailableException"/> and the panel latches to
/// Iris — playback is never affected.
/// </summary>
public sealed class MilkDropVisual : IGpuVisualization, IPresetVisualization
{
    private readonly string _name;
    private MilkDropEngine? _engine;
    private IAudioTap? _tap;
    private int _presetIndex;
    private bool _autoRotate = true;
    private int _w, _h;
    private bool _failureLogged;

    public MilkDropVisual(string name) => _name = name;

    public string Id => "milkdrop";
    public string Name => _name;
    public VisualizationFamily Family => VisualizationFamily.MilkDropHeritage;
    public string? Author => null; // presets carry attribution via their file names; engine: libprojectM (LGPL-2.1-or-later)

    public int FramebufferWidth => _w;
    public int FramebufferHeight => _h;

    /// <summary>Attach the shared PCM source before Initialize. PcmTap is position-based, so
    /// sharing it with the Analyzer is safe by design (stateless window reads).</summary>
    public void AttachSource(IAudioTap tap) => _tap = tap ?? throw new ArgumentNullException(nameof(tap));

    /// <summary>Push persisted preset state (host calls on activation and on change).</summary>
    public void PushState(int presetIndex, bool autoRotate)
    {
        _presetIndex = presetIndex;
        _autoRotate = autoRotate;
        _engine?.Configure(presetIndex, autoRotate);
    }

    /// <summary>Engine-driven preset changes (auto-rotation, stepping, import selection), with
    /// the normalised pool index. Fires on the engine's render thread.</summary>
    public event Action<int>? PresetAdvanced;

    /// <summary>Display name of the currently loaded preset (empty until one is loaded).</summary>
    public string CurrentPresetName => _engine?.CurrentPresetName ?? "";

    public void StepPreset(int delta) => _engine?.StepPreset(delta);
    public void RandomPreset() => _engine?.RandomPreset();
    public void SelectPreset(int index) => _engine?.SetPreset(index);
    public void RefreshPresets() => _engine?.RefreshPool();

    public void Initialize(int widthPixels, int heightPixels, double dpiScale)
    {
        _w = Math.Max(64, widthPixels);
        _h = Math.Max(64, heightPixels);
        if (_tap == null) throw new GpuUnavailableException("MilkDrop: no PCM source attached", null);
        if (_engine == null)
        {
            _engine = new MilkDropEngine(_tap, msg => Diag.Log("milkdrop: " + msg));
            _engine.PresetAdvanced += OnEnginePresetAdvanced;
            _engine.Configure(_presetIndex, _autoRotate);
        }
        else
        {
            _engine.SetSize(_w, _h);
        }
        // Driver-surface workaround (WP D triage): the first engine cycle of the process must be
        // absorbed by a throwaway full-engine cycle orchestrated from this host thread — the
        // verified-effective configuration (see MilkDropEngine.RunPreInitOnce). One-time ~0.5 s
        // while the panel is still activating.
        MilkDropEngine.RunPreInitOnce(_w, _h, msg => Diag.Log("milkdrop: " + msg));
        _engine.Start(_w, _h);
    }

    private void OnEnginePresetAdvanced(int index) => PresetAdvanced?.Invoke(index);

    public void RenderFrame(VisualizationFrame frame)
    {
        // The engine renders and publishes on its own thread; the host tick only mirrors
        // playback state so silence feeding tracks pause/stop.
        _engine?.Playing = frame.Playing;
    }

    public void ReadPixelsBgra(Span<byte> destination)
    {
        var engine = _engine;
        if (engine == null) { destination.Clear(); return; }
        if (engine.IsFailed)
        {
            if (!_failureLogged)
            {
                _failureLogged = true;
                Diag.Log($"milkdrop: engine failed — {engine.Failure} (latching Iris)");
            }
            throw new GpuUnavailableException("MilkDrop engine failed: " + engine.Failure, null);
        }
        int copied = engine.CopyLatestFrame(destination, _w, _h);
        if (copied < destination.Length) destination.Clear(); // startup/resize transient: black frame
    }

    public void Shutdown() => _engine?.Shutdown();

    public void Dispose()
    {
        _engine?.Dispose();
        _engine = null;
    }
}