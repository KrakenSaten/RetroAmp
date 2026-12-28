namespace RetroAmp.App.Visualization;

using System.Runtime.InteropServices;
using Avalonia.Media;
using RetroAmp.Core;
using Veldrid;

/// <summary>
/// "AURORA" — RetroAmp's first GPU-rendered original (WP B proof surface; WP F's Crystal Nexus
/// builds on the same host). A dark, atmospheric night sky with three drifting aurora curtains
/// driven by the live analysis: bass lifts the curtains, level widens and brightens them, treble
/// shifts the teal→violet hue balance, and registered beats flash the horizon.
///
/// Rendering: Veldrid/D3D11 offscreen into a B8_G8_R8_A8_UNorm target (BGRA byte order, so the
/// host can memcpy straight into an Avalonia Bgra32 bitmap), HLSL shaders compiled by the system
/// d3dcompiler. Fullscreen triangle via a vertex buffer (probe-verified: VB-less draws are
/// rejected by the Veldrid D3D11 backend).
/// </summary>
public sealed class AuroraVisual : IGpuVisualization
{
    private const string VsSource = """
struct VSIn { float4 pos : POSITION; };
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VSOut VSMain(VSIn i)
{
    VSOut o;
    o.pos = i.pos;
    o.uv = i.pos.xy * float2(0.5, -0.5) + 0.5;
    return o;
}
""";

    private const string PsSource = """
// Each D3D stage compiles separately: the shared input struct must be defined in both stages.
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

cbuffer Params : register(b0)
{
    float4 u0; // x = time (s), y = bass, z = level, w = treble
    float4 u1; // x = beat, y = aspect (w/h)
};

float hash12(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float4 PSMain(VSOut i) : SV_Target
{
    float2 uv = i.uv;
    float t = u0.x;
    float bass = u0.y;
    float level = u0.z;
    float treble = u0.w;
    float beat = u1.x;
    float aspect = u1.y;

    // Night-sky base, slightly brighter towards the horizon.
    float3 col = lerp(float3(0.030, 0.038, 0.070), float3(0.006, 0.009, 0.022), saturate(uv.y * 1.2));

    // Aurora curtains: three drifting sine bands, lifted by bass, widened by level.
    float3 glow = float3(0, 0, 0);
    float curtain = 0;
    for (int k = 0; k < 3; k++)
    {
        float fk = 1.0 + 0.65 * k;
        float phase = t * (0.22 + 0.11 * k) + 2.1 * k;
        float px = uv.x * aspect;
        float wave = sin(px * 2.1 * fk + phase) + 0.5 * sin(px * 4.6 * fk - phase * 1.31);
        float bandY = 0.34 + 0.09 * k + wave * (0.055 + 0.085 * bass);
        float d = (uv.y - bandY) / (0.085 + 0.05 * k + 0.06 * level);
        float a = exp(-d * d);
        curtain += a;
        float3 teal = float3(0.06, 0.52, 0.42);
        float3 violet = float3(0.34, 0.14, 0.58);
        glow += a * lerp(teal, violet, saturate(uv.y * 1.5 - 0.25 + 0.3 * treble));
    }
    col += glow * (0.30 + 0.45 * level) * (0.6 + 0.4 * curtain);

    // Faint static stars in the upper sky, gently twinkling.
    float star = hash12(floor(uv * float2(160.0 * aspect, 160.0)));
    star = step(0.9975, star) * (0.35 + 0.65 * sin(t * 2.0 + star * 90.0)) * saturate(1.0 - uv.y * 1.6);
    col += star * float3(0.7, 0.8, 0.9);

    // Beat: soft flash along the horizon.
    float hb = (uv.y - 0.94) * 10.0;
    col += beat * exp(-hb * hb) * float3(0.45, 0.70, 0.60) * 0.9;
    col += beat * 0.04;

    // Vignette + temporal 1/255 dither to avoid banding in the gradients.
    float2 v = uv - 0.5;
    col *= 1.0 - dot(v, v) * 0.85;
    col += (hash12(uv * 913.0 + frac(t)) - 0.5) * (1.0 / 255.0);

    return float4(saturate(col), 1.0);
}
""";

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

    private readonly float[] _uniformData = new float[8];

    public string Id => "aurora";
    public string Name => Strings.VisModes.Length > 3 ? Strings.VisModes[3] : "AURORA";
    public VisualizationFamily Family => VisualizationFamily.RetroAmpOriginals;
    public string? Author => "RetroAmp Originals";

    public int FramebufferWidth => _w;
    public int FramebufferHeight => _h;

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
        // NOTE: Aurora carries the identical defect to the four WP F/G wrappers named in the
        // task brief; the owner's report covers all GPU Original modes, so the fix is applied
        // here too with the same pattern.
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

        _vs = _backend.CompileShader(ShaderStages.Vertex, VsSource, "VSMain");
        _ps = _backend.CompileShader(ShaderStages.Fragment, PsSource, "PSMain");

        // Fullscreen triangle (positions in clip space); standard VB — probe-verified requirement.
        _vb = f.CreateBuffer(new BufferDescription(48, BufferUsage.VertexBuffer));
        _backend.Device.UpdateBuffer(_vb, 0, new[]
        {
            new RgbaFloat(-1, -1, 0, 1), new RgbaFloat(3, -1, 0, 1), new RgbaFloat(-1, 3, 0, 1),
        });

        _uniforms = f.CreateBuffer(new BufferDescription(32, BufferUsage.Dynamic | BufferUsage.UniformBuffer));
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
            throw new InvalidOperationException("Aurora is not initialised.");

        var a = frame.Analyzer;
        float time = (float)((frame.NowNs / 1_000_000L) % 3_600_000L) / 1000f; // wrap each hour
        _uniformData[0] = time;
        _uniformData[1] = a.Bass;
        _uniformData[2] = a.Level;
        _uniformData[3] = a.Treble;
        _uniformData[4] = a.Beat;
        _uniformData[5] = _h > 0 ? (float)_w / _h : 1f;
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
            throw new InvalidOperationException("Aurora is not initialised.");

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