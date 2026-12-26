using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RetroAmp.App.Ui;

public enum TransportIcon { Prev, Play, Pause, Stop, Next, Eject }
public enum PanelIcon { List, Shuffle, Repeat, Vis, Menu, Volume, Left, Right, Close }

/// <summary>
/// The transport symbols drawn as vectors (like the Android reference) so they look identical on
/// every device and never render as emoji. Includes the engraved shadow under the symbol.
/// </summary>
public sealed class TransportGlyph : Control, IGlyphControl
{
    public static readonly StyledProperty<TransportIcon> IconProperty =
        AvaloniaProperty.Register<TransportGlyph, TransportIcon>(nameof(Icon));
    public static readonly StyledProperty<Color> GlyphColorProperty =
        AvaloniaProperty.Register<TransportGlyph, Color>(nameof(GlyphColor), RetroColors.Text);
    public static readonly StyledProperty<bool> GlowProperty =
        AvaloniaProperty.Register<TransportGlyph, bool>(nameof(Glow));

    public TransportIcon Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Color GlyphColor { get => GetValue(GlyphColorProperty); set => SetValue(GlyphColorProperty, value); }
    public bool Glow { get => GetValue(GlowProperty); set => SetValue(GlowProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The glyph draws from these properties; without invalidation an icon change
        // (play <-> pause, colour, glow) leaves the previous symbol on screen until
        // something else happens to redraw the button.
        if (change.Property == IconProperty || change.Property == GlyphColorProperty || change.Property == GlowProperty)
            InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(16, 12);

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        if (b.Width < 2 || b.Height < 2) { base.Render(context); return; }
        double w = b.Width, h = b.Height;

        if (Glow)
        {
            double radius = h * 0.95;
            var glow = new RadialGradientBrush
            {
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            };
            glow.GradientStops.Add(new GradientStop(RetroColors.Brush(GlyphColor, 0.2).Color, 0));
            glow.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            context.DrawEllipse(glow, null, new Rect((w - radius * 2) / 2, (h - radius * 2) / 2, radius * 2, radius * 2));
        }

        // Engraved shadow under the symbol, then the symbol itself.
        DrawGlyph(context, Icon, RetroColors.Brush(Colors.Black, 0.55), new Vector(0, 1), w, h);
        DrawGlyph(context, Icon, RetroColors.Brush(GlyphColor), Vector.Zero, w, h);
        base.Render(context);
    }

    private static void DrawGlyph(DrawingContext context, TransportIcon icon, IBrush color, Vector o, double w, double h)
    {
        void Tri(Point a, Point b, Point c)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(a.X + o.X, a.Y + o.Y), true);
                ctx.LineTo(new Point(b.X + o.X, b.Y + o.Y));
                ctx.LineTo(new Point(c.X + o.X, c.Y + o.Y));
                ctx.EndFigure(true);
            }
            context.DrawGeometry(color, null, g);
        }
        void Rect(double x, double y, double rw, double rh) =>
            context.DrawRectangle(color, null, new Rect(x + o.X, y + o.Y, rw, rh));

        switch (icon)
        {
            case TransportIcon.Play:
                Tri(new Point(w * 0.2, 0), new Point(w * 0.2, h), new Point(w * 0.92, h / 2));
                break;
            case TransportIcon.Pause:
                Rect(w * 0.2, 0, w * 0.22, h);
                Rect(w * 0.58, 0, w * 0.22, h);
                break;
            case TransportIcon.Stop:
                Rect((w - h * 0.9) / 2, h * 0.05, h * 0.9, h * 0.9);
                break;
            case TransportIcon.Prev:
                Rect(0, 0, w * 0.12, h);
                Tri(new Point(w * 0.56, 0), new Point(w * 0.56, h), new Point(w * 0.12, h / 2));
                Tri(new Point(w, 0), new Point(w, h), new Point(w * 0.56, h / 2));
                break;
            case TransportIcon.Next:
                Tri(new Point(0, 0), new Point(0, h), new Point(w * 0.44, h / 2));
                Tri(new Point(w * 0.44, 0), new Point(w * 0.44, h), new Point(w * 0.88, h / 2));
                Rect(w * 0.88, 0, w * 0.12, h);
                break;
            case TransportIcon.Eject:
                Tri(new Point(w * 0.1, h * 0.62), new Point(w * 0.9, h * 0.62), new Point(w / 2, 0));
                Rect(w * 0.1, h * 0.76, w * 0.8, h * 0.24);
                break;
        }
    }
}

/// <summary>Small stroke icons for the compact player's button row (independent of font and scaling).</summary>
public sealed class PanelGlyph : Control, IGlyphControl
{
    public static readonly StyledProperty<PanelIcon> IconProperty =
        AvaloniaProperty.Register<PanelGlyph, PanelIcon>(nameof(Icon));
    public static readonly StyledProperty<Color> GlyphColorProperty =
        AvaloniaProperty.Register<PanelGlyph, Color>(nameof(GlyphColor), RetroColors.Text);

    public PanelIcon Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Color GlyphColor { get => GetValue(GlyphColorProperty); set => SetValue(GlyphColorProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Same contract as TransportGlyph: property changes that affect the drawing must
        // invalidate it, or the previous icon stays on screen.
        if (change.Property == IconProperty || change.Property == GlyphColorProperty)
            InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(14, 11);

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        if (b.Width < 2 || b.Height < 2) { base.Render(context); return; }
        double w = b.Width, h = b.Height;
        var brush = RetroColors.Brush(GlyphColor);
        double s = Math.Max(1.6, h * 0.11);
        var pen = new Pen(brush, s) { LineCap = PenLineCap.Round };

        void Line(double x0, double y0, double x1, double y1) =>
            context.DrawLine(pen, new Point(x0 * w, y0 * h), new Point(x1 * w, y1 * h));
        void Head(double x, double y, double dir)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(x * w + dir * h * 0.2, y * h), true);
                ctx.LineTo(new Point(x * w - dir * h * 0.06, y * h - h * 0.2));
                ctx.LineTo(new Point(x * w - dir * h * 0.06, y * h + h * 0.2));
                ctx.EndFigure(true);
            }
            context.DrawGeometry(brush, null, g);
        }

        switch (Icon)
        {
            case PanelIcon.List:
                for (int k = 0; k <= 2; k++)
                {
                    double y = 0.18 + k * 0.32;
                    context.DrawEllipse(brush, null, new Point(0.08 * w, y * h), s * 0.75, s * 0.75);
                    Line(0.26, y, 0.96, y);
                }
                break;
            case PanelIcon.Shuffle:
                Line(0.02, 0.24, 0.26, 0.24); Line(0.26, 0.24, 0.62, 0.76); Line(0.62, 0.76, 0.8, 0.76);
                Line(0.02, 0.76, 0.26, 0.76); Line(0.26, 0.76, 0.62, 0.24); Line(0.62, 0.24, 0.8, 0.24);
                Head(0.84, 0.24, 1); Head(0.84, 0.76, 1);
                break;
            case PanelIcon.Repeat:
                Line(0.2, 0.22, 0.86, 0.22); Line(0.92, 0.3, 0.92, 0.56);
                Line(0.8, 0.78, 0.14, 0.78); Line(0.08, 0.7, 0.08, 0.44);
                Head(0.2, 0.22, -1); Head(0.8, 0.78, 1);
                break;
            case PanelIcon.Vis:
                double[] heights = { 0.45, 0.85, 0.6, 1, 0.35 };
                for (int k = 0; k < heights.Length; k++)
                {
                    double x = 0.1 + k * 0.2;
                    Line(x, 0.98, x, 0.98 - heights[k] * 0.92);
                }
                break;
            case PanelIcon.Menu:
                Line(0.5, 0.08, 0.5, 0.92); Line(0.14, 0.5, 0.86, 0.5);
                break;
            case PanelIcon.Left:
                Line(0.62, 0.1, 0.3, 0.5); Line(0.3, 0.5, 0.62, 0.9);
                break;
            case PanelIcon.Right:
                Line(0.38, 0.1, 0.7, 0.5); Line(0.7, 0.5, 0.38, 0.9);
                break;
            case PanelIcon.Close:
                Line(0.2, 0.12, 0.8, 0.88); Line(0.8, 0.12, 0.2, 0.88);
                break;
            case PanelIcon.Volume:
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(0.04 * w, 0.36 * h), true);
                    ctx.LineTo(new Point(0.22 * w, 0.36 * h));
                    ctx.LineTo(new Point(0.46 * w, 0.1 * h));
                    ctx.LineTo(new Point(0.46 * w, 0.9 * h));
                    ctx.LineTo(new Point(0.22 * w, 0.64 * h));
                    ctx.LineTo(new Point(0.04 * w, 0.64 * h));
                    ctx.EndFigure(true);
                }
                context.DrawGeometry(brush, null, g);
                Line(0.64, 0.32, 0.64, 0.68); Line(0.84, 0.16, 0.84, 0.84);
                break;
        }
        base.Render(context);
    }
}
