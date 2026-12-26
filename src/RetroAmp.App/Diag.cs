using System;
using System.IO;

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
}