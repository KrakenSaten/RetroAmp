using System.Runtime.InteropServices;

namespace RetroAmp.App.Visualization.MilkDrop;

/// <summary>
/// P/Invoke surface for libprojectM-4 (MSYS2 clangarm64 4.1.8, vendored in native/win-arm64)
/// plus the Win32/WGL/GL entry points the engine needs. Every signature, calling convention and
/// marshalling detail here was verified by the WP D proof-of-concept (2026-12-17) — see
/// docs/M3_EXECUTION.md ("PoC verification results") for the empirical requirements list.
/// Internal: the engine and visual are the only consumers.
/// </summary>
internal static class ProjectM
{
    public const string Lib = "libprojectM-4-4.dll";

    // ---------- libprojectM-4 ----------
    [DllImport(Lib)] public static extern IntPtr projectm_create();
    [DllImport(Lib)] public static extern void projectm_destroy(IntPtr instance);
    [DllImport(Lib)] public static extern void projectm_load_preset_data(IntPtr instance, byte[] data, [MarshalAs(UnmanagedType.I1)] bool smooth);
    [DllImport(Lib)] public static extern void projectm_load_preset_file(IntPtr instance, [MarshalAs(UnmanagedType.LPStr)] string filename, [MarshalAs(UnmanagedType.I1)] bool smooth);
    [DllImport(Lib)] public static extern IntPtr projectm_get_version_string();
    [DllImport(Lib)] public static extern void projectm_free_string(IntPtr s);
    [DllImport(Lib)] public static extern void projectm_set_window_size(IntPtr instance, UIntPtr width, UIntPtr height);
    [DllImport(Lib)] public static extern void projectm_get_window_size(IntPtr instance, out UIntPtr width, out UIntPtr height);
    [DllImport(Lib)] public static extern void projectm_pcm_add_float(IntPtr instance, float[] samples, uint countPerChannel, int channels);
    [DllImport(Lib)] public static extern uint projectm_pcm_get_max_samples();
    [DllImport(Lib)] public static extern void projectm_opengl_render_frame(IntPtr instance);
    [DllImport(Lib)] public static extern void projectm_set_fps(IntPtr instance, int fps);
    [DllImport(Lib)] public static extern void projectm_set_preset_locked(IntPtr instance, [MarshalAs(UnmanagedType.I1)] bool lockPreset);
    [DllImport(Lib)] public static extern void projectm_set_preset_duration(IntPtr instance, double seconds);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_enabled(IntPtr instance, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_sensitivity(IntPtr instance, double sensitivity);
    [DllImport(Lib)] public static extern void projectm_set_hard_cut_duration(IntPtr instance, double seconds);
    [DllImport(Lib)] public static extern void projectm_set_preset_switch_requested_event_callback(IntPtr instance, RequestedPresetDel callback, IntPtr userData);
    [DllImport(Lib)] public static extern void projectm_set_preset_switch_failed_event_callback(IntPtr instance, FailedPresetDel callback, IntPtr userData);

    [DllImport("glew32.dll")] public static extern int glewInit();

    // ---------- projectM callbacks (Cdecl, bool = 1 byte) ----------
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RequestedPresetDel([MarshalAs(UnmanagedType.I1)] bool hardCut, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void FailedPresetDel(IntPtr filename, IntPtr message, IntPtr userData);

    /// <summary>Win32 window procedure (StdCall). The engine passes a stub forwarding to
    /// <see cref="DefWindowProcW"/>; the delegate must be kept alive for the window's lifetime.</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate IntPtr WndProcDel(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // ---------- Win32 ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PIXELFORMATDESCRIPTOR
    {
        public ushort nSize;
        public ushort nVersion;
        public uint dwFlags;
        public byte iPixelType;
        public byte cColorBits;
        public byte cRedBits; public byte cRedShift;
        public byte cGreenBits; public byte cGreenShift;
        public byte cBlueBits; public byte cBlueShift;
        public byte cAlphaBits; public byte cAlphaShift;
        public byte cAccumBits; public byte cAccumRedBits; public byte cAccumGreenBits; public byte cAccumBlueBits; public byte cAccumAlphaBits;
        public byte cDepthBits; public byte cStencilBits;
        public byte cAuxBuffers;
        public byte iLayerType;
        public byte bReserved;
        public uint dwLayerMask;
        public uint dwVisibleMask;
        public uint dwDamageMask;
    }

    public const uint WS_POPUP = 0x8000_0000;
    public const int PFD_DRAW_TO_WINDOW = 0x4, PFD_SUPPORT_OPENGL = 0x20, PFD_DOUBLEBUFFER = 0x1;

    // SetLastError is required: the engine re-registers the window class on every restart and
    // relies on GetLastError()==1410 (ERROR_CLASS_ALREADY_EXISTS) to reuse the existing class.
    // Without it Marshal.GetLastWin32Error() returns 0 and a restarted engine would fail.
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int w, int h, IntPtr hParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    // Forces synchronous WM_SIZE/layout so GetClientRect right after CreateWindowExW reports the
    // real client size. Without it the first measurement can be stale (observed: 608x282 for a
    // 624x321 window), which triggers a destroy+recreate dance that leaves the final window's GL
    // surface degenerate on this driver (WP D triage: garbage rows beyond ~80 in the first engine).
    [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] public static extern int GetLastError();

    /// <summary>SWP flags for border-compensated resizes (no move, no Z-order, no activation).</summary>
    public const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
    /// <summary>WS_EX_TOOLWINDOW: keeps the (off-screen, shown) engine window out of the taskbar and Alt-Tab.</summary>
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const int SW_SHOWNOACTIVATE = 4;
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmdShow);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;

    // Note: ChoosePixelFormat/SetPixelFormat live in gdi32.dll (not opengl32.dll) — PoC-verified.
    [DllImport("gdi32.dll")] public static extern int ChoosePixelFormat(IntPtr hDC, ref PIXELFORMATDESCRIPTOR pfd);
    [DllImport("gdi32.dll")] public static extern bool SetPixelFormat(IntPtr hDC, int format, ref PIXELFORMATDESCRIPTOR pfd);

    // ---------- OpenGL (1.1 exports of opengl32.dll) ----------
    [DllImport("opengl32.dll")] public static extern IntPtr wglCreateContext(IntPtr hDC);
    public delegate IntPtr CreateContextAttribsDel(IntPtr hDC, IntPtr hShare, int[] attribs);
    public const int WGL_CONTEXT_MAJOR_VERSION = 0x9126, WGL_CONTEXT_MINOR_VERSION = 0x9127, WGL_CONTEXT_PROFILE_MASK = 0x9125, WGL_CONTEXT_COMPAT_PROFILE = 0x0002;
    [DllImport("opengl32.dll")] public static extern bool wglDeleteContext(IntPtr hGLRC);
    [DllImport("opengl32.dll")] public static extern bool wglMakeCurrent(IntPtr hDC, IntPtr hGLRC);
    [DllImport("opengl32.dll")] public static extern void glReadPixels(int x, int y, int width, int height, int format, int type, IntPtr pixels);
    [DllImport("opengl32.dll")] public static extern void glViewport(int x, int y, int width, int height);
    [DllImport("opengl32.dll")] public static extern void glClearColor(float r, float g, float b, float a);
    [DllImport("opengl32.dll")] public static extern void glClear(uint mask);
    [DllImport("opengl32.dll")] public static extern int glGetError();
    // GL 1.1 functions are reliable as direct opengl32 imports; wglGetProcAddress does not
    // resolve them on every ICD (observed: returns a sentinel for glGetString on this driver).
    [DllImport("opengl32.dll")] public static extern IntPtr glGetString(uint name);
    [DllImport("opengl32.dll")] public static extern IntPtr wglGetProcAddress(string name);

    // ---------- GL 1.1 / WGL surface-probe entries (WP D option d) ----------
    // Used by MilkDropEngine.ProbeSurfaceScale (FB0 surface-scale measurement). Same
    // direct-import pattern as above; the whole recipe was verified on the target ICD
    // 2026-12-26 (probe harness: scratch fb0-probe/fb0-probe2 — cell matrix A-N).
    [DllImport("opengl32.dll")] public static extern void glFlush();
    [DllImport("opengl32.dll")] public static extern void glDrawPixels(int width, int height, int format, int type, IntPtr pixels);
    [DllImport("opengl32.dll")] public static extern void glRasterPos2f(float x, float y);
    [DllImport("opengl32.dll")] public static extern void glMatrixMode(int mode);
    [DllImport("opengl32.dll")] public static extern void glLoadIdentity();
    [DllImport("opengl32.dll")] public static extern void glOrtho(double l, double r, double b, double t, double n, double f);
    [DllImport("opengl32.dll")] public static extern void glBegin(int mode);
    [DllImport("opengl32.dll")] public static extern void glEnd();
    [DllImport("opengl32.dll")] public static extern void glColor3f(float r, float g, float b);
    [DllImport("opengl32.dll")] public static extern void glVertex2f(float x, float y);
    [DllImport("opengl32.dll")] public static extern bool wglSwapBuffers(IntPtr hdc);

    public const int GL_QUADS = 0x0007, GL_PROJECTION = 0x1701, GL_MODELVIEW = 0x1700;

    // GL 1.1 texture functions — direct opengl32 imports: this ICD's wglGetProcAddress does
    // not resolve GL 1.1 entries (observed for glGetString — WP D triage), direct imports do.
    [DllImport("opengl32.dll")] public static extern void glGenTextures(int n, uint[] textures);
    [DllImport("opengl32.dll")] public static extern void glBindTexture(uint target, uint texture);
    [DllImport("opengl32.dll")] public static extern void glTexImage2D(uint target, int level, int internalformat, int width, int height, int border, uint format, uint type, IntPtr pixels);
    [DllImport("opengl32.dll")] public static extern void glDeleteTextures(int n, uint[] textures);

    // GL 3.0 FBO functions — resolved via glew/wglGetProcAddress (like glBindFramebuffer).
    public delegate void GenFramebuffersDel(int n, uint[] fbos);
    public delegate void FramebufferTexture2DDel(uint target, uint attachment, uint textarget, uint texture, int level);
    public delegate void DeleteFramebuffersDel(int n, uint[] fbos);

    public const uint GL_TEXTURE_2D = 0x0DE1, GL_RGBA8 = 0x8058, GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public const int GL_RGBA = 0x1903, GL_UNSIGNED_BYTE = 0x1401, GL_COLOR_BUFFER_BIT = 0x4000;
    public const uint GL_FRAMEBUFFER = 0x8D40;
    public const uint GL_VENDOR = 0x1F00, GL_RENDERER = 0x1F01, GL_VERSION = 0x1F02;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BindFramebufferDel(uint target, uint fbo);

    /// <summary>Resolve a GL entry point via wglGetProcAddress (NULL/sentinels ≤ 3 mean unavailable).</summary>
    public static T? GetGl<T>(string name) where T : Delegate
    {
        IntPtr p = wglGetProcAddress(name);
        if (p == IntPtr.Zero || (long)p <= 3) return null;
        return Marshal.GetDelegateForFunctionPointer<T>(p);
    }
}