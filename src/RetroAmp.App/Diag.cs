using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RetroAmp.App;

/// <summary>Minimal best-effort diagnostic logger for M0 platform validation.</summary>
internal static class Diag
{
    /// <summary>Test seam: set to false to suppress writes. Automated tests must not append to
    /// the user's production diagnostic log.</summary>
    internal static bool Enabled = true;

    private static readonly string LogPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RetroAmp", "m0-diag.log");

    public static void Log(string message)
    {
        if (!Enabled) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never crash the app.
        }
    }

    // ---- Startup stage timing (perf/sync round M0) ----
    //
    // ElapsedMs is measured from the true process start (kernel process-creation time), so the
    // startup stages cover runtime/host initialization before Main runs as well. The QPC snapshot
    // at first use anchors the monotonic fallback for the (unlikely) case where the process-start
    // query fails. Wall-clock deltas are fine at startup timescales; a clock step would distort
    // them, which is acceptable for diagnostics.

    private static readonly long InitQpc = Stopwatch.GetTimestamp();
    private static readonly long InitFileTimeUtc = DateTime.UtcNow.ToFileTimeUtc();
    private static readonly long ProcessStartFileTimeUtc = TryGetProcessStartFileTimeUtc();

    /// <summary>Milliseconds since the process started (falls back to first Diag use).</summary>
    public static long ElapsedMs
    {
        get
        {
            if (ProcessStartFileTimeUtc != 0)
                return (DateTime.UtcNow.ToFileTimeUtc() - ProcessStartFileTimeUtc) * 100 / 1_000_000;
            return (Stopwatch.GetTimestamp() - InitQpc) * 1000 / Stopwatch.Frequency;
        }
    }

    /// <summary>Logs a named startup stage with its offset from process start (ms).</summary>
    public static void Stage(string name) => Log($"STARTUP {name} +{ElapsedMs} ms");

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr hProcess,
        out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    private static long TryGetProcessStartFileTimeUtc()
    {
        try
        {
            if (GetProcessTimes(Process.GetCurrentProcess().Handle,
                    out long creation, out _, out _, out _))
                return creation;
        }
        catch
        {
            // Diagnostics must never crash the app.
        }
        return 0;
    }
}