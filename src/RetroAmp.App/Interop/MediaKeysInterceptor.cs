using System.Runtime.InteropServices;

namespace RetroAmp.App.Interop;

/// <summary>
/// Subclasses the main window's HWND to catch <c>WM_APPCOMMAND</c> — the message Windows delivers
/// for media keys (play/pause, next, previous, stop) and other application-command buttons. These
/// arrive as app commands rather than key events, so Avalonia's key pipeline never sees them.
/// <para>
/// Every message that is not <c>WM_APPCOMMAND</c> is chained to the window's original procedure,
/// so Avalonia's own message handling is unaffected. The subclass is removed on <see cref="Dispose"/>.
/// </para>
/// </summary>
internal sealed class MediaKeysInterceptor : IDisposable
{
    private const uint WM_APPCOMMAND = 0x0313;
    private const int GWLP_WNDPROC = -4;

    // winuser.h APPCOMMAND_* values (stable since Windows 2000; verified against the SDK headers).
    internal const int AppCommandMediaNextTrack = 11;
    internal const int AppCommandMediaPreviousTrack = 12;
    internal const int AppCommandMediaStop = 13;
    internal const int AppCommandMediaPlayPause = 14;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndProc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly IntPtr _hwnd;
    private readonly IntPtr _originalProc;
    private readonly WndProc _proc; // rooted field: the window proc must not be collected while installed
    private bool _disposed;

    /// <summary>Raised on the UI thread with the raw APPCOMMAND_* code from lParam's low word.</summary>
    public event Action<int>? AppCommand;

    public MediaKeysInterceptor(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _proc = WndProcThunk;
        _originalProc = SetWindowLongPtrW(hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_proc));
        if (_originalProc == IntPtr.Zero)
            throw new InvalidOperationException("SetWindowLongPtrW failed to subclass the window.");
    }

    private IntPtr WndProcThunk(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_APPCOMMAND)
        {
            // GET_APPCOMMAND_LPARAM: the command is the low word of lParam. The device-source
            // flags (FAPPCOMMAND_MOUSE/KEY/OEM) live in other bits and are 0 for keyboard media keys.
            int command = unchecked((int)(lParam.ToInt64() & 0xFFFF));
            AppCommand?.Invoke(command);
            return new IntPtr(1); // processed -> TRUE, per the WM_APPCOMMAND contract
        }
        return CallWindowProcW(_originalProc, hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Restore the original window procedure so the subclass does not outlive the window.
        if (_originalProc != IntPtr.Zero)
            SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, _originalProc);
        AppCommand = null;
    }
}
