using Avalonia;
using Avalonia.Media;
using RetroAmp.App;
using RetroAmp.App.Audio;
using RetroAmp.App.Ui;
using RetroAmp.App.Visualization;
using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Audio.Tests;

/// <summary>
/// Regression test for the GPU fault-isolation defect (task t_a84feb49, bug #1): a failure of a
/// single visualization (MilkDrop's WGL FB0 surface defect on ARM64 drivers) used to set a global
/// latch that forced EVERY GPU mode — including the unaffected D3D11 Crystal Nexus and AURORA —
/// to the Iris fallback. The latch must be scoped: only true GPU-backend unavailability
/// (D3D11 device-creation failure) degrades all GPU modes to Iris; a single visualization's
/// failure degrades only that mode. This test drives the real VisualizerPanel decision path with
/// fakes, so it fails on the pre-fix code (where the mode-4 failure disabled modes 3 and 5).
/// </summary>
public class VisFaultIsolationTest : IDisposable
{
    private readonly string _tempDir;
    private readonly bool _diagWasEnabled;

    public VisFaultIsolationTest()
    {
        // Tests must not append to the user's production diagnostic log.
        _diagWasEnabled = Diag.Enabled;
        Diag.Enabled = false;
        _tempDir = Path.Combine(Path.GetTempPath(), "retroamp-faultiso-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Diag.Enabled = _diagWasEnabled;
        try { Directory.Delete(_tempDir, true); } catch (IOException) { }
    }

    // --- fakes (no native visualization creation; modes mirror the built-in registry order) ---

    private sealed class FakeCpuVis : ICpuVisualization
    {
        public FakeCpuVis(int mode) => Mode = mode;
        public int Mode { get; }
        public string Id => $"cpu{Mode}";
        public string Name => $"CPU{Mode}";
        public VisualizationFamily Family => VisualizationFamily.RetroClassics;
        public string? Author => null;
        public void Initialize(int widthPixels, int heightPixels, double dpiScale) { }
        public void Shutdown() { }
        public void Render(DrawingContext context, VisualizationFrame frame) { }
        public void Dispose() { }
    }

    private sealed class FakeGpuVis : IGpuVisualization
    {
        private readonly bool _failOnInitialize;
        public FakeGpuVis(int mode, bool failOnInitialize = false)
        {
            Mode = mode;
            _failOnInitialize = failOnInitialize;
        }
        public int Mode { get; }
        public string Id => $"gpu{Mode}";
        public string Name => $"GPU{Mode}";
        public VisualizationFamily Family => VisualizationFamily.RetroAmpOriginals;
        public string? Author => null;
        public int FramebufferWidth { get; private set; } = 16;
        public int FramebufferHeight { get; private set; } = 16;
        public void Initialize(int widthPixels, int heightPixels, double dpiScale)
        {
            if (_failOnInitialize)
                throw new GpuUnavailableException("MilkDrop engine failed: FB0 surface defect (simulated)", null);
            FramebufferWidth = Math.Max(16, widthPixels);
            FramebufferHeight = Math.Max(16, heightPixels);
        }
        public void Shutdown() { }
        public void RenderFrame(VisualizationFrame frame) { }
        public void ReadPixelsBgra(Span<byte> destination) { }
        public void Dispose() { }
    }

    private sealed class FakeMetadata : IMetadataReader
    {
        public long? ReadDurationMs(string path) => 60_000;
        public NowPlaying ReadInfo(string path, long trackId) => new(trackId, null, null, null, null);
    }

    /// <summary>Registry mirroring the built-in mode order: 0-2 CPU classics, 3 GPU (Aurora slot),
    /// 4 GPU that fails on initialize (the MilkDrop slot, simulating the FB0 defect), 5 GPU
    /// (the Crystal Nexus slot).</summary>
    private (VisualizerPanel Panel, VisualizationRegistry Registry, PlaybackController Engine) CreatePanel()
    {
        // The fault-isolation scoping consults GpuBackend.IsReady; make the backend state
        // deterministic before any failure is simulated. Fails loudly on a machine without a
        // working D3D11 device (the gate machine has one).
        GpuBackend.Acquire();

        var registry = VisualizationRegistry.CreateForTesting(
            new FakeCpuVis(0), new FakeCpuVis(1), new FakeCpuVis(2),
            new FakeGpuVis(3), new FakeGpuVis(4, failOnInitialize: true), new FakeGpuVis(5));

        var engine = new PlaybackController(new NullOutput(), new FakeMetadata(), new PlaylistStore(_tempDir));
        var panel = new VisualizerPanel(registry);
        panel.InitAnalyzer(engine);
        return (panel, registry, engine);
    }

    [Fact]
    public void SingleVisFailureDoesNotDisableOtherGpuModes()
    {
        var (panel, registry, engine) = CreatePanel();
        try
        {
            // Mode 4 (the MilkDrop slot) fails on initialization — simulating the FB0 defect.
            panel.State = engine.State with { VisMode = 4 };
            panel.UpdateLoop();
            Assert.Same(registry.At(2), panel.CurrentForTesting); // the failed mode degrades to Iris

            // The defect class: modes 3 and 5 (the D3D11 visuals) must STILL render their GPU
            // visual. Pre-fix, the mode-4 failure set the global latch and forced these to Iris.
            panel.State = engine.State with { VisMode = 5 };
            panel.UpdateLoop();
            Assert.Same(registry.At(5), panel.CurrentForTesting);

            panel.State = engine.State with { VisMode = 3 };
            panel.UpdateLoop();
            Assert.Same(registry.At(3), panel.CurrentForTesting);

            // The failed mode stays latched for the session (no retry storm).
            panel.State = engine.State with { VisMode = 4 };
            panel.UpdateLoop();
            Assert.Same(registry.At(2), panel.CurrentForTesting);
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public void CpuModesAreNeverAffectedByGpuFailure()
    {
        var (panel, registry, engine) = CreatePanel();
        try
        {
            panel.State = engine.State with { VisMode = 4 };
            panel.UpdateLoop(); // mode 4 fails -> latched (scoped)
            panel.State = engine.State with { VisMode = 0 };
            panel.UpdateLoop();
            Assert.Same(registry.At(0), panel.CurrentForTesting);
        }
        finally
        {
            engine.Dispose();
        }
    }
}