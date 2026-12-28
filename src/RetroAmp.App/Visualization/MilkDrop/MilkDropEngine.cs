using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RetroAmp.Core;

namespace RetroAmp.App.Visualization.MilkDrop;

/// <summary>
/// Native libprojectM engine on a dedicated render thread (WP D). Owns a hidden Win32 window +
/// WGL context, runs glewInit BEFORE projectm_create (PoC requirement #1), paces at 60 FPS,
/// feeds PCM windows from the position-based <see cref="IAudioTap"/> (multi-reader safe by
/// design), renders to the default framebuffer (the only target in 4.1.8 — PoC #4), binds FBO 0
/// before glReadPixels and publishes frames for the host to blit.
/// WP D option (d): a one-shot FB0 surface-scale probe runs at engine init (before projectM
/// creation) and detects the ARM64 NVIDIA ICD defect — the window-surface default framebuffer
/// allocated at ~1/4 the window size per axis (fix round t_fcf6b632, E0-E4). On defective
/// drivers the engine fails here with a measured diag entry and the host latches the panel to
/// Iris for the session while the persisted VisMode stays MILKDROP (auto-upgrade on a driver
/// fix or compatible machine). Inconclusive/borderline measurements never latch.
/// Any failure marks the engine failed; the host visual surfaces it as
/// <see cref="GpuUnavailableException"/> so the panel latches to Iris (WP B fault-isolation
/// policy). All GL/projectM calls happen on the render thread only.
/// </summary>
public sealed class MilkDropEngine : IDisposable
{
    private const int TargetFps = 60;
    private const double FrameMs = 1000.0 / TargetFps;

    /// <summary>Preset duration in seconds. PoC requirement #5: the duration is sampled at load
    /// (TimeKeeper.StartPreset), so it is set before every load. 30 s matches projectM's own
    /// default and the Android reference's auto-rotation pace (AUTO_PRESET_MS = 30 s).</summary>
    private const double PresetDurationSeconds = 30.0;

    private readonly IAudioTap _tap;
    private readonly Action<string> _log;
    private readonly bool _surfaceProbe;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;

    // External-state command queue (UI thread -> render thread).
    private readonly object _gate = new();
    private readonly Queue<Action> _commands = new();
    private int _presetIndex;
    private bool _autoRotate = true;
    private volatile bool _playing;
    private volatile int _poolCount;

    // Render-thread-only state.
    private string _className = "";
    private static readonly ProjectM.WndProcDel WndProcStub =
        (h, m, w, l) => ProjectM.DefWindowProcW(h, m, w, l); // kept alive: native holds the pointer
    private IntPtr _hwnd, _hdc, _glrc, _pm;
    private IntPtr _readBuf;                 // unmanaged RGBA readback target
    private MilkDropPresetPool? _pool;
    private bool _loadedAny;                 // first preset loaded: later loads fade softly
    private ProjectM.BindFramebufferDel? _bindFbo;
    private uint _fbo, _tex; // offscreen render target (WP D: window surface is mis-sized by the driver)
    private ProjectM.RequestedPresetDel? _requestedDel;  // kept alive: native holds the pointer
    private ProjectM.FailedPresetDel? _failedDel;

    // Published frame (RGBA as rendered; converted to BGRA on copy-out).
    private readonly object _publishGate = new();
    private byte[] _front = Array.Empty<byte>();
    private int _frontW, _frontH;

    private volatile bool _failed;
    private volatile bool _ready;

    /// <summary>Set by <see cref="Fail"/>; the host visual surfaces it as
    /// <see cref="GpuUnavailableException"/> so the panel latches to Iris.</summary>
    public bool IsFailed => _failed;
    public string? Failure { get; private set; }
    public bool IsReady => _ready;
    public string CurrentPresetName { get; private set; } = "";
    public int PresetCount => _poolCount;

    /// <summary>Raised on the render thread when the engine's preset position changes (auto-
    /// rotation, stepping, import selection); the index is normalised against the live pool.
    /// The host mirrors it into the persisted state.</summary>
    public event Action<int>? PresetAdvanced;

    /// <summary>Playback state mirror — set by the host visual every tick; drives silence feeding.</summary>
    public bool Playing { get => _playing; set => _playing = value; }

    public MilkDropEngine(IAudioTap tap, Action<string>? log = null, bool surfaceProbe = true)
    {
        _tap = tap ?? throw new ArgumentNullException(nameof(tap));
        _log = log ?? (_ => { });
        _surfaceProbe = surfaceProbe;
    }

    /// <summary>Push the persisted preset selection + rotation flag (before or while running).
    /// A changed index reloads the preset; a changed rotation flag re-locks/unlocks projectM.</summary>
    public void Configure(int presetIndex, bool autoRotate)
    {
        lock (_gate)
        {
            bool presetChanged = presetIndex != _presetIndex;
            bool autoChanged = autoRotate != _autoRotate;
            _presetIndex = presetIndex;
            _autoRotate = autoRotate;
            if (_thread != null && _running)
            {
                if (autoChanged) _commands.Enqueue(ApplyPresetState);
                if (presetChanged) _commands.Enqueue(() => LoadCurrentPreset());
            }
        }
    }

    /// <summary>Start the render thread (idempotent). Window/GL/projectM setup and the first
    /// frames happen asynchronously; readers get zero-filled frames until the first publish.</summary>
    public void Start(int width, int height)
    {
        lock (_gate)
        {
            if (_thread != null || _disposed || IsFailed) return;
            int w = Math.Max(64, width), h = Math.Max(64, height);
            _thread = new Thread(() => RunLoop(w, h)) { IsBackground = true, Name = "RetroAmp.MilkDrop" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }
    }

    /// <summary>Request a resize (applied on the render thread; buffers follow the new size).</summary>
    public void SetSize(int width, int height)
    {
        int w = Math.Max(64, width), h = Math.Max(64, height);
        lock (_gate)
        {
            if (_thread == null || !_running) return;
            _commands.Enqueue(() => Resize(w, h));
        }
    }

    /// <summary>Select a preset by index (wraps through the pool).</summary>
    public void SetPreset(int index)
    {
        lock (_gate)
        {
            if (_thread == null || !_running) { _presetIndex = Math.Max(0, index); return; }
            _commands.Enqueue(() => { int prev = _presetIndex; _presetIndex = Math.Max(0, index); LoadCurrentPreset(prev); });
        }
    }

    /// <summary>Step the preset selection by delta (wraps through the pool).</summary>
    public void StepPreset(int delta)
    {
        lock (_gate)
        {
            if (_thread == null || !_running) { _presetIndex = Math.Max(0, _presetIndex + delta); return; }
            _commands.Enqueue(() => { int prev = _presetIndex; _presetIndex += delta; LoadCurrentPreset(prev); });
        }
    }

    /// <summary>Select a different preset at random (no-op with fewer than two presets).</summary>
    public void RandomPreset()
    {
        lock (_gate)
        {
            if (_thread == null || !_running) return; // the pool is unknown until the thread runs
            _commands.Enqueue(RandomPresetCore);
        }
    }

    /// <summary>Rescan the bundled + user preset directories (after a user import) and keep the
    /// current selection valid. No-op before Start — the pool is (re)scanned on every start.</summary>
    public void RefreshPool()
    {
        lock (_gate)
        {
            if (_thread == null || !_running) return;
            _commands.Enqueue(RefreshPoolCore);
        }
    }

    /// <summary>Copy the latest published frame into <paramref name="destinationBgra"/> (BGRA,
    /// opaque). Returns the byte count copied, or 0 when no frame of exactly the requested size
    /// is available yet (startup/resize transient — the host shows black for those frames).</summary>
    public int CopyLatestFrame(Span<byte> destinationBgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || destinationBgra.Length < width * height * 4) return 0;
        int n = width * height;
        lock (_publishGate)
        {
            if (_frontW != width || _frontH != height || _front.Length < n * 4) return 0;
            // RGBA (GL order) -> BGRA (Avalonia Bgra8888) with forced opaque alpha: projectM's
            // output alpha is undefined and the blit target is premultiplied. glReadPixels fills
            // bottom-up (GL origin is the lower-left corner) while the blit target is top-down,
            // so the rows are flipped during the conversion.
            unsafe
            {
                fixed (byte* pSrc = _front)
                {
                    byte* pDst = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(destinationBgra));
                    for (int y = 0; y < height; y++)
                    {
                        byte* pSrcRow = pSrc + (long)(height - 1 - y) * width * 4;
                        byte* pDstRow = pDst + (long)y * width * 4;
                        for (int x = 0; x < width; x++)
                        {
                            pDstRow[x * 4 + 0] = pSrcRow[x * 4 + 2];
                            pDstRow[x * 4 + 1] = pSrcRow[x * 4 + 1];
                            pDstRow[x * 4 + 2] = pSrcRow[x * 4 + 0];
                            pDstRow[x * 4 + 3] = 255;
                        }
                    }
                }
            }
            return n * 4;
        }
    }

    public void Shutdown()
    {
        Thread? t;
        lock (_gate)
        {
            if (_thread == null) return;
            _running = false;
            t = _thread;
            _thread = null;
        }
        try
        {
            if (!t!.Join(2000)) _log("MilkDrop engine: render thread did not exit within 2 s (abandoned).");
        }
        catch (InvalidOperationException) { /* cannot happen outside the render thread; defensive */ }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        Shutdown();
    }

    // ------------------------------------------------------------------ render thread

    private void RunLoop(int width, int height)
    {
        try
        {
            if (!CreateGlWindow(width, height, out int cw, out int ch)) return;
            if (!CreateGlContext(out int glew)) return;

            // WP D option (d) — owner decision 2026-12-26: one-shot FB0 surface-scale probe.
            // The ARM64 NVIDIA ICD allocates the window-surface default framebuffer at ~1/4 the
            // window size per axis (fix round t_fcf6b632, E0-E4); on such drivers the engine
            // latches to the Iris fallback path here, before any projectM frame is published.
            // Compatible drivers measure ~1:1 and MILKDROP proceeds unchanged. Runs before
            // projectm_create: the probe is pure GL and the surface exists with the context.
            if (_surfaceProbe && !ProbeSurfaceScale(cw, ch)) return;

            _pm = ProjectM.projectm_create();
            if (_pm == IntPtr.Zero) { Fail("projectm_create returned NULL"); return; }

            _bindFbo = ProjectM.GetGl<ProjectM.BindFramebufferDel>("glBindFramebuffer");
            if (_bindFbo == null) { Fail("glBindFramebuffer unavailable"); return; }

            AllocateBuffers(cw, ch);
            ProjectM.projectm_set_window_size(_pm, (UIntPtr)cw, (UIntPtr)ch);
            ProjectM.projectm_set_fps(_pm, TargetFps);
            ProjectM.projectm_set_hard_cut_enabled(_pm, true);
            RegisterCallbacks();

            // Pool + initial preset state (Configure may have arrived before Start).
            lock (_gate)
            {
                _pool = MilkDropPresetPool.Load(
                    MilkDropPresetPool.BundledDirectory,
                    MilkDropPresetPool.UserPresetDirectory);
                _poolCount = _pool.Count;
                if (_pool.Count > 0) _presetIndex = ((_presetIndex % _pool.Count) + _pool.Count) % _pool.Count;
            }
            if (PresetCount == 0) { Fail("no MilkDrop presets found (bundled + user directories empty)"); return; }
            LoadCurrentPreset();
            ApplyPresetState();

            IntPtr versionPtr = ProjectM.projectm_get_version_string();
            string version = PtrToAnsi(versionPtr);
            ProjectM.projectm_free_string(versionPtr);
            _log($"MilkDrop engine ready: projectM {version}, {cw}x{ch} @ {TargetFps} fps, pool {PresetCount} presets, current \"{CurrentPresetName}\"");

            // One-shot GL environment record (WP K / defect triage): libprojectM 4.1.8 is a
            // shader renderer (embedded #version 330/300 sources) — the live GL version decides
            // whether the shader pipeline can run at all.
            _log($"MilkDrop GL: {PtrToAnsi(ProjectM.glGetString(ProjectM.GL_VERSION))} | " +
                 $"{PtrToAnsi(ProjectM.glGetString(ProjectM.GL_RENDERER))} | {PtrToAnsi(ProjectM.glGetString(ProjectM.GL_VENDOR))}");
            if (ProjectM.GetClientRect(_hwnd, out ProjectM.RECT rc0) && ProjectM.GetWindowRect(_hwnd, out ProjectM.RECT wr0))
                _log($"MilkDrop window: client {rc0.Right - rc0.Left}x{rc0.Bottom - rc0.Top}, window {wr0.Right - wr0.Left}x{wr0.Bottom - wr0.Top}");
            _log($"MilkDrop window style: 0x{ProjectM.GetWindowLong(_hwnd, ProjectM.GWL_STYLE):X8}, ex-style: 0x{ProjectM.GetWindowLong(_hwnd, ProjectM.GWL_EXSTYLE):X8}");
            ProjectM.projectm_get_window_size(_pm, out UIntPtr pmW, out UIntPtr pmH);
            _log($"MilkDrop projectM window size: {pmW}x{pmH}");

            _running = true;
            _ready = true;

            var pace = Stopwatch.StartNew();
            var left = new float[2048];
            var right = new float[2048];
            var interleaved = new float[4096];
            var piece = new float[(int)576 * 2];
            int frame = 0;
            while (_running)
            {
                DrainCommands();

                // --- audio: position-based window from the tap, chunked <= maxSamples ---
                int rate = _tap.SampleRate > 0 ? _tap.SampleRate : 44100;
                int want = Math.Max(1, rate / TargetFps);
                if (want > left.Length)
                {
                    Array.Resize(ref left, want);
                    Array.Resize(ref right, want);
                    Array.Resize(ref interleaved, want * 2);
                }
                bool got = _playing && _tap.Read(left, right, true); // arrays are sized to `want`: Read fills up to Length
                uint maxSamples = ProjectM.projectm_pcm_get_max_samples();
                if (maxSamples == 0) maxSamples = 576;
                if ((long)maxSamples * 2 > piece.Length) Array.Resize(ref piece, (int)maxSamples * 2);
                for (int i = 0; i < want; i++)
                {
                    interleaved[i * 2] = got ? left[i] : 0f;
                    interleaved[i * 2 + 1] = got ? right[i] : 0f;
                }
                int sent = 0;
                while (sent < want)
                {
                    int chunk = (int)Math.Min(maxSamples, want - sent);
                    Buffer.BlockCopy(interleaved, sent * 8, piece, 0, chunk * 8);
                    ProjectM.projectm_pcm_add_float(_pm, piece, (uint)chunk, 2); // reads chunk*2 floats
                    sent += chunk;
                }

                // --- render to the default framebuffer (projectM 4.1.8 renders ONLY to FB 0 —
                // its final pass ignores any other bound FBO, verified 2026-12-26) ---
                ProjectM.glViewport(0, 0, _frontW, _frontH);
                ProjectM.glClearColor(0f, 0f, 0f, 1f);
                ProjectM.glClear(ProjectM.GL_COLOR_BUFFER_BIT);
                ProjectM.projectm_opengl_render_frame(_pm);
                int gle = ProjectM.glGetError();
                if (gle != 0) { Fail($"GL error 0x{gle:X4} during render"); return; }

                // --- readback (bind FBO 0 first: projectM leaves ping-pong FBOs bound — PoC #4) ---
                _bindFbo(ProjectM.GL_FRAMEBUFFER, 0);
                gle = ProjectM.glGetError();
                if (gle != 0) { Fail($"GL error 0x{gle:X4} before readback"); return; }
                ProjectM.glReadPixels(0, 0, _frontW, _frontH,
                    ProjectM.GL_RGBA, ProjectM.GL_UNSIGNED_BYTE, _readBuf);
                PublishFrame();

                // One-shot triage: row-band mean luma of the RAW readback (GL order, row 0 =
                // bottom), logged at frame 2. On this ARM64 driver the real-data region covers
                // only the bottom quarter of the frame (driver surface defect, WP D triage) —
                // expected: bottom band = content, upper bands = black (2nd+ engine).
                if (frame == 2 && _frontH > 0)
                {
                    unsafe
                    {
                        byte* p = (byte*)_readBuf;
                        double[] band = new double[4];
                        int[] bandN = new int[4];
                        for (int y = 0; y < _frontH; y++)
                        {
                            int b = Math.Min(3, y * 4 / Math.Max(1, _frontH));
                            byte* row = p + (long)y * _frontW * 4;
                            for (int x = 0; x < _frontW; x++)
                            {
                                band[b] += (row[x * 4] + row[x * 4 + 1] + row[x * 4 + 2]) / 3.0;
                                bandN[b]++;
                            }
                        }
                        string bands = string.Join(", ", Enumerable.Range(0, 4)
                            .Select(i => $"GLrows{(_frontH * i / 4)}-{(_frontH * (i + 1) / 4 - 1)}:{(bandN[i] > 0 ? band[i] / bandN[i] : 0):F1}"));
                        _log($"MilkDrop readback bands (mean luma): {bands}");
                    }
                }

                // --- pacing ---
                frame++;
                double late = frame * FrameMs - pace.Elapsed.TotalMilliseconds;
                if (late > 1) Thread.Sleep((int)late);
            }
        }
        catch (Exception ex)
        {
            Fail("engine loop crashed: " + ex);
        }
        finally
        {
            CleanupGl();
            _ready = false;
        }
    }

    private void PublishFrame()
    {
        int len = _frontW * _frontH * 4;
        lock (_publishGate)
        {
            if (_front.Length < len) _front = new byte[len];
            Marshal.Copy(_readBuf, _front, 0, len);
        }
    }

    private void DrainCommands()
    {
        while (true)
        {
            Action? cmd = null;
            lock (_gate) { if (_commands.Count > 0) cmd = _commands.Dequeue(); }
            if (cmd == null) return;
            try { cmd(); }
            catch (Exception ex) { _log("MilkDrop command failed: " + ex.Message); }
        }
    }

    private void ApplyPresetState()
    {
        if (_pm == IntPtr.Zero) return;
        ProjectM.projectm_set_preset_locked(_pm, !_autoRotate);
    }

    private void LoadCurrentPreset(int? previousIndex = null)
    {
        if (_pm == IntPtr.Zero) return;
        var pool = _pool;
        if (pool == null || pool.Count == 0) return;
        int idx = ((_presetIndex % pool.Count) + pool.Count) % pool.Count;
        // The position the caller came from — callers that mutate _presetIndex before calling
        // pass it explicitly, so the write-back event fires on any real position change.
        int before = previousIndex ?? _presetIndex;
        _presetIndex = idx;
        var preset = pool.At(idx);
        if (preset == null) return;
        try
        {
            // PoC #5: the duration is sampled at load — set it before every load.
            ProjectM.projectm_set_preset_duration(_pm, PresetDurationSeconds);
            // First load is hard; later loads fade softly (Android reference behaviour). Load
            // errors are silent in 4.1.8 (PoC #8): a bad preset simply keeps the previous look.
            ProjectM.projectm_load_preset_data(_pm, preset.Data, smooth: _loadedAny);
            _loadedAny = true;
            CurrentPresetName = preset.Name;
            _log($"MilkDrop preset [{idx + 1}/{pool.Count}]: {preset.Name}");
        }
        catch (Exception ex)
        {
            _log($"MilkDrop preset load failed ({preset.Name}): {ex.Message}");
        }
        // PoC #6 contract: loading the next preset resets projectM's change-notified flag; the
        // host mirrors the normalised index into the persisted state.
        if (_presetIndex != before) PresetAdvanced?.Invoke(_presetIndex);
    }

    private void RefreshPoolCore()
    {
        _pool = MilkDropPresetPool.Load(
            MilkDropPresetPool.BundledDirectory,
            MilkDropPresetPool.UserPresetDirectory);
        _poolCount = _pool.Count;
        if (_pool.Count > 0) _presetIndex = ((_presetIndex % _pool.Count) + _pool.Count) % _pool.Count;
        LoadCurrentPreset();
        _log($"MilkDrop pool refreshed: {PresetCount} presets, current \"{CurrentPresetName}\"");
    }

    private void RandomPresetCore()
    {
        var pool = _pool;
        if (pool == null || pool.Count == 0) return;
        if (pool.Count > 1)
        {
            int current = ((_presetIndex % pool.Count) + pool.Count) % pool.Count;
            int next;
            do { next = Random.Shared.Next(pool.Count); } while (next == current);
            _presetIndex = next;
            LoadCurrentPreset(current);
        }
        else LoadCurrentPreset();
    }

    private void Resize(int w, int h)
    {
        if (_pm == IntPtr.Zero) return;
        // The GL surface IS the hidden window's client area: projectm_set_window_size alone
        // leaves the surface stale (live smoke caught a dead panel after a mid-playback
        // resize). Grow/shrink the window so the client matches the request exactly.
        if (_hwnd != IntPtr.Zero)
        {
            int targetW = w, targetH = h;
            ProjectM.GetClientRect(_hwnd, out ProjectM.RECT rc);
            int cw = rc.Right - rc.Left, chh = rc.Bottom - rc.Top;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ProjectM.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, targetW, targetH,
                    ProjectM.SWP_NOMOVE | ProjectM.SWP_NOZORDER | ProjectM.SWP_NOACTIVATE);
                ProjectM.GetClientRect(_hwnd, out rc);
                cw = rc.Right - rc.Left;
                chh = rc.Bottom - rc.Top;
                if (cw == targetW && chh == targetH) break;
                targetW += targetW - cw;
                targetH += targetH - chh;
                if (targetW <= 0 || targetH <= 0) { _log($"MilkDrop resize degenerated at {targetW}x{targetH}"); break; }
            }
            ProjectM.GetClientRect(_hwnd, out rc);
            if (rc.Right - rc.Left != targetW || rc.Bottom - rc.Top != targetH)
                _log($"MilkDrop resize: client {rc.Right - rc.Left}x{rc.Bottom - rc.Top} != requested {targetW}x{targetH}");
        }
        ProjectM.projectm_set_window_size(_pm, (UIntPtr)w, (UIntPtr)h);
        AllocateBuffers(w, h);
        _log($"MilkDrop engine resized to {w}x{h}");
    }

    // ------------------------------------------------------------------ FB0 surface-scale probe (WP D option d)

    /// <summary>
    /// One-shot measurement of the default framebuffer's actual render size (no direct GL query
    /// exists for FB0). Empirical recipe, verified on the target ICD 2026-12-26 (probe harness
    /// cell matrix — scratch fb0-probe/fb0-probe2): a 4x fixed-function warmup (clear + quadrant
    /// quads + read + swap) makes raster writes readable on the defective surface, after which a
    /// full-frame known-colour glDrawPixels + wglSwapBuffers + glReadPixels yields a row-coverage
    /// measurement of the surface. On the ARM64 NVIDIA ICD (component 621.14) the measured
    /// vertical coverage is 0.249-0.250 (1/4 per axis — fix round E0-E4 root cause, confirmed at
    /// both 624x321 and the app's 596x692 engine window); a healthy driver measures ~1.0.
    /// The engine itself never swaps; the single probe swap targets the hidden off-screen window
    /// and was verified not to disturb projectM's subsequent rendering (harness cell N).
    /// Returns true when the engine should continue — healthy OR inconclusive: a false latch
    /// loses MILKDROP entirely, so ambiguity/borderline/measurement-failure never fails the
    /// engine (owner decision (d) + task §4.1(e)). Returns false when the defect was detected
    /// (Fail already called — the host visual latches the panel to Iris for the session).
    /// Cost: one-shot at engine init (5 readbacks + one analysis pass, well under 100 ms).
    /// </summary>
    private bool ProbeSurfaceScale(int w, int h)
    {
        const byte ProbeR = 0, ProbeG = 255, ProbeB = 0; // known colour: full-frame green fill
        const int Tolerance = 10;                        // per-channel match tolerance
        var probe = Stopwatch.StartNew();
        IntPtr buf = Marshal.AllocHGlobal(w * h * 4);
        try
        {
            // Ortho projection for the warmup quads (reset to identity after the probe;
            // projectM manages its own matrix state per frame regardless).
            ProjectM.glMatrixMode(ProjectM.GL_PROJECTION);
            ProjectM.glLoadIdentity();
            ProjectM.glOrtho(0, w, 0, h, -1, 1);
            ProjectM.glMatrixMode(ProjectM.GL_MODELVIEW);
            ProjectM.glLoadIdentity();

            // Warmup: 4x (cyan clear + quadrant quads + flush + read + swap). Part of the proven
            // recipe: without it, raster writes are not readable on the defective surface
            // (harness cells D/E/J vs F/G). Warmup GL errors are informational only — the probe
            // readback + coverage analysis below are authoritative.
            for (int i = 0; i < 4; i++)
            {
                ProjectM.glViewport(0, 0, w, h);
                ProjectM.glClearColor(0f, 1f, 1f, 1f);
                ProjectM.glClear(ProjectM.GL_COLOR_BUFFER_BIT);
                DrawWarmupQuads(w, h);
                ProjectM.glFlush();
                ProjectM.glReadPixels(0, 0, w, h, ProjectM.GL_RGBA, ProjectM.GL_UNSIGNED_BYTE, buf);
                ProjectM.wglSwapBuffers(_hdc);
            }
            int drained = DrainGlErrors();
            if (drained != 0) _log($"MilkDrop surface probe: warmup drained GL error 0x{drained:X4} (informational)");

            // Probe: black clear + full-frame green raster fill + swap + zeroed readback.
            ProjectM.glViewport(0, 0, w, h);
            ProjectM.glClearColor(0f, 0f, 0f, 1f);
            ProjectM.glClear(ProjectM.GL_COLOR_BUFFER_BIT);
            FillUnmanaged(buf, w, h, ProbeR, ProbeG, ProbeB);
            ProjectM.glRasterPos2f(0f, 0f);
            ProjectM.glDrawPixels(w, h, ProjectM.GL_RGBA, ProjectM.GL_UNSIGNED_BYTE, buf);
            int drawErr = ProjectM.glGetError();
            ProjectM.glFlush();
            ProjectM.wglSwapBuffers(_hdc);
            // Clean the buffer before the probe read: if the read returns nothing, stale warmup
            // residue (which includes a green quad quadrant) must not fake coverage. Native
            // memset via Span.Clear — a per-byte Marshal loop cost ~1.5 s at 596x692.
            unsafe { new Span<byte>((void*)buf, w * h * 4).Clear(); }
            ProjectM.glReadPixels(0, 0, w, h, ProjectM.GL_RGBA, ProjectM.GL_UNSIGNED_BYTE, buf);
            int readErr = ProjectM.glGetError();

            // Reset the matrices the warmup left behind.
            ProjectM.glMatrixMode(ProjectM.GL_PROJECTION);
            ProjectM.glLoadIdentity();
            ProjectM.glMatrixMode(ProjectM.GL_MODELVIEW);
            ProjectM.glLoadIdentity();

            if (drawErr != 0 || readErr != 0)
            {
                _log($"MilkDrop surface probe: GL error draw=0x{drawErr:X4} read=0x{readErr:X4} — measurement inconclusive; MILKDROP kept (no latch)");
                return true;
            }

            byte[] frame = new byte[w * h * 4];
            Marshal.Copy(buf, frame, 0, frame.Length);
            var coverage = MilkDropSurfaceProbe.AnalyzeCoverage(frame, w, h, ProbeR, ProbeG, ProbeB, Tolerance);
            var verdict = MilkDropSurfaceProbe.Decide(true, w, h, coverage, null, out _, out string detail);
            probe.Stop();
            switch (verdict)
            {
                case MilkDropSurfaceVerdict.Healthy:
                    _log($"MilkDrop surface probe ({probe.ElapsedMilliseconds} ms): " + detail + " — MILKDROP enabled");
                    return true;
                case MilkDropSurfaceVerdict.Defective:
                    Fail($"[{probe.ElapsedMilliseconds} ms] " + detail); // host visual surfaces this as GpuUnavailableException -> panel latches to Iris
                    return false;
                default:
                    _log($"MilkDrop surface probe ({probe.ElapsedMilliseconds} ms): " + detail);
                    return true;
            }
        }
        catch (Exception ex)
        {
            // A probe failure must never kill the engine or latch the panel (prefer keeping
            // MILKDROP over a false latch — task §4.1(e)).
            _log("MilkDrop surface probe failed: " + ex.Message + " — MILKDROP kept (no latch)");
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void DrawWarmupQuads(int w, int h)
    {
        int hw = w / 2, hh = h / 2;
        ProjectM.glBegin(ProjectM.GL_QUADS);
        ProjectM.glColor3f(1f, 0f, 0f); ProjectM.glVertex2f(0, 0); ProjectM.glVertex2f(hw, 0); ProjectM.glVertex2f(hw, hh); ProjectM.glVertex2f(0, hh);
        ProjectM.glColor3f(0f, 1f, 0f); ProjectM.glVertex2f(hw, 0); ProjectM.glVertex2f(w, 0); ProjectM.glVertex2f(w, hh); ProjectM.glVertex2f(hw, hh);
        ProjectM.glColor3f(0f, 0f, 1f); ProjectM.glVertex2f(0, hh); ProjectM.glVertex2f(hw, hh); ProjectM.glVertex2f(hw, h); ProjectM.glVertex2f(0, h);
        ProjectM.glColor3f(1f, 1f, 0f); ProjectM.glVertex2f(hw, hh); ProjectM.glVertex2f(w, hh); ProjectM.glVertex2f(w, h); ProjectM.glVertex2f(hw, h);
        ProjectM.glEnd();
    }

    private static void FillUnmanaged(IntPtr buf, int w, int h, byte r, byte g, byte b)
    {
        unsafe
        {
            byte* p = (byte*)buf;
            for (int i = 0; i < w * h; i++) { p[i * 4] = r; p[i * 4 + 1] = g; p[i * 4 + 2] = b; p[i * 4 + 3] = 255; }
        }
    }

    /// <summary>Drains pending GL errors; returns the last one seen (0 when clean).</summary>
    private static int DrainGlErrors()
    {
        int last = 0;
        while (true)
        {
            int e = ProjectM.glGetError();
            if (e == 0) return last;
            last = e;
        }
    }

    // ------------------------------------------------------------------ GL/window lifecycle (render thread)

    private bool CreateGlWindow(int wantW, int wantH, out int glW, out int glH)
    {
        glW = wantW;
        glH = wantH;
        _className = "RetroAmpMilkDropWindow";
        var wc = new ProjectM.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<ProjectM.WNDCLASSEXW>(),
            hInstance = ProjectM.GetModuleHandle(null),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcStub),
            lpszClassName = _className,
        };
        ushort atom = ProjectM.RegisterClassExW(ref wc);
        if (atom == 0 && Marshal.GetLastWin32Error() != 1410) // 1410 = class already exists (engine re-started)
        {
            Fail($"RegisterClassExW failed (gle={Marshal.GetLastWin32Error()})");
            return false;
        }

        int w = wantW, h = wantH;
        // WS_EX_TOOLWINDOW: the engine window is a hidden GL render surface (never shown — see
        // below); the tool-window style keeps it out of the taskbar and Alt-Tab should anything
        // ever force-show it.
        _hwnd = ProjectM.CreateWindowExW(ProjectM.WS_EX_TOOLWINDOW, _className, "", 0, 0, 0, w, h, IntPtr.Zero, IntPtr.Zero, ProjectM.GetModuleHandle(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            Fail($"CreateWindowExW failed (gle={Marshal.GetLastWin32Error()})");
            return false;
        }
        // This desktop injects WS_CAPTION|WS_CLIPSIBLINGS into style-0 top-level windows (observed
        // via GetWindowLong, 2026-12-26: 0x04C00000 on top of WS_VISIBLE). Forcing the window
        // frameless (WS_POPUP) right after creation removes that chrome; SWP_FRAMECHANGED
        // applies it at once. (It does NOT affect the driver's surface sizing — see triage.)
        ProjectM.SetWindowLong(_hwnd, ProjectM.GWL_STYLE, unchecked((int)ProjectM.WS_POPUP));
        ProjectM.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            ProjectM.SWP_NOMOVE | ProjectM.SWP_NOSIZE | ProjectM.SWP_NOZORDER | ProjectM.SWP_NOACTIVATE | ProjectM.SWP_FRAMECHANGED);
        ProjectM.UpdateWindow(_hwnd); // synchronous layout: make the client measurement below exact
        ProjectM.GetClientRect(_hwnd, out ProjectM.RECT rc);
        int cw = rc.Right - rc.Left, chh = rc.Bottom - rc.Top;
        // Frameless (WS_POPUP) windows should measure client == window immediately; the loop is
        // a safety net (and converges any residual chrome the desktop injects). Adjust the SAME
        // window via SetWindowPos — destroying and recreating it corrupted the GL surface of the
        // first engine instance on this driver (WP D triage).
        for (int attempt = 0; attempt < 3 && (cw != w || chh != h); attempt++)
        {
            _log($"MilkDrop window: client {cw}x{chh} != {w}x{h}; adjusting");
            w += w - cw;
            h += h - chh;
            if (w <= 0 || h <= 0) { Fail("MilkDrop window size adjustment degenerated"); return false; }
            ProjectM.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, w, h,
                ProjectM.SWP_NOMOVE | ProjectM.SWP_NOZORDER | ProjectM.SWP_NOACTIVATE);
            ProjectM.UpdateWindow(_hwnd);
            ProjectM.GetClientRect(_hwnd, out rc);
            cw = rc.Right - rc.Left;
            chh = rc.Bottom - rc.Top;
        }
        if (cw != w || chh != h)
        {
            Fail("MilkDrop window client size did not converge");
            return false;
        }
        // The engine window stays HIDDEN (created but never shown): it is a pure GL render
        // surface. An earlier triage build showed it off-screen (SW_SHOWNOACTIVATE) to test
        // surface sizing — that served no purpose (the driver mis-sizes the surface either way,
        // see WP D triage record) and a visible top-level window interferes with the app's
        // graceful close (WM_CLOSE no longer shuts the app down — observed 2026-12-26).
        ProjectM.SetWindowPos(_hwnd, IntPtr.Zero, -32000, -32000, 0, 0,
            ProjectM.SWP_NOSIZE | ProjectM.SWP_NOZORDER | ProjectM.SWP_NOACTIVATE);
        return true;
    }

    private bool CreateGlContext(out int glew)
    {
        glew = -1;
        _hdc = ProjectM.GetDC(_hwnd);
        if (_hdc == IntPtr.Zero) { Fail("GetDC failed"); return false; }
        var pfd = new ProjectM.PIXELFORMATDESCRIPTOR
        {
            nSize = (ushort)Marshal.SizeOf<ProjectM.PIXELFORMATDESCRIPTOR>(),
            nVersion = 1,
            dwFlags = ProjectM.PFD_DRAW_TO_WINDOW | ProjectM.PFD_SUPPORT_OPENGL, // TRIAGE: single-buffered (engine never swaps; testing PFD_DOUBLEBUFFER's effect on surface size)
            iPixelType = 2, // PFD_TYPE_RGBA
            cColorBits = 32,
            cDepthBits = 24,
            cStencilBits = 8,
            cAccumBits = 0,
        };
        int fmt = ProjectM.ChoosePixelFormat(_hdc, ref pfd);
        if (fmt == 0 || !ProjectM.SetPixelFormat(_hdc, fmt, ref pfd)) { Fail("SetPixelFormat failed"); return false; }
        // WP D triage: the legacy wglCreateContext path gets a GL surface sized 1/4 x 1/4 of the
        // client rect on this ARM64 driver (render/clear clipped to the bottom quarter, readback
        // wraps horizontally). wglCreateContextAttribsARB (modern creation) may take the correct
        // surface path; fall back to legacy when unavailable.
        var createAttribs = ProjectM.GetGl<ProjectM.CreateContextAttribsDel>("wglCreateContextAttribsARB");
        _glrc = IntPtr.Zero;
        bool usedAttribs = false;
        if (createAttribs != null)
        {
            int[] attribs =
            {
                ProjectM.WGL_CONTEXT_MAJOR_VERSION, 4,
                ProjectM.WGL_CONTEXT_MINOR_VERSION, 6,
                ProjectM.WGL_CONTEXT_PROFILE_MASK, ProjectM.WGL_CONTEXT_COMPAT_PROFILE,
                0,
            };
            _glrc = createAttribs(_hdc, IntPtr.Zero, attribs);
            usedAttribs = _glrc != IntPtr.Zero;
        }
        if (_glrc == IntPtr.Zero) _glrc = ProjectM.wglCreateContext(_hdc);
        if (_glrc == IntPtr.Zero) { Fail($"GL context creation failed (gle={Marshal.GetLastWin32Error()})"); return false; }
        _log?.Invoke(usedAttribs ? "MilkDrop GL context: wglCreateContextAttribsARB 4.6 compat" : "MilkDrop GL context: legacy wglCreateContext");
        if (!ProjectM.wglMakeCurrent(_hdc, _glrc)) { Fail($"wglMakeCurrent failed (gle={Marshal.GetLastWin32Error()})"); return false; }
        glew = ProjectM.glewInit(); // MUST precede projectm_create (PoC requirement #1)
        if (glew != 0) { Fail($"glewInit failed (0x{glew:X})"); return false; }
        return true;
    }

    private void AllocateBuffers(int w, int h)
    {
        int len = w * h * 4;
        if (_readBuf != IntPtr.Zero && _frontW == w && _frontH == h) return;
        if (_readBuf != IntPtr.Zero) Marshal.FreeHGlobal(_readBuf);
        _readBuf = Marshal.AllocHGlobal(len);
        lock (_publishGate)
        {
            // p6: publish the size and the buffer atomically — the UI side (CopyTo/Render) must
            // never observe a new _frontW/_frontH paired with the old _front (one stale frame on resize).
            _frontW = w;
            _frontH = h;
            _front = new byte[len];
        }
        RecreateRenderFbo(); // the offscreen target must match the frame size (also on resize)
    }

    /// <summary>(Re)creates the offscreen FBO+texture the engine renders to and reads back from.
    /// Called from AllocateBuffers on first setup and on every resize.</summary>
    private void RecreateRenderFbo()
    {
        DeleteRenderFbo();
        if (_frontW <= 0 || _frontH <= 0) return;
        var genFbo = ProjectM.GetGl<ProjectM.GenFramebuffersDel>("glGenFramebuffers");
        var fboTex = ProjectM.GetGl<ProjectM.FramebufferTexture2DDel>("glFramebufferTexture2D");
        ProjectM.BindFramebufferDel? bind = _bindFbo;
        // The FBO target is currently UNUSED for rendering (projectM 4.1.8 renders only to
        // FB 0 — verified 2026-12-26, own-FBO readback is all-black); it is kept as documented
        // infrastructure for a future renderer change. Setup problems are therefore logged,
        // never fatal — the engine renders to FB 0 regardless.
        if (genFbo == null || fboTex == null || bind == null) { _log("MilkDrop render-FBO setup unavailable (non-fatal; rendering uses FB 0)"); return; }
        uint[] tex = new uint[1];
        ProjectM.glGenTextures(1, tex);
        _tex = tex[0];
        ProjectM.glBindTexture(ProjectM.GL_TEXTURE_2D, _tex);
        ProjectM.glTexImage2D(ProjectM.GL_TEXTURE_2D, 0, (int)ProjectM.GL_RGBA8, _frontW, _frontH, 0,
            ProjectM.GL_RGBA, ProjectM.GL_UNSIGNED_BYTE, IntPtr.Zero);
        uint[] fbo = new uint[1];
        genFbo(1, fbo);
        _fbo = fbo[0];
        bind(ProjectM.GL_FRAMEBUFFER, _fbo);
        fboTex(ProjectM.GL_FRAMEBUFFER, ProjectM.GL_COLOR_ATTACHMENT0, ProjectM.GL_TEXTURE_2D, _tex, 0);
        int gle = ProjectM.glGetError();
        if (gle != 0 || _fbo == 0 || _tex == 0) _log($"MilkDrop render-FBO creation failed (gle=0x{gle:X4}) — non-fatal; rendering uses FB 0");
    }

    private void DeleteRenderFbo()
    {
        if (_fbo != 0)
        {
            var del = ProjectM.GetGl<ProjectM.DeleteFramebuffersDel>("glDeleteFramebuffers");
            del?.Invoke(1, new[] { _fbo });
            _fbo = 0;
        }
        if (_tex != 0)
        {
            ProjectM.glDeleteTextures(1, new[] { _tex });
            _tex = 0;
        }
    }

    private void RegisterCallbacks()
    {
        _requestedDel = (hardCut, userData) =>
        {
            // Runs on the render thread: reentrant preset load is proven safe (PoC).
            // Auto-rotation advances the pool; locked mode never receives requests.
            try
            {
                lock (_gate)
                {
                    if (!_autoRotate || _pool == null || _pool.Count == 0) return;
                    int prev = _presetIndex;
                    _presetIndex++;
                    LoadCurrentPreset(prev);
                }
                _log($"MilkDrop auto-rotation{(hardCut ? " (beat)" : "")}: now \"{CurrentPresetName}\"");
            }
            catch (Exception ex) { _log("MilkDrop auto-rotation failed: " + ex.Message); }
        };
        _failedDel = (filename, message, userData) =>
            _log($"MilkDrop preset switch failed: {PtrToAnsi(filename)}");
        ProjectM.projectm_set_preset_switch_requested_event_callback(_pm, _requestedDel, IntPtr.Zero);
        ProjectM.projectm_set_preset_switch_failed_event_callback(_pm, _failedDel, IntPtr.Zero);
    }

    // ------------------------------------------------------------------ driver surface workaround

    private static bool s_preInitDone;

    /// <summary>
    /// Runs a full throwaway MilkDropEngine lifecycle — own render thread, ~400 ms of real
    /// paced frames, then shutdown+dispose — before the first real engine of the process.
    /// THIS exact recipe is what empirically absorbs the ARM64 NVIDIA ICD surface defect:
    /// without it, the first GL engine cycle of the process gets a mis-sized surface —
    /// render/clear reach only the bottom quarter and readback above that region returns
    /// deterministic garbage (WP D triage, 2026-12-26; the same band is present in the
    /// 2026-12-17 PoC frames, masked there by zero-filled buffers). With it, every engine in
    /// the process renders clean.
    /// CRITICAL: the cycle must be orchestrated from OUTSIDE the engine's render thread (host
    /// activation thread) — the identical cycle orchestrated from inside the render thread that
    /// hosts the real engine does NOT absorb the defect (verified A/B, 2026-12-26).
    /// Blocking: ~0.5 s once per process on the calling (host activation) thread.
    /// </summary>
    public static void RunPreInitOnce(int width, int height, Action<string>? log)
    {
        if (s_preInitDone) return;
        s_preInitDone = true;
        // surfaceProbe: false — the dummy must complete the proven ~400 ms paced-frame recipe
        // (an early probe failure would truncate it and risk the defect not being absorbed);
        // the probe only makes sense on the real engine's context anyway.
        var dummy = new MilkDropEngine(new SilentTap(), msg => log?.Invoke("[pre-init] " + msg), surfaceProbe: false);
        try
        {
            dummy.Configure(0, autoRotate: false);
            dummy.Playing = true;
            dummy.Start(width, height);
            var sw = Stopwatch.StartNew();
            while (!dummy.IsReady && !dummy.IsFailed && sw.ElapsedMilliseconds < 5000) Thread.Sleep(20);
            if (dummy.IsReady)
            {
                Thread.Sleep(400); // real paced frames — part of the proven recipe
            }
            // A dummy failure is not fatal here: the real engine reports its own failure
            // (fault isolation stays untouched).
        }
        finally
        {
            dummy.Shutdown();
            dummy.Dispose();
        }
        log?.Invoke("MilkDrop pre-init engine cycle done (driver surface workaround)");
    }

    /// <summary>Zeros-fed tap for the pre-init engine (no audio device involved).</summary>
    private sealed class SilentTap : IAudioTap
    {
        public int SampleRate => 44100;
        public bool Read(float[] outL, float[] outR, bool playing)
        {
            Array.Clear(outL, 0, outL.Length);
            Array.Clear(outR, 0, outR.Length);
            return true;
        }
    }

    private void CleanupGl()
    {
        try
        {
            if (_pm != IntPtr.Zero) { ProjectM.projectm_destroy(_pm); _pm = IntPtr.Zero; }
        }
        catch (Exception ex) { _log("projectm_destroy failed: " + ex.Message); }
        DeleteRenderFbo(); // context still current here
        try
        {
            if (_glrc != IntPtr.Zero)
            {
                ProjectM.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                ProjectM.wglDeleteContext(_glrc);
                _glrc = IntPtr.Zero;
            }
            if (_hwnd != IntPtr.Zero)
            {
                ProjectM.ReleaseDC(_hwnd, _hdc);
                ProjectM.DestroyWindow(_hwnd);
                _hwnd = _hdc = IntPtr.Zero;
            }
        }
        catch (Exception ex) { _log("GL cleanup failed: " + ex.Message); }
        if (_readBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_readBuf); _readBuf = IntPtr.Zero; }
    }

    private void Fail(string reason)
    {
        if (_failed) return;
        _failed = true;
        Failure = reason;
        _running = false;
        _log("MilkDrop engine failed: " + reason);
    }

    private static string PtrToAnsi(IntPtr ptr) =>
        ptr == IntPtr.Zero ? "" : (Marshal.PtrToStringAnsi(ptr) ?? "");
}