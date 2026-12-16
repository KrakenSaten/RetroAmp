namespace RetroAmp.App.Visualization;

using System.Text;
using Veldrid;

/// <summary>
/// Process-wide Veldrid/D3D11 backend shared by all GPU visuals: one graphics device and resource
/// factory, created lazily on first use (and warmed up on a background thread at startup so the
/// one-time driver initialisation never blocks the UI thread). Verified on the target hardware
/// (Windows 11 ARM64, NVIDIA RTX Spark): device creation, HLSL compilation via the system
/// d3dcompiler, offscreen rendering and readback all work — see docs/M3_EXECUTION.md (WP B).
///
/// The backend is intentionally app-lifetime: disposing it while any visual is alive would crash
/// the process; the OS reclaims everything at exit.
/// </summary>
public sealed class GpuBackend
{
    private static GpuBackend? _shared;
    private static readonly object Gate = new();

    /// <summary>
    /// Acquire (creating on first call) the shared backend. Thread-safe; callers on any thread.
    /// Throws <see cref="GpuUnavailableException"/> when no D3D11 device can be created — hosts
    /// must fall back (Iris) rather than crash.
    /// </summary>
    public static GpuBackend Acquire()
    {
        lock (Gate)
        {
            if (_shared != null) return _shared;
            GraphicsDevice device;
            try
            {
                device = GraphicsDevice.CreateD3D11(new GraphicsDeviceOptions(debug: false));
            }
            catch (Exception ex)
            {
                throw new GpuUnavailableException("D3D11 device creation failed: " + ex.Message, ex);
            }
            _shared = new GpuBackend(device);
            return _shared;
        }
    }

    /// <summary>True once a backend exists (no creation attempt).</summary>
    public static bool IsReady => Volatile.Read(ref _shared) != null;

    public GraphicsDevice Device { get; }
    public ResourceFactory Factory { get; }

    private GpuBackend(GraphicsDevice device)
    {
        Device = device;
        Factory = device.ResourceFactory;
    }

    /// <summary>Compile HLSL source into a shader stage (D3D bytecode via the system d3dcompiler).</summary>
    public Shader CompileShader(ShaderStages stage, string source, string entryPoint) =>
        Factory.CreateShader(new ShaderDescription(stage, Encoding.UTF8.GetBytes(source), entryPoint));
}