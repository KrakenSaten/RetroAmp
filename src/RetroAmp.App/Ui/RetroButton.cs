using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace RetroAmp.App.Ui;

/// <summary>
/// Physical-looking push button, ported from the Android reference's RetroButton: recessed well,
/// metallic cap with a light edge, clear pressed state and an optional LED bar for toggles
/// (shuffle, repeat, list ...). The visible cap is centred at <see cref="VisualHeight"/>; the rest
/// of the surface is invisible hit area.
///
/// Panel.Render is sealed in Avalonia, so the button surface is drawn by a child
/// <see cref="ButtonSkin"/> control underneath the content.
/// </summary>
public class RetroButton : Panel
{
    private readonly ButtonSkin _skin;
    private bool _hovered;
    private bool _pressed;
    private double _depth;   // 0..1 press animation
    private double _glow;    // 0..1 checked LED animation
    private DispatcherTimer? _animator;

    public static readonly StyledProperty<bool> IsToggleProperty =
        AvaloniaProperty.Register<RetroButton, bool>(nameof(IsToggle));
    public static readonly StyledProperty<bool> IsCheckedProperty =
        AvaloniaProperty.Register<RetroButton, bool>(nameof(IsChecked));
    public static readonly StyledProperty<IBrush> AccentProperty =
        AvaloniaProperty.Register<RetroButton, IBrush>(nameof(Accent), RetroColors.Brush(RetroColors.Lcd));
    public static readonly StyledProperty<double> VisualHeightProperty =
        AvaloniaProperty.Register<RetroButton, double>(nameof(VisualHeight));

    public event Action? Clicked;

    public bool IsToggle { get => GetValue(IsToggleProperty); set => SetValue(IsToggleProperty, value); }
    public bool IsChecked { get => GetValue(IsCheckedProperty); set => SetValue(IsCheckedProperty, value); }
    public IBrush Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public double VisualHeight { get => GetValue(VisualHeightProperty); set => SetValue(VisualHeightProperty, value); }

    /// <summary>The content control (TextBlock, glyph or panel); its colours follow the button state.</summary>
    public Control? ContentControl
    {
        get => Children.Count > 1 ? Children[1] as Control : null;
        set
        {
            if (Children.Count > 1) Children.RemoveAt(1);
            if (value != null) Children.Add(value);
            UpdateForeground();
        }
    }

    internal double PressDepth => _depth;
    internal Color AccentColor => Accent is SolidColorBrush sc ? sc.Color : RetroColors.Lcd;
    internal double GlowAmount => _glow;
    internal bool IsHovered => _hovered;

    public RetroButton()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = false;
        _skin = new ButtonSkin { Owner = this };
        Children.Add(_skin);
        
    }

    private void Redraw()
    {
        _skin.InvalidateVisual();
        InvalidateVisual();
    }

    private void AnimateGlow() => EnsureAnimator().Start();

    private DispatcherTimer EnsureAnimator()
    {
        if (_animator != null) return _animator;
        _animator = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(8) };
        _animator.Tick += (_, _) => StepAnimations();
        return _animator;
    }

    private void StepAnimations()
    {
        double depthTarget = _pressed ? 1 : 0;
        double depthSpeed = _pressed ? 8.0 / 40.0 : 8.0 / 140.0; // per 8 ms step
        double glowTarget = IsChecked && IsToggle ? 1 : 0;
        double glowSpeed = 8.0 / 160.0;

        bool moving = false;
        if (Math.Abs(_depth - depthTarget) > 0.001)
        {
            _depth += Math.Sign(depthTarget - _depth) * Math.Min(depthSpeed, Math.Abs(depthTarget - _depth));
            moving = true;
        }
        else _depth = depthTarget;
        if (Math.Abs(_glow - glowTarget) > 0.001)
        {
            _glow += Math.Sign(glowTarget - _glow) * Math.Min(glowSpeed, Math.Abs(glowTarget - _glow));
            moving = true;
        }
        else _glow = glowTarget;

        if (!moving) _animator!.Stop();
        Redraw();
    }

    private Color ForegroundColor()
    {
        if (!IsEnabled) return RetroColors.WithAlpha(RetroColors.ToggleOff, 0.45);
        if (!IsToggle) return RetroColors.Text;
        return IsChecked ? AccentColor : RetroColors.ToggleOff;
    }

    private void UpdateForeground()
    {
        Color color = ForegroundColor();
        UpdateChildForeground(ContentControl, color);
    }

    private static void UpdateChildForeground(Control? child, Color color)
    {
        if (child == null) return;
        switch (child)
        {
            case TextBlock tb:
                tb.Foreground = RetroColors.Brush(color);
                break;
            case IGlyphControl glyph:
                glyph.GlyphColor = color;
                break;
        }
        if (child is Panel panel)
            foreach (var c in panel.Children) UpdateChildForeground(c, color);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty || change.Property == IsToggleProperty || change.Property == IsCheckedProperty)
        {
            if (!IsEnabled) { _pressed = false; _hovered = false; }
            UpdateForeground();
            Redraw();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hovered = true;
        Redraw();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hovered = false;
        if (!_pressed) Redraw();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed is false) return;
        _pressed = true;
        // Capture so the release always routes here, even if the pointer leaves the button.
        e.Pointer.Capture(this);
        e.Handled = true;
        EnsureAnimator().Start();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (!_pressed) return;
        _pressed = false;
        EnsureAnimator().Start();
        // Bounds are in parent coordinates; the release position is local to this control,
        // so the hit surface must be expressed in local coordinates (0,0 .. Width,Height).
        var p = e.GetCurrentPoint(this).Position;
        if (e.InitialPressMouseButton == MouseButton.Left
            && new Rect(default, Bounds.Size).Contains(p)
            && IsEnabled) Clicked?.Invoke();
        Redraw();
        e.Handled = true;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The skin fills the whole surface; the content is centred in the cap, pushed down
        // slightly while pressed (and under the LED bar).
        _skin.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        double pad = VisualHeight > 0 ? Math.Max(0, (finalSize.Height - VisualHeight) / 2) : 0;
        double capH = VisualHeight > 0 ? VisualHeight : finalSize.Height;
        for (int i = 1; i < Children.Count; i++)
        {
            var child = Children[i];
            child.Measure(new Size(finalSize.Width, capH));
            var pref = child.DesiredSize;
            double cw = Math.Min(pref.Width, finalSize.Width);
            double ch = Math.Min(pref.Height, capH);
            child.Arrange(new Rect(
                (finalSize.Width - cw) / 2,
                pad + (capH - ch) / 2 + _depth * 1.5 + (IsToggle ? 2 : 0),
                cw,
                ch));
        }
        return finalSize;
    }
}

/// <summary>Draws the button surface (well, cap, edge, LED) for a <see cref="RetroButton"/>.</summary>
internal sealed class ButtonSkin : Control
{
    public RetroButton Owner { get; set; } = null!;

    protected override Size MeasureOverride(Size availableSize) => availableSize;

    public override void Render(DrawingContext context)
    {
        var owner = Owner;
        if (owner == null) { base.Render(context); return; }
        var bounds = Bounds;
        double w = bounds.Width, h = bounds.Height;
        if (w < 4 || h < 4) { base.Render(context); return; }

        double depth = owner.PressDepth;
        double glow = owner.GlowAmount;
        bool isToggle = owner.IsToggle;
        bool isChecked = owner.IsChecked;
        var accentColor = owner.AccentColor;

        double pad = owner.VisualHeight > 0 ? Math.Max(0, (h - owner.VisualHeight) / 2) : 0;
        var cap = new Rect(0, pad, w, h - 2 * pad);
        double r = Math.Min(5, Math.Min(cap.Width, cap.Height) / 4);

        // The well the button sits in.
        context.DrawRectangle(RetroColors.Brush(RetroColors.Groove), null, cap, r + 1);

        double inset = 1.5;
        var body = cap.Inflate(-inset);
        if (body.Width <= 0 || body.Height <= 0) { base.Render(context); return; }

        Color top = RetroColors.Lerp(owner.IsHovered ? RetroColors.ButtonTopHover : RetroColors.ButtonTop, RetroColors.ButtonTopPressed, depth);
        Color mid = RetroColors.Lerp(RetroColors.ButtonMid, RetroColors.ButtonBottom, depth);
        Color bottom = RetroColors.Lerp(RetroColors.ButtonBottom, RetroColors.ButtonBottomPressed, depth);

        context.DrawRectangle(VerticalGradient(top, mid, bottom), null, body, r);

        // Light edge on top and shadow at the bottom give the cap height; both fade when pressed.
        double lift = 1 - depth;
        var edge = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        edge.GradientStops.Add(new GradientStop(RetroColors.WithAlpha(Colors.White, 0.20 * lift), 0));
        edge.GradientStops.Add(new GradientStop(Colors.Transparent, 0.10));
        edge.GradientStops.Add(new GradientStop(Colors.Transparent, 0.88));
        edge.GradientStops.Add(new GradientStop(new Color((byte)(255 * 0.45 * lift), 0, 0, 0), 1));
        context.DrawRectangle(edge, null, body, r);

        if (depth > 0)
        {
            var press = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            };
            press.GradientStops.Add(new GradientStop(new Color((byte)(255 * 0.5 * depth), 0, 0, 0), 0));
            press.GradientStops.Add(new GradientStop(Colors.Transparent, 0.3));
            context.DrawRectangle(press, null, body, r);
        }

        context.DrawRectangle(null, new Pen(RetroColors.Brush(Colors.White, 0.07), 1), body, r);

        if (glow > 0)
        {
            context.DrawRectangle(RetroColors.Brush(accentColor, 0.07 * glow), null, body, r);
            context.DrawRectangle(null, new Pen(RetroColors.Brush(accentColor, 0.35 * glow), 1), body, r);
        }

        if (isToggle)
        {
            // LED bar at the top of the cap.
            double lw = Math.Min(14, w * 0.34);
            double lh = 3;
            double lx = (w - lw) / 2;
            double ly = pad + inset + 3.5 + depth;
            var led = new Rect(lx, ly, lw, lh);
            if (glow > 0)
                context.DrawRectangle(RetroColors.Brush(accentColor, 0.22 * glow), null, led.Inflate(3), 4);
            context.DrawRectangle(RetroColors.Brush(RetroColors.Lerp(RetroColors.LedOff, accentColor, glow)), null, led, lh / 2);
            context.DrawRectangle(null, new Pen(RetroColors.Brush(Colors.Black, 0.6), 0.6), led, lh / 2);
        }

        base.Render(context);
    }

    private static LinearGradientBrush VerticalGradient(Color top, Color mid, Color bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        brush.GradientStops.Add(new GradientStop(top, 0));
        brush.GradientStops.Add(new GradientStop(mid, 0.5));
        brush.GradientStops.Add(new GradientStop(bottom, 1));
        return brush;
    }
}

/// <summary>Vector glyphs used inside buttons (transport symbols, panel icons).</summary>
public interface IGlyphControl
{
    Color GlyphColor { set; }
}
