using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace RetroAmp.App;

public class App : Application
{
    public override void Initialize()
    {
        // Code-only app: the RetroAmp UI is drawn entirely in code (custom controls),
        // matching the Android reference. No XAML theme loading required for M0.
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Diag.Log($"framework initialized; lifetime={ApplicationLifetime?.GetType().Name ?? "null"}");
        Diag.Stage("framework-initialized");
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            Diag.Log("MainWindow assigned to desktop lifetime");
        }

        base.OnFrameworkInitializationCompleted();
    }
}