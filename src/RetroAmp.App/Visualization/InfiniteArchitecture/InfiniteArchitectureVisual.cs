using RetroAmp.Core;
using Veldrid;

namespace RetroAmp.App.Visualization;

/// <summary>
/// "INFINITE ARCHITECTURE" — a RetroAmp Original visualization (WP G): an endless abstract
/// architectural corridor rendered full-frame offscreen (Veldrid/D3D11 — the same proven path as
/// AURORA, Crystal Nexus, Liquid Chromium and Event Horizon; it bypasses the WGL/default-
/// framebuffer defect that blocks MilkDrop on this machine). Raymarched ribbed modules of glass
/// and metal with luminous edges, strong perspective and a camera flight through gently warping
/// «impossible» space — the musical disturbances (bass breath, midrange bend, treble edges, beat
/// light pulse) ride the shared <see cref="Analyzer"/> envelopes. Three built-in looks share the
/// engine (see <see cref="InfiniteArchitectureVariantPool"/>): the signature «infinite
/// architecture», «glass cathedral» and «monolith drive».
///
/// The built-in variant pool plays the role the preset pool plays for MilkDrop Heritage, so this
/// visual implements <see cref="IPresetVisualization"/> alongside <see cref="IGpuVisualization"/>
/// and reuses the host's existing preset wiring/persistence ([ / ] step, R random, AUTO rotation,
/// persisted selection). Everything is driven from the shared <see cref="Analyzer"/> — no second
/// analysis path. Fault isolation per WP B policy: no D3D11 device surfaces as
/// <see cref="GpuUnavailableException"/> and the panel latches THIS mode to Iris (per-mode scope,
/// 3c26404); playback is never affected.
///
/// Rendering mirrors <see cref="CrystalNexusVisual"/>: B8_G8_R8_A8_UNorm offscreen target (BGRA
/// byte order so the host memcpies straight into an Avalonia Bgra32 bitmap), HLSL compiled by the
/// system d3dcompiler, fullscreen triangle via a vertex buffer, staging-texture readback, and
/// re-Init safety. The render loop is allocation-free (uniforms + band downsample into
/// pre-allocated buffers).
/// </summary>
public sealed class InfiniteArchitectureVisual : IGpuVisualization, IPresetVisualization
{
    private GpuBackend? _backend;
    private int _w = -1, _h = -1;

    private Texture? _rt;
    private Texture? _staging;
    private Framebuffer? _fb;
    private Pipeline? _pipeline;
    private DeviceBuffer? _vb;
    private DeviceBuffer? _uniforms;
    private ResourceLayout? _layout;
    private ResourceSet? _resourceSet;
    private Shader? _vs;
    private Shader? _ps;

    // 8 float4 uniforms: time/bass/level/treble | beat/aspect/variant/mid | bands 0-15 |
    // beatAge/drive/dolly/twist | edgeGlow/kick.
    private readonly float[] _uniformData = new float[32];
    private readonly float[] _bands = new float[InfiniteArchitectureAudio.ShaderBandCount];

    private readonly InfiniteArchitectureVariantPool _pool = new();

    // Frame-to-frame animation state (the shader is otherwise stateless).
    private int _lastBeatCount;
    private long _beatTimeNs;
    private float _drive;

    public string Id => "infinite-architecture";
    public string Name => Strings.VisModes.Length > Settings.VisModeInfiniteArchitecture
        ? Strings.VisModes[Settings.VisModeInfiniteArchitecture]
        : "INFINITE ARCHITECTURE";
    public VisualizationFamily Family => VisualizationFamily.RetroAmpOriginals;
    public string? Author => "RetroAmp Originals";

    public int FramebufferWidth => _w;
    public int FramebufferHeight => _h;

    // ---- IPresetVisualization (built-in variant pool) ----

