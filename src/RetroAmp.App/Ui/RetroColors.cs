using Avalonia.Media;

namespace RetroAmp.App.Ui;

/// <summary>
/// The RetroAmp palette, ported 1:1 from the Android reference's Theme.kt:
/// graphite chassis, black LCD glass with phosphor green, amber and red accents.
/// </summary>
public static class RetroColors
{
    // Chassis
    public static readonly Color Frame = Color.Parse("#1B1C23");
    public static readonly Color FrameHi = Color.Parse("#2E3039");
    public static readonly Color FrameLo = Color.Parse("#14151A");
    public static readonly Color Groove = Color.Parse("#06070A");
    public static readonly Color Edge = Color.Parse("#50535F");
    public static readonly Color HeaderLine = Color.Parse("#4A4D5A");
    public static readonly Color HeaderText = Color.Parse("#B9BCCB");

    // LCD
    public static readonly Color Lcd = Color.Parse("#3DF574");
    public static readonly Color LcdDim = Color.Parse("#0B2B15");
    public static readonly Color LcdHint = Color.Parse("#22A04C");
    public static readonly Color LcdGlassTop = Color.Parse("#07130B");
    public static readonly Color LcdGlassBottom = Color.Parse("#030805");
    public static readonly Color MarqueeBg = Color.Parse("#051A0C");

    // Accents
    public static readonly Color Amber = Color.Parse("#FFB32E");
    public static readonly Color Red = Color.Parse("#FF4A38");
    public static readonly Color Cyan = Color.Parse("#62E8FF");
    public static readonly Color Yellow = Color.Parse("#F2D43A");
    public static readonly Color SeekFill = Amber;
    public static readonly Color VolumeFill = Lcd;
    public static readonly Color Peak = Color.Parse("#E9ECF5");
    public static readonly Color SpectrumTop = Red;
    public static readonly Color SpectrumMid = Yellow;
    public static readonly Color SpectrumBottom = Color.Parse("#22D95A");

    // Text and list
    public static readonly Color Text = Color.Parse("#D9DBE6");
    public static readonly Color TextDim = Color.Parse("#8B8E9D");
    public static readonly Color ListText = Color.Parse("#8FE3A8");
    public static readonly Color Selected = Color.Parse("#14335C");
    public static readonly Color SelectedEdge = Color.Parse("#3D7BD6");
    public static readonly Color RowAlt = Color.Parse("#060B08");

    // Buttons
    public static readonly Color ButtonTop = Color.Parse("#4B4E5B");
    public static readonly Color ButtonMid = Color.Parse("#30323C");
    public static readonly Color ButtonBottom = Color.Parse("#22232B");
    public static readonly Color ButtonTopHover = Color.Parse("#5A5D6C");
    public static readonly Color ButtonTopPressed = Color.Parse("#17181D");
    public static readonly Color ButtonBottomPressed = Color.Parse("#2B2D37");
    public static readonly Color ButtonHighlight = Color.Parse("#7D8192");
    public static readonly Color ToggleOff = Color.Parse("#7C7F8E");
    public static readonly Color LedOff = Color.Parse("#12140F");
    public static readonly Color ThumbTop = Color.Parse("#E2E4EE");
    public static readonly Color ThumbBottom = Color.Parse("#6E7181");

    public static SolidColorBrush Brush(Color c) => new SolidColorBrush(c);
    public static SolidColorBrush Brush(Color c, double alpha) => new SolidColorBrush(c) { Opacity = alpha };

    /// <summary>A copy of the color with the given opacity baked into its alpha channel.</summary>
    public static Color WithAlpha(Color c, double alpha) =>
        Color.FromArgb((byte)(Math.Clamp(alpha, 0, 1) * 255), c.R, c.G, c.B);

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * t),
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }
}

/// <summary>
/// Sizes for the desktop (mouse) deck. Ported from the Android Dims.Mouse set: the visible button
/// caps are low (TransportVisual/ButtonVisual) while the hit area around them is 26-30 high, so the
/// spacing between button rows is part of the hit surface, not empty space.
/// </summary>
public sealed class Dims
{
    public const double TransportHeight = 30;
    public const double TransportVisual = 28;
    public const double ButtonHeight = 26;
    public const double ButtonVisual = 24;
    public const double SliderVisual = 12;
    public const double SliderTouch = 18;
    public const double ThumbWidth = 14;
    public const double RowHeight = 20;
    public const double LabelSize = 10;
    public const double RowTextSize = 12;
    public const double IconSize = 11;
    public const double MenuItemPadding = 6;
    public const double Gap = 3;

    public static readonly Typeface Label = new("Segoe UI");
    public static readonly Typeface Row = new("Segoe UI");
    public static readonly Typeface Mono = new("Consolas");
}
