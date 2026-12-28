using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// The playlist, ported from the Android reference's PlaylistView (owner-drawn list).
/// Mouse: click selects (Ctrl/Shift for multi-select), double-click plays, drag reorders,
/// right-click opens the context menu. Rows are fixed height, so hit-testing is arithmetic.
/// </summary>
public sealed class PlaylistView : Control
{
    public MainViewModel Vm { get; set; } = null!;
    public EngineState State { get; set; } = new();
    public string InfoText { get; set; } = "";
    public bool Preview { get; set; }

    /// <summary>Raised for the context menu: track index (-1 for the empty area) and the pointer position.</summary>
    public event Action<int, Point>? ContextMenuRequested;

    private double _scroll;
    private bool _dragging;
    private double _dragStartY;
    private double _dragY;
    private int _dragIndex = -1;
    private int _lastClickIndex = -1;
    private long _lastClickTime;

    private const double HeaderHeight = 18;
    // Bezel inset of the inner rect (see Render). Row 0 begins at BezelInset + HeaderHeight,
    // so hit-testing must use that same offset or every row is misaligned by the inset.
    private const double BezelInset = 3;
    private double ListTop => BezelInset + HeaderHeight;
    private double RowHeight => Dims.RowHeight;

    public PlaylistView()
    {
        ClipToBounds = true;
    }

    private int Count => State.Tracks.Count;
    private double ViewportHeight => Math.Max(0, Bounds.Height - HeaderHeight);
    private double MaxScroll => Math.Max(0, Count * RowHeight - ViewportHeight);

    private void ClampScroll() => _scroll = Math.Clamp(_scroll, 0, MaxScroll);

    public void ScrollToIndex(int index)
    {
        if (index < 0) return;
        double top = index * RowHeight;
        double bottom = top + RowHeight;
        if (top < _scroll) _scroll = top;
        else if (bottom > _scroll + ViewportHeight) _scroll = bottom - ViewportHeight;
        ClampScroll();
        InvalidateVisual();
    }

    /// <summary>Keep the playing track visible when it changes (Play() in the original).</summary>
    public void ScrollToCurrent()
    {
        int i = State.Current;
        if (i < 0) return;
        int target = Math.Max(0, i - (Preview ? 1 : 2));
        ScrollToIndex(target);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0) return;
        _scroll += e.Delta.Y < 0 ? -RowHeight * 3 : RowHeight * 3;
        ClampScroll();
        InvalidateVisual();
        e.Handled = true;
    }

    private int HitIndex(Point p)
    {
        double y = p.Y - ListTop + _scroll;
        if (y < 0 || Count == 0) return -1;
        int i = (int)(y / RowHeight);
        return i < Count ? i : -1;
    }

    private int InsertIndex(double y)
    {
        double contentY = y - ListTop + _scroll;
        if (Count == 0) return 0;
        if (contentY < 0) return 0;
        int hit = (int)(contentY / RowHeight);
        if (hit >= Count) return Count;
        return contentY > (hit + 0.5) * RowHeight ? hit + 1 : hit;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsRightButtonPressed) return;
        var pos = point.Position;
        int index = HitIndex(pos);
        var props = e.GetCurrentPoint(this).Properties;
        bool ctrlMod = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shiftMod = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (props.IsRightButtonPressed)
        {
            if (index >= 0) Vm.EnsureSelected(index);
            ContextMenuRequested?.Invoke(index, pos);
            e.Handled = true;
            return;
        }

        if (index < 0)
        {
            // Clicked the empty area: clear selection like the original.
            if (!ctrlMod && !shiftMod) Vm.ClearSelection();
            return;
        }

        bool ctrl = ctrlMod;
        bool shift = shiftMod;
        long now = Environment.TickCount64;
        bool isDouble = index == _lastClickIndex && now - _lastClickTime < 500;
        _lastClickIndex = index;
        _lastClickTime = isDouble ? 0 : now;

        if (isDouble)
        {
            Vm.Activate(index);
            e.Handled = true;
            return;
        }

        bool alreadySelected = Vm.Selection.Contains(State.Tracks[index].Id);
        if (!ctrl && !shift && alreadySelected)
        {
            // Keep the multi-selection so the drag can move all selected rows.
        }
        else
        {
            Vm.PointerSelect(index, ctrl, shift);
        }

        _dragStartY = pos.Y;
        _dragY = pos.Y;
        _dragIndex = index;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragIndex < 0 || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed is false) return;
        var pos = e.GetCurrentPoint(this).Position;
        _dragY = pos.Y;
        if (!_dragging && Math.Abs(pos.Y - _dragStartY) > 4)
        {
            _dragging = true;
            Vm.EnsureSelected(_dragIndex);
        }
        if (_dragging) InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex < 0) return;
        e.Pointer.Capture(null);
        if (_dragging)
        {
            var pos = e.GetPosition(this);
            Vm.MoveSelectionTo(InsertIndex(pos.Y));
        }
        _dragging = false;
        _dragIndex = -1;
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        double w = b.Width, h = b.Height;
        if (w < 20 || h < HeaderHeight) { base.Render(context); return; }

        // Frame: bezel + dark background.
        LcdDisplay.DrawBezel(context, new Rect(0, 0, w, h), 6);
        context.DrawRectangle(RetroColors.Brush(Color.Parse("#020503")), null, new Rect(1.5, 1.5, w - 3, h - 3), 4.5);

        var inner = new Rect(BezelInset, BezelInset, w - 2 * BezelInset, h - 2 * BezelInset);
        using (context.PushClip(inner))
        {
            DrawHeader(context, inner);
            double listTop = inner.Y + HeaderHeight;
            using (context.PushClip(new Rect(inner.X, listTop, inner.Width, inner.Bottom - listTop)))
            {
                if (Count == 0) DrawEmpty(context, inner);
                else DrawRows(context, inner, listTop);
            }

            // Drag insertion line.
            if (_dragging && Count > 0)
            {
                int target = InsertIndex(_dragY);
                double y = target * RowHeight - _scroll + listTop;
                if (target >= Count) y = listTop + Count * RowHeight - _scroll - 2;
                y = Math.Clamp(y, listTop, inner.Bottom - 2);
                context.DrawRectangle(RetroColors.Brush(RetroColors.Yellow), null, new Rect(inner.X, y, inner.Width, 2));
            }

            // Scrollbar.
            double contentH = Count * RowHeight;
            if (contentH > inner.Bottom - listTop && Count > 0)
            {
                double trackH = inner.Bottom - listTop;
                double thumbH = Math.Max(20, trackH * trackH / contentH);
                double thumbY = listTop + _scroll / MaxScroll * (trackH - thumbH);
                context.DrawRectangle(RetroColors.Brush(RetroColors.Groove), null, new Rect(inner.Right - 5, listTop, 4, trackH), 2);
                context.DrawRectangle(RetroColors.Brush(RetroColors.FrameHi), null, new Rect(inner.Right - 5, thumbY, 4, thumbH), 2);
            }
        }

        base.Render(context);
    }

    private void DrawHeader(DrawingContext context, Rect inner)
    {
        var header = new Rect(inner.X, inner.Y, inner.Width, HeaderHeight);
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        brush.GradientStops.Add(new GradientStop(Color.Parse("#0A2012"), 0));
        brush.GradientStops.Add(new GradientStop(Color.Parse("#051109"), 1));
        context.DrawRectangle(brush, null, header);
        context.DrawRectangle(RetroColors.Brush(RetroColors.Lcd, 0.18), null,
            new Rect(header.X, header.Bottom - 1, header.Width, 1));

        var name = LcdDisplay.LcdText(Preview ? Strings.BtnPlaylistShort : Strings.ListHeader, Dims.Mono, 10, RetroColors.LcdHint, bold: true,
            maxWidth: header.Width - 90);
        context.DrawText(name, new Point(header.X + 8, header.Y + (HeaderHeight - name.Height) / 2));
        var info = LcdDisplay.LcdText(InfoText, Dims.Mono, 10, RetroColors.Lcd, bold: true);
        context.DrawText(info, new Point(header.Right - 8 - info.Width, header.Y + (HeaderHeight - info.Height) / 2));
    }

    private void DrawRows(DrawingContext context, Rect inner, double listTop)
    {
        double visibleH = inner.Bottom - listTop;
        int first = Math.Max(0, (int)(_scroll / RowHeight));
        int last = Math.Min(Count - 1, (int)((_scroll + visibleH) / RowHeight));
        var queueById = State.Queue.ToList(); // p16: materialise once per frame, not per row

        for (int i = first; i <= last; i++)
        {
            var track = State.Tracks[i];
            double y = listTop + i * RowHeight - _scroll;
            var row = new Rect(inner.X, y, inner.Width, RowHeight);
            bool selected = Vm.Selection.Contains(track.Id);
            bool playing = i == State.Current;

            if (selected)
            {
                var sel = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                };
                sel.GradientStops.Add(new GradientStop(RetroColors.Selected, 0));
                sel.GradientStops.Add(new GradientStop(RetroColors.Brush(RetroColors.Selected, 0.72).Color, 1));
                context.DrawRectangle(sel, null, row);
                context.DrawRectangle(RetroColors.Brush(RetroColors.SelectedEdge, 0.5), null, new Rect(row.X, row.Y, row.Width, 1));
            }
            else if (i % 2 == 1)
            {
                context.DrawRectangle(RetroColors.Brush(RetroColors.RowAlt), null, row);
            }
            if (playing)
                context.DrawRectangle(RetroColors.Brush(RetroColors.Amber), null, new Rect(row.X, row.Y, 3, row.Height));

            // Number / playing marker.
            double numX = row.X + 8;
            if (playing)
            {
                context.DrawGeometry(RetroColors.Brush(RetroColors.Amber), null,
                    LcdDisplay.Triangle(new Point(numX, y + 6), new Point(numX, y + RowHeight - 6), new Point(numX + 8, y + RowHeight / 2)));
            }
            else
            {
                var num = LcdDisplay.LcdText((i + 1).ToString(), Dims.Mono, Dims.RowTextSize, RetroColors.LcdHint);
                context.DrawText(num, new Point(numX, y + (RowHeight - num.Height) / 2));
            }

            double textX = numX + 22 + 6;
            double rightPad = 8;
            double queueW = 0;
            int queuePos = queueById.FindIndex(id => id == track.Id);
            string durText = track.DurationMs != null ? TrackInfo.FormatTime(track.DurationMs.Value) : "";
            double durW = durText.Length > 0 ? LcdDisplay.LcdText(durText, Dims.Mono, Dims.RowTextSize, RetroColors.LcdHint).Width + 8 : 0;
            if (queuePos >= 0) queueW = 26;

            // Title (ellipsised).
            var title = LcdDisplay.LcdText(track.Title, Dims.Row, Dims.RowTextSize,
                playing ? Colors.White : RetroColors.ListText, bold: playing,
                maxWidth: Math.Max(10, inner.Right - rightPad - durW - queueW - textX));
            context.DrawText(title, new Point(textX, y + (RowHeight - title.Height) / 2));

            double x = inner.Right - rightPad;
            if (durW > 0)
            {
                var dur = LcdDisplay.LcdText(durText, Dims.Mono, Dims.RowTextSize, playing ? Colors.White : RetroColors.LcdHint);
                x -= dur.Width;
                context.DrawText(dur, new Point(x, y + (RowHeight - dur.Height) / 2));
                x -= 8;
            }
            if (queuePos >= 0)
            {
                x -= 26;
                var badge = new Rect(x, y + 3, 24, RowHeight - 6);
                context.DrawRectangle(null, new Pen(RetroColors.Brush(RetroColors.Yellow, 0.7), 1), badge, 3);
                var k = LcdDisplay.LcdText($"K{queuePos + 1}", Dims.Mono, Dims.RowTextSize * 0.8, RetroColors.Yellow);
                context.DrawText(k, new Point(badge.Center.X - k.Width / 2, badge.Center.Y - k.Height / 2));
            }
        }
    }

    private void DrawEmpty(DrawingContext context, Rect inner)
    {
        double cx = inner.Center.X;
        double cy = inner.Center.Y;
        // Three-line list icon (the PanelGlyph equivalent, drawn directly).
        var pen = new Pen(RetroColors.Brush(RetroColors.LcdDim), 2) { LineCap = PenLineCap.Round };
        for (int k = 0; k <= 2; k++)
        {
            double y = cy - 30 + k * 8;
            context.DrawEllipse(RetroColors.Brush(RetroColors.LcdDim), null, new Point(cx - 12, y), 1.6, 1.6);
            context.DrawLine(pen, new Point(cx - 6, y), new Point(cx + 12, y));
        }

        var empty = LcdDisplay.LcdText(Strings.ListEmpty, Dims.Row, Dims.RowTextSize, RetroColors.LcdHint);
        context.DrawText(empty, new Point(cx - empty.Width / 2, cy - 4));
        var hint = LcdDisplay.LcdText(Strings.ListEmptyHintMouse, Dims.Row, Dims.RowTextSize * 0.85,
            RetroColors.Brush(RetroColors.LcdHint, 0.6).Color);
        context.DrawText(hint, new Point(cx - hint.Width / 2, cy + 14));
    }
}