    /// <summary>
    /// Attach the shared PCM source before Initialize. Infinite Architecture is driven by the
    /// shared <see cref="Analyzer"/> (VisualizationFrame.Analyzer), not raw PCM, so the tap is
    /// not retained; it is accepted for <see cref="IPresetVisualization"/> parity with MilkDrop
    /// and validated here so a mis-wired host fails loudly at activation.
    /// </summary>
    public void AttachSource(IAudioTap tap) => ArgumentNullException.ThrowIfNull(tap);

    /// <summary>Push the persisted variant selection + rotation flag (host calls on activation and
    /// whenever the owner changes it). No <see cref="PresetAdvanced"/> here: this is state flowing
    /// INTO the visual, not an engine-driven change (mirrors CrystalNexusVisual.PushState).</summary>
    public void PushState(int presetIndex, bool autoRotate) => _pool.PushState(presetIndex, autoRotate);

    /// <summary>Raised when the variant changes on its own (auto-rotation) or by user stepping /
    /// randomisation; the index is the normalised pool position. Fires on the render thread —
    /// subscribers must marshal.</summary>
    public event Action<int>? PresetAdvanced;

    /// <summary>Display name of the current variant (always set — the pool is built-in).</summary>
    public string CurrentPresetName => _pool.Current.Name;

    /// <summary>Step the variant selection by delta (wraps through the pool).</summary>
    public void StepPreset(int delta) { if (_pool.StepPreset(delta)) PresetAdvanced?.Invoke(_pool.Index); }

    /// <summary>Select a different variant at random (no-op with a single-variant pool).</summary>
    public void RandomPreset() { if (_pool.RandomPreset()) PresetAdvanced?.Invoke(_pool.Index); }

    /// <summary>Select the variant at <paramref name="index"/> (wraps through the pool).</summary>
    public void SelectPreset(int index) { if (_pool.SelectPreset(index)) PresetAdvanced?.Invoke(_pool.Index); }

    /// <summary>The variant pool is built-in (WP G has no user import — preset-library management
    /// is WP I), so there is nothing to rescan.</summary>
    public void RefreshPresets() { }

    // ---- IVisualization / IGpuVisualization ----

    public void Initialize(int widthPixels, int heightPixels, double dpiScale)
    {
        int w = Math.Clamp(widthPixels, 16, 3840);
        int h = Math.Clamp(heightPixels, 16, 2160);

        _backend ??= GpuBackend.Acquire(); // throws GpuUnavailableException when no D3D11 device
        if (_pipeline != null && _w == w && _h == h) return; // already sized

        // Resize vs first init: only the size-dependent surfaces are rebuilt on a resize. The
        // shaders, pipeline, buffers, layout and resource set are size-independent and cached —
        // recompiling HLSL on every resize tick froze the UI for seconds (owner bug report
        // 2026-12-28). The pipeline's output format is constant, so one pipeline stays valid
        // across framebuffers of any size (Veldrid/D3D11).
        bool firstInit = _pipeline == null;
        if (firstInit) DisposeAll(); // also clears any partial state from a failed earlier init
        else DisposeSurface();       // resize: drop only the old-sized surfaces
        _w = w;
        _h = h;

        var f = _backend.Factory;
        _rt = f.CreateTexture(new TextureDescription((uint)_w, (uint)_h, 1, 1, 1,
            PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget, TextureType.Texture2D));
        _staging = f.CreateTexture(new TextureDescription((uint)_w, (uint)_h, 1, 1, 1,
            PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Staging, TextureType.Texture2D));
        _fb = f.CreateFramebuffer(new FramebufferDescription(null, new[] { _rt }));

        if (!firstInit) return; // cached shaders/pipeline/buffers are size-independent — reuse

        _vs = _backend.CompileShader(ShaderStages.Vertex, InfiniteArchitectureShaders.Vertex, "VSMain");
        _ps = _backend.CompileShader(ShaderStages.Fragment, InfiniteArchitectureShaders.Fragment, "PSMain");

        // Fullscreen triangle (positions in clip space); standard VB — probe-verified requirement.
        _vb = f.CreateBuffer(new BufferDescription(48, BufferUsage.VertexBuffer));
        _backend.Device.UpdateBuffer(_vb, 0, new[]
        {
            new RgbaFloat(-1, -1, 0, 1), new RgbaFloat(3, -1, 0, 1), new RgbaFloat(-1, 3, 0, 1),
        });

        _uniforms = f.CreateBuffer(new BufferDescription((uint)(_uniformData.Length * 4),
            BufferUsage.Dynamic | BufferUsage.UniformBuffer));
        _layout = f.CreateResourceLayout(new ResourceLayoutDescription(new[]
        {
            new ResourceLayoutElementDescription("Params", ResourceKind.UniformBuffer, ShaderStages.Fragment),
        }));
        _resourceSet = f.CreateResourceSet(new ResourceSetDescription(_layout, _uniforms));

        var layoutDesc = new VertexLayoutDescription(new[]
        {
            new VertexElementDescription("pos", VertexElementSemantic.Position, VertexElementFormat.Float4),
        });
        _pipeline = f.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            new BlendStateDescription(new RgbaFloat(0, 0, 0, 0), new[]
            {
                new BlendAttachmentDescription(false, BlendFactor.One, BlendFactor.Zero, BlendFunction.Add,
                    BlendFactor.One, BlendFactor.Zero, BlendFunction.Add),
            }),
            new DepthStencilStateDescription(false, false, ComparisonKind.Never),
            new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid,
                FrontFace.CounterClockwise, depthClipEnabled: true, scissorTestEnabled: true),
            PrimitiveTopology.TriangleList,
            new ShaderSetDescription(new[] { layoutDesc }, new[] { _vs, _ps }),
            new[] { _layout }, // the pipeline must declare the layout its resource set binds
            new OutputDescription(null, new[] { new OutputAttachmentDescription(PixelFormat.B8_G8_R8_A8_UNorm) })));
    }

    public void RenderFrame(VisualizationFrame frame)
    {
        var backend = _backend;
        if (backend == null || _pipeline == null || _fb == null)
            throw new InvalidOperationException("Infinite Architecture is not initialised.");

        var a = frame.Analyzer;
        float time = (float)((frame.NowNs / 1_000_000L) % 3_600_000L) / 1000f; // wrap each hour

        // Audio envelopes from the shared Analyzer (no second analysis path).
        float bass = a.Bass;
        float level = a.Level;
        float treble = a.Treble;
        float beat = a.Beat;
        float mid = VisSpectrum.MidLevel(a);

        // Beat-driven light pulse age + kick + a smoothed drive (attack/release) for motion energy.
        if (a.BeatCount != _lastBeatCount) { _lastBeatCount = a.BeatCount; _beatTimeNs = frame.NowNs; }
        float beatAge = _beatTimeNs == 0 ? 3f
            : (float)Math.Clamp((frame.NowNs - _beatTimeNs) / 1e9, 0.0, 3.0);
        float kick = _beatTimeNs == 0 ? 0f
            : (float)Math.Exp(-(frame.NowNs - _beatTimeNs) / 2e8); // ~0.2 s time constant
        float driveTarget = InfiniteArchitectureAudio.DriveTarget(level, bass, beat);
        float driveK = 1f - MathF.Exp(-(float)(frame.DtSeconds * (driveTarget > _drive ? 10.0 : 2.5)));
        _drive += (driveTarget - _drive) * driveK;

        // Auto-rotation: the built-in pool advances like MilkDrop's preset pool; report the
        // new position so the host persists it.
        if (_pool.AdvanceRotation(frame.DtSeconds))
            PresetAdvanced?.Invoke(_pool.Index);

        VisSpectrum.DownsampleBands(a.Bands, _bands); // zero-allocation hot path

        _uniformData[0] = time;
        _uniformData[1] = bass;
        _uniformData[2] = level;
        _uniformData[3] = treble;
        _uniformData[4] = beat;
        _uniformData[5] = _h > 0 ? (float)_w / _h : 1f;
        _uniformData[6] = _pool.Current.ShaderMode;
        _uniformData[7] = mid;
        for (int i = 0; i < _bands.Length; i++) _uniformData[8 + i] = _bands[i];
        _uniformData[24] = beatAge;
        _uniformData[25] = _drive;
        _uniformData[26] = InfiniteArchitectureAudio.Dolly(bass);
        _uniformData[27] = InfiniteArchitectureAudio.Twist(mid, treble);
        _uniformData[28] = InfiniteArchitectureAudio.EdgeGlow(treble, beat);
        _uniformData[29] = kick;
        backend.Device.UpdateBuffer(_uniforms!, 0, _uniformData);

        using var cl = backend.Factory.CreateCommandList();
        cl.Begin();
        cl.SetPipeline(_pipeline);
        cl.SetFramebuffer(_fb);
        cl.SetViewport(0, new Viewport(0, 0, (uint)_w, (uint)_h, 0, 1));
        cl.SetFullScissorRect(0);
        cl.SetVertexBuffer(0, _vb!);
        cl.SetGraphicsResourceSet(0, _resourceSet!);
        cl.Draw(3);
        cl.End();
        backend.Device.SubmitCommands(cl);
    }

    public void ReadPixelsBgra(Span<byte> destination)
    {
        var backend = _backend;
        if (backend == null || _rt == null || _staging == null)
            throw new InvalidOperationException("Infinite Architecture is not initialised.");

        using (var cl = backend.Factory.CreateCommandList())
        {
            cl.Begin();
            cl.CopyTexture(_rt, _staging);
            cl.End();
            backend.Device.SubmitCommands(cl);
        }
        backend.Device.WaitForIdle();

        var mapped = backend.Device.Map(_staging, MapMode.Read);
        try
        {
            int rowBytes = _w * 4;
            int total = rowBytes * _h;
            if ((int)mapped.RowPitch == rowBytes)
            {
                CopyTo(destination, mapped.Data, 0, Math.Min(total, destination.Length));
            }
            else
            {
                int pitch = (int)mapped.RowPitch;
                int copy = Math.Min(rowBytes, destination.Length);
                for (int y = 0; y < _h; y++)
                {
                    int dstOff = y * rowBytes;
                    if (dstOff + copy > destination.Length) break;
                    CopyTo(destination.Slice(dstOff, copy), mapped.Data, y * pitch, copy);
                }
            }
        }
        finally
        {
            backend.Device.Unmap(mapped.Resource);
        }
    }

    private static unsafe void CopyTo(Span<byte> destination, IntPtr source, int sourceOffset, int length)
    {
        if (length <= 0) return;
        var src = new Span<byte>((void*)(source + sourceOffset), length);
        src.CopyTo(destination);
    }

    public void Shutdown() => DisposeAll();

    public void Dispose()
    {
        Shutdown();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Resize path: dispose ONLY the size-dependent resources (render target, staging texture,
    /// framebuffer). The cached size-independent resources (shaders, pipeline, buffers, layout,
    /// resource set) survive across resizes — see <see cref="Initialize"/>.
    /// </summary>
    private void DisposeSurface()
    {
        _fb?.Dispose(); _fb = null;
        _rt?.Dispose(); _rt = null;
        _staging?.Dispose(); _staging = null;
    }

    /// <summary>Full teardown (Shutdown/Dispose): everything including the cached
    /// size-independent resources, so a later Initialize starts from scratch.</summary>
    private void DisposeAll()
    {
        DisposeSurface();
        _pipeline?.Dispose(); _pipeline = null;
        _vb?.Dispose(); _vb = null;
        _uniforms?.Dispose(); _uniforms = null;
        _resourceSet?.Dispose(); _resourceSet = null;
        _layout?.Dispose(); _layout = null;
        _vs?.Dispose(); _vs = null;
        _ps?.Dispose(); _ps = null;
        _w = -1; _h = -1;
    }
}