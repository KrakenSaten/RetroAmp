using System;
using System.IO;

namespace RetroAmp.App;

/// <summary>Minimal best-effort diagnostic logger for M0 platform validation.</summary>
internal static class Diag
{
    private static readonly string LogPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RetroAmp", "m0-diag.log");

    public static void Log(string message)
    {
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