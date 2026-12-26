using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace RetroAmp.App.Ui;

/// <summary>
/// Retro slider ported from the Android reference: Scrubbed while dragging, Committed on release.
/// The value is read at draw time so the position can update every frame without recomposition.
/// The full height is the hit surface; the track and knob are drawn centred. Wheel support optional.
/// </summary>
public sealed class RetroSlider : Control
{
    public static readonly StyledProperty<IBrush> FillProperty =
        AvaloniaProperty.Register<RetroSlider, IBrush>(nameof(Fill), RetroColors.Brush(RetroColors.SeekFill));

    /// <summary>Current value 0..1; read on every render.</summary>
    public Func<float> ValueFunc { get; set; } = () => 0f;
    public Action<float>? OnScrub { get; set; }
    public Action<float>? OnCommit { get; set; }
    public Action<float>? OnWheel { get; set; }

    private double? _dragValue;

    public IBrush Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public RetroSlider()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private double At(double x)
    {
        double w = Bounds.Width;
        double thumb = Dims.ThumbWidth;
        return Math.Clamp((x - thumb / 2) / Math.Max(1, w - thumb), 0, 1);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        double v = At(e.GetCurrentPoint(this).Position.X);
        _dragValue = v;
        OnScrub?.Invoke((float)v);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragValue == null) return;
        // Ignore hover moves when the button is no longer pressed: pointer capture can be lost
        // mid-drag (e.g. alt-tab), and drifting the knob on hover would be a stuck/desync state.
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        double v = At(e.GetCurrentPoint(this).Position.X);
        _dragValue = v;
        OnScrub?.Invoke((float)v);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragValue == null) return;
        double v = _dragValue.Value;
        _dragValue = null;
        e.Pointer.Capture(null);
        OnCommit?.Invoke((float)v);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // Drag interrupted (capture lost without a release): cancel it — the knob returns to the
        // live playback position instead of staying stuck in the drag state.
        if (_dragValue != null)
        {
            _dragValue = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (OnWheel == null || e.Delta.Y == 0) return;
        OnWheel(e.Delta.Y < 0 ? 0.05f : -0.05f);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        double w = b.Width, h = b.Height;
        double visualH = Math.Min(Dims.SliderVisual, h);
        double top = (h - visualH) / 2;
        if (w < 4 || visualH < 4) { base.Render(context); return; }

        float value = (float)(_dragValue ?? ValueFunc());
        bool active = _dragValue != null;

        double groove = Math.Max(5, visualH * 0.42);
        double gy = top + (visualH - groove) / 2;
        double thumb = Dims.ThumbWidth;

        // Recessed track.
        context.DrawRectangle(RetroColors.Brush(RetroColors.Groove), null,
            new Rect(0, gy - 1, w, groove + 2), (groove + 2) / 2);
        var inner = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        inner.GradientStops.Add(new GradientStop(Colors.Black, 0));
        inner.GradientStops.Add(new GradientStop(Color.Parse("#15161B"), 1));
        context.DrawRectangle(inner, null, new Rect(1, gy, w - 2, groove), groove / 2);

        double x = Math.Clamp(value, 0f, 1f) * (w - thumb);
        var fillColor = ((SolidColorBrush)Fill).Color;
        if (x > 0.5)
        {
            double fw = x + thumb / 2 - 2;
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            };
            fill.GradientStops.Add(new GradientStop(RetroColors.Lerp(fillColor, Colors.White, 0.25), 0));
            fill.GradientStops.Add(new GradientStop(fillColor, 0.5));
            fill.GradientStops.Add(new GradientStop(RetroColors.Lerp(fillColor, Colors.Black, 0.35), 1));
            context.DrawRectangle(fill, null, new Rect(2, gy + 1, fw, groove - 2), (groove - 2) / 2);
            // Fine division lines give the fill an LED look.
            for (double tx = 6; tx < fw; tx += 4)
                context.DrawRectangle(RetroColors.Brush(Colors.Black, 0.3), null, new Rect(tx, gy + 1, 1, groove - 2));
        }
        context.DrawRectangle(null, new Pen(RetroColors.Brush(Colors.White, 0.05), 1),
            new Rect(0, gy - 1, w, groove + 2), (groove + 2) / 2);

        // Knob: milled metal with grip lines.
        double r = Math.Min(5, thumb / 4);
        context.DrawRectangle(RetroColors.Brush(Colors.Black, 0.55), null,
            new Rect(x - 1, top + 1, thumb + 2, visualH + 1), r);
        var metal = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        metal.GradientStops.Add(new GradientStop(RetroColors.ThumbTop, 0));
        metal.GradientStops.Add(new GradientStop(RetroColors.ThumbBottom, 0.48));
        metal.GradientStops.Add(new GradientStop(RetroColors.Lerp(RetroColors.ThumbBottom, Colors.Black, 0.25), 0.52));
        metal.GradientStops.Add(new GradientStop(RetroColors.ThumbBottom, 1));
        context.DrawRectangle(metal, null, new Rect(x, top, thumb, visualH), r);
        context.DrawRectangle(null, new Pen(RetroColors.Brush(Colors.Black), 1), new Rect(x, top, thumb, visualH), r);

        double cx = x + thumb / 2;
        context.DrawRectangle(active ? RetroColors.Brush(fillColor) : RetroColors.Brush(Colors.Black, 0.7), null,
            new Rect(cx - 1, top + visualH * 0.2, 2, visualH * 0.6));
        for (int k = -1; k <= 1; k += 2)
            context.DrawRectangle(RetroColors.Brush(Colors.Black, 0.3), null,
                new Rect(cx + k * thumb * 0.27 - 0.5, top + visualH * 0.28, 1, visualH * 0.44));

        base.Render(context);
    }
}
