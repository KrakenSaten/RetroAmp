using System;
using Avalonia;
using Avalonia.Win32;

namespace RetroAmp.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Diag.Log("Main entry; args=" + string.Join(",", args));
        Diag.Stage("main-entry");
        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
        Diag.Log("classic desktop lifetime exited");
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        // M0 diagnostics: RETROAMP_RENDER_MODE=software forces CPU rendering to isolate
        // whether a headless stall is caused by ANGLE/GPU init or by the missing desktop.
        var renderMode = Environment.GetEnvironmentVariable("RETROAMP_RENDER_MODE") == "software"
            ? new[] { Win32RenderingMode.Software }
            : new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software };

        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                // Criterion 3: PerMonitorV2 DPI awareness on Windows.
                DpiAwareness = Win32DpiAwareness.PerMonitorDpiAware,
                RenderingMode = renderMode,
            })
            .LogToTrace();
    }
}