using Avalonia.Controls;
using Avalonia.Media;

namespace RetroAmp.App;

public class MainWindow : Window
{
    public MainWindow()
    {
        Title = "RetroAmp — M0 platform probe";
        Width = 900;
        Height = 640;
        MinWidth = 480;
        MinHeight = 360;
        Background = new SolidColorBrush(Color.Parse("#1B1C23")); // RetroColors.Frame
        Content = new M0SpectrumControl();
    }
}