using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// The LCD display, ported from the Android reference's LcdDisplay: album art (the embedded
/// artwork when the tags carry it, otherwise the drawn disc), seven-segment clock, status icon,
/// format badges, track/volume/queue line, SHUF/REP flags and the rolling marquee title.
/// Click toggles remaining/elapsed; wheel changes volume.
/// </summary>
public sealed class LcdDisplay : Control
{
    public PlaybackController? Engine { get; set; }
    public EngineState State { get; set; } = new();

    private NowPlaying? _info;
    public NowPlaying? Info
    {
        get => _info;
        set
        {
            if (ReferenceEquals(_info, value)) return;
            _info = value;
            DecodeArt(value);
        }
    }

    public bool Slim { get; set; }
    public Func<long> Ticker { get; set; } = () => 0;
    public Action<double>? OnWheelVolume { get; set; }

    private readonly SevenSegment _digits = new();
    private long _marqueeStart;
    private long _lastPlaySerial = -1;
    private Point _pressPoint;

    // Album art: the decoded bitmap and the tag-buffer it came from (cache key).
    private Avalonia.Media.Imaging.Bitmap? _artBitmap;
    private byte[]? _artSource;

    public LcdDisplay()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
    }

    public static Geometry ArcGeometry(Point center, double radius, double startDeg, double sweepDeg)
    {
        double a0 = startDeg * Math.PI / 180;
        double a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var p0 = new Point(center.X + radius * Math.Cos(a0), center.Y + radius * Math.Sin(a0));
        var p1 = new Point(center.X + radius * Math.Cos(a1), center.Y + radius * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, Math.Abs(sweepDeg) > 180,
                sweepDeg > 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
        }
        return g;
    }

    internal static FormattedText LcdText(string s, Typeface face, double size, Color color, bool bold = false,
        double maxWidth = double.PositiveInfinity, int maxLines = 1)
    {
        var tf = bold ? new Typeface(face.FontFamily, face.Style, FontWeight.Bold, face.Stretch) : face;
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            tf, size, RetroColors.Brush(color));
        if (maxWidth < double.PositiveInfinity) ft.MaxTextWidth = maxWidth;
        if (maxLines > 0) ft.MaxLineCount = maxLines;
        return ft;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressPoint = e.GetPosition(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var p = e.GetPosition(this);
        var delta = p - _pressPoint;
        // Bounds are in parent coordinates; the release position is local, so compare
        // against the local surface (0,0 .. Width,Height).
        if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) < 4
            && new Rect(default, Bounds.Size).Contains(p))
        {
            Engine?.ToggleRemaining();
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (OnWheelVolume == null || e.Delta.Y == 0) return;
        OnWheelVolume(e.Delta.Y < 0 ? 0.05 : -0.05);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        double w = b.Width, h = b.Height;
        if (w < 20 || h < 20) { base.Render(context); return; }

        // Marquee restarts when the playing track changes.
        if (State.PlaySerial != _lastPlaySerial)
        {
            _lastPlaySerial = State.PlaySerial;
            _marqueeStart = Ticker();
        }

        long now = Ticker();
        var state = State;
        var engine = Engine;

        // Bezel + glass background.
        DrawBezel(context, new Rect(0, 0, w, h), 8);
        double inset = 3;
        var area = new Rect(inset, inset, w - 2 * inset, h - 2 * inset);
        var glass = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        glass.GradientStops.Add(new GradientStop(RetroColors.LcdGlassTop, 0));
        glass.GradientStops.Add(new GradientStop(RetroColors.LcdGlassBottom, 1));
        context.DrawRectangle(glass, null, area, 6);

        // Current track + matching metadata (art/artist apply only when Info is for this track).
        var current = state.CurrentTrack;
        var info = Info != null && Info.TrackId == current?.Id ? Info : null;

        // Content row: art box + canvas. The box shows the embedded artwork when the tags carry
        // it, otherwise the drawn disc. Full variant always shows the box; the slim variant shows
        // it only when art exists (Android reference: `if (!slim || art != null)`).
        double padX = 8;
        double contentH = Slim ? 40 : 70;
        double cx = padX, cy = (h - contentH) / 2;
        double canvasX = cx;
        var art = info != null && ReferenceEquals(info.Art, _artSource) ? _artBitmap : null;
        if (!Slim || art != null)
        {
            var artBox = new Rect(cx, cy, contentH, contentH);
            if (art != null) DrawArtImage(context, art, artBox, 4);
            else DrawDisc(context, artBox, state.PlayState == PlayState.Playing, now);
            canvasX = cx + contentH + 8;
        }
        double canvasW = w - padX - canvasX;

        string hint = state.Tracks.Count == 0 ? Strings.LcdHintEmptyMouse : Strings.LcdHintPlayMouse;
        string titleText;
        if (current != null)
        {
            string name = current.Title;
            if (info?.Artist != null && !current.Title.Contains(info.Artist, StringComparison.OrdinalIgnoreCase))
                name = $"{info.Artist} - {current.Title}";
            titleText = $"{state.Current + 1}. {name}" + (current.DurationMs != null ? $" ({TrackInfo.FormatTime(current.DurationMs.Value)})" : "");
        }
        else titleText = hint;

        bool scroll = state.PlayState == PlayState.Playing || state.Tracks.Count == 0;
        bool showMessage = state.Message != null && now < state.MessageUntil;
        string text = showMessage ? state.Message! : titleText;
        int rate = engine?.OutputSampleRate ?? 0;
        bool active = state.PlayState != PlayState.Stopped && rate > 0;

        var contentClip = context.PushClip(new Rect(canvasX, cy, canvasW, contentH));
        try
        {
            // --- Time (seven-segment) ---
            double digitH = Slim ? 26 : 30;
            double timeY = Slim ? (contentH - digitH) / 2 : 0;
            double iconW = 11;
            double timeX = iconW + 7;
            bool blinkOff = state.PlayState == PlayState.Paused && (now / 500) % 2 == 0;
            bool lit = state.PlayState != PlayState.Stopped && !blinkOff;
            long pos = engine?.PositionMs() ?? 0;
            long? total = engine?.DurationMs();
            string timeStr = state.PlayState == PlayState.Stopped ? " 00:00"
                : state.ShowRemaining && total != null ? "-" + TrackInfo.FormatTime(Math.Max(0, total.Value - pos))
                : " " + TrackInfo.FormatTime(pos);
            double timeEnd = _digits.Draw(context, timeStr, canvasX + timeX, cy + timeY, digitH,
                RetroColors.Brush(RetroColors.Lcd), RetroColors.Brush(RetroColors.LcdDim), lit);

            // --- Status icon ---
            double iy = timeY + (digitH - iconW) / 2 + cy;
            var iconBrush = RetroColors.Brush(RetroColors.Lcd);
            switch (state.PlayState)
            {
                case PlayState.Playing:
                    context.DrawGeometry(iconBrush, null, Triangle(new Point(canvasX, iy), new Point(canvasX, iy + iconW), new Point(canvasX + iconW * 0.9, iy + iconW / 2)));
                    break;
                case PlayState.Paused:
                    context.DrawRectangle(iconBrush, null, new Rect(canvasX, iy, iconW * 0.32, iconW));
                    context.DrawRectangle(iconBrush, null, new Rect(canvasX + iconW * 0.58, iy, iconW * 0.32, iconW));
                    break;
                case PlayState.Stopped:
                    context.DrawRectangle(RetroColors.Brush(RetroColors.LcdHint), null, new Rect(canvasX, iy + 1, iconW * 0.9, iconW * 0.9));
                    break;
            }

            if (Slim)
            {
                double rx = timeEnd + 12;
                double rw = w - padX - rx;
                if (rw > 40)
                {
                    DrawMarquee(context, text, new Rect(rx, cy, rw, 22), showMessage || !scroll, now - _marqueeStart);
                    string line = state.Tracks.Count == 0 ? Strings.LcdTrackNone
                        : Strings.LcdTrack(state.Current >= 0 ? (state.Current + 1).ToString() : "-", state.Tracks.Count);
                    if (active && info?.BitrateKbps != null) line += $"  {info.BitrateKbps}K";
                    if (active) line += $"  {Khz(rate)}KHZ";
                    if (state.Queue.Count > 0) line += "  " + Strings.LcdQueue(state.Queue.Count);
                    var small = LcdText(line, Dims.Mono, 10, RetroColors.LcdHint, maxWidth: rw - 4);
                    context.DrawText(small, new Point(rx + 2, cy + 26));
                }
            }
            else
            {
                // --- Format badges right of the clock ---
                if (w - padX - timeEnd > 84)
                {
                    void Right(string s, double y, Color color)
                    {
                        var l = LcdText(s, Dims.Mono, 9.5, color, bold: true);
                        context.DrawText(l, new Point(w - padX - l.Width, cy + y));
                    }
                    Right(active && info?.BitrateKbps != null ? $"{info.BitrateKbps} KBPS" : "--- KBPS", 0,
                        active && info?.BitrateKbps != null ? RetroColors.Lcd : RetroColors.LcdDim);
                    Right(active ? $"{Khz(rate)} KHZ" : "-- KHZ", 11, active ? RetroColors.Lcd : RetroColors.LcdDim);
                    bool stereo = (engine?.OutputChannels ?? 0) >= 2;
                    Right(active && !stereo ? Strings.LcdMono : Strings.LcdStereo, 22, active ? RetroColors.Amber : RetroColors.LcdDim);
                }

                // --- Track info and state flags ---
                double infoY = digitH + 5;
                var repText = LcdText(Strings.LcdRepeat, Dims.Mono, 9.5, RetroColors.Lcd, bold: true);
                var shufText = LcdText(Strings.LcdShuffle, Dims.Mono, 9.5, RetroColors.Lcd, bold: true);
                double flagsX = w - padX - repText.Width - shufText.Width - 8;
                context.DrawText(LcdText(Strings.LcdShuffle, Dims.Mono, 9.5, state.Shuffle ? RetroColors.Amber : RetroColors.LcdDim, bold: true),
                    new Point(flagsX, cy + infoY));
                context.DrawText(LcdText(Strings.LcdRepeat, Dims.Mono, 9.5, state.Repeat ? RetroColors.Amber : RetroColors.LcdDim, bold: true),
                    new Point(w - padX - repText.Width, cy + infoY));

                string trackText = state.Tracks.Count == 0 ? Strings.LcdTrackNone
                    : Strings.LcdTrack(state.Current >= 0 ? (state.Current + 1).ToString() : "-", state.Tracks.Count);
                string volText = Strings.LcdVolume((int)Math.Round(state.Volume * 100));
                string queueText = state.Queue.Count > 0 ? "  " + Strings.LcdQueue(state.Queue.Count) : "";
                var infoClip = context.PushClip(new Rect(canvasX, cy + infoY, Math.Max(0, flagsX - 6 - canvasX), 14));
                try
                {
                    var line = LcdText($"{trackText}  {volText}{queueText}", Dims.Mono, 10, RetroColors.LcdHint,
                        maxWidth: Math.Max(0, flagsX - 6 - canvasX));
                    context.DrawText(line, new Point(canvasX, cy + infoY));
                }
                finally { infoClip.Dispose(); }

                DrawMarquee(context, text, new Rect(canvasX, cy + contentH - 21, canvasW, 21), showMessage || !scroll, now - _marqueeStart);
            }
        }
        finally { contentClip.Dispose(); }

        // Scanlines, reflection and edge stroke over the content.
        for (double y = inset + 2; y < h - inset; y += 3)
            context.DrawRectangle(RetroColors.Brush(Colors.Black, 0.16), null, new Rect(inset, y, area.Width, 1));
        var refl = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        refl.GradientStops.Add(new GradientStop(RetroColors.WithAlpha(Colors.White, 0.055), 0));
        refl.GradientStops.Add(new GradientStop(Colors.Transparent, 0.45));
        context.DrawRectangle(refl, null, area, 6);
        context.DrawRectangle(null, new Pen(RetroColors.Brush(RetroColors.Lcd, 0.07), 1), area, 6);

        base.Render(context);
    }

    private static string Khz(int rate) =>
        rate % 1000 == 0 ? (rate / 1000).ToString(CultureInfo.InvariantCulture)
                         : (rate / 1000f).ToString("0.0", CultureInfo.InvariantCulture);

    internal static Geometry Triangle(Point a, Point b, Point c)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(a, true);
            ctx.LineTo(b);
            ctx.LineTo(c);
            ctx.EndFigure(true);
        }
        return g;
    }

    internal static void DrawBezel(DrawingContext context, Rect bounds, double corner)
    {
        double r = corner;
        var edge = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        edge.GradientStops.Add(new GradientStop(RetroColors.Brush(Colors.Black, 0.85).Color, 0));
        edge.GradientStops.Add(new GradientStop(RetroColors.Brush(RetroColors.Edge, 0.7).Color, 1));
        context.DrawRectangle(edge, null, bounds, r + 1);
        context.DrawRectangle(RetroColors.Brush(Colors.Black), null, bounds.Inflate(-1.5), r);
    }

    /// <summary>The rolling title in a sunken field: stands still for a moment, then rolls in a seamless loop.</summary>
    private void DrawMarquee(DrawingContext context, string text, Rect at, bool fixedText, long elapsedMs)
    {
        context.DrawRectangle(RetroColors.Brush(RetroColors.MarqueeBg), null, at, 3);
        context.DrawRectangle(null, new Pen(RetroColors.Brush(RetroColors.Lcd, 0.10), 0.8), at, 3);
        // Measured without a width constraint (softWrap=false in the original) so the scroll decision
        // compares the full text width against the field.
        var layout = LcdText(text, Dims.Mono, 13, RetroColors.Lcd, bold: true);
        double ty = at.Y + (at.Height - layout.Height) / 2;
        double pad = 6;
        var marqueeClip = context.PushClip(new Rect(at.X + 2, at.Y, at.Width - 4, at.Height));
        try
        {
            if (fixedText || layout.Width <= at.Width - 2 * pad)
            {
                context.DrawText(layout, new Point(at.X + pad, ty));
            }
            else
            {
                var loop = LcdText(text + "   •   ", Dims.Mono, 13, RetroColors.Lcd, bold: true);
                double loopW = loop.Width;
                double offset = (Math.Max(0, elapsedMs - 1500) / 1000f * 30) % loopW;
                context.DrawText(loop, new Point(at.X + pad - offset, ty));
                context.DrawText(loop, new Point(at.X + pad - offset + loopW, ty));
            }
        }
        finally { marqueeClip.Dispose(); }
    }

    /// <summary>
    /// Decodes the current info's embedded artwork once (UI thread, from the Info setter — a
    /// one-off cost per track change, not per frame) and caches it by tag-buffer reference.
    /// Clearing when a track carries no art keeps the cache in sync with what Render displays.
    /// </summary>
    private void DecodeArt(NowPlaying? info)
    {
        var art = info?.Art;
        if (art == null || art.Length == 0)
        {
            if (_artSource != null || _artBitmap != null)
            {
                _artBitmap?.Dispose();
                _artBitmap = null;
                _artSource = null;
            }
            return;
        }
        if (ReferenceEquals(art, _artSource)) return; // already decoded (or failed) for this buffer
        try
        {
            _artBitmap?.Dispose();
            using var ms = new MemoryStream(art);
            _artBitmap = new Avalonia.Media.Imaging.Bitmap(ms);
        }
        catch (Exception)
        {
            // Undecodable/unsupported image: fall back to the drawn disc and don't retry each frame.
            _artBitmap = null;
        }
        _artSource = art;
    }

    /// <summary>
    /// Draws album art filling <paramref name="box"/> with ContentScale.Crop semantics (uniform
    /// scale to cover, centre-crop the overflow), a rounded clip and the ArtView black frame
    /// (alpha 0.55, 1.5dp) — parity with the Android reference's ArtView image branch.
    /// </summary>
    private static void DrawArtImage(DrawingContext context, Avalonia.Media.Imaging.Bitmap bmp, Rect box, double corner)
    {
        double iw = bmp.Size.Width, ih = bmp.Size.Height;
        if (iw <= 0 || ih <= 0 || box.Width <= 0 || box.Height <= 0) return;
        var source = CropSourceRect(iw, ih, box.Width, box.Height);
        var clip = context.PushClip(new RoundedRect(box, corner));
        try { context.DrawImage(bmp, source, box); }
        finally { clip.Dispose(); }
        context.DrawRectangle(null, new Pen(RetroColors.Brush(Colors.Black, 0.55), 1.5), box, corner);
    }

    /// <summary>
    /// ContentScale.Crop source rectangle: the centred region of an <paramref name="imageW"/>×
    /// <paramref name="imageH"/> image that covers a <paramref name="boxW"/>×<paramref name="boxH"/>
    /// box when scaled uniformly (overflow is cropped symmetrically). Pure so it is unit-testable.
    /// </summary>
    internal static Rect CropSourceRect(double imageW, double imageH, double boxW, double boxH)
    {
        double scale = Math.Max(boxW / imageW, boxH / imageH);
        double srcW = boxW / scale, srcH = boxH / scale;
        return new Rect((imageW - srcW) / 2, (imageH - srcH) / 2, srcW, srcH);
    }

    /// <summary>The drawn disc shown when no album art is available (spins while playing).</summary>
    private static void DrawDisc(DrawingContext context, Rect bounds, bool spinning, long now)
    {
        double px = 1;
        var c = new Point(bounds.Center.X, bounds.Center.Y);
        double r = Math.Min(bounds.Width, bounds.Height) / 2 - px;
        if (r <= 2) return;
        context.DrawRectangle(RetroColors.Brush(Color.Parse("#07100A")), null, bounds, 4);

        var disc = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
        };
        disc.GradientStops.Add(new GradientStop(Color.Parse("#16191C"), 0));
        disc.GradientStops.Add(new GradientStop(Color.Parse("#07080A"), 1));
        context.DrawEllipse(disc, null, c, r, r);

        // Grooves.
        for (double rr = r * 0.9; rr > r * 0.42; rr -= 3)
            context.DrawEllipse(null, new Pen(RetroColors.Brush(Colors.White, 0.045), 0.7), c, rr, rr);

        // Light reflections that rotate while playing.
        double angle = spinning ? (now % 1800) / 1800f * 360 : 35;
        for (int k = 0; k <= 1; k++)
        {
            var arc = ArcGeometry(c, r * 0.9, angle + k * 180 - 14, 28);
            context.DrawGeometry(null, new Pen(RetroColors.Brush(Colors.White, 0.10), 2), arc);
        }

        context.DrawEllipse(RetroColors.Brush(RetroColors.LcdHint, 0.85), null, c, r * 0.36, r * 0.36);
        context.DrawEllipse(null, new Pen(RetroColors.Brush(RetroColors.LcdDim), 1), c, r * 0.36, r * 0.36);
        context.DrawEllipse(RetroColors.Brush(Colors.Black), null, c, r * 0.07, r * 0.07);
        context.DrawRectangle(null, new Pen(RetroColors.Brush(RetroColors.Lcd, 0.12), 1), bounds, 4);
    }
}

/// <summary>
/// Seven-segment digits drawn as vectors (independent of system fonts), with faint glowing "off"
/// segments, ported from the Android reference's SevenSegment.
/// </summary>
internal sealed class SevenSegment
{
    private const int SegA = 1, SegB = 2, SegC = 4, SegD = 8, SegE = 16, SegF = 32, SegG = 64;
    private static readonly int[] Digits =
    {
        SegA | SegB | SegC | SegD | SegE | SegF,
        SegB | SegC,
        SegA | SegB | SegG | SegE | SegD,
        SegA | SegB | SegG | SegC | SegD,
        SegF | SegG | SegB | SegC,
        SegA | SegF | SegG | SegC | SegD,
        SegA | SegF | SegG | SegE | SegC | SegD,
        SegA | SegB | SegC,
        SegA | SegB | SegC | SegD | SegE | SegF | SegG,
        SegA | SegB | SegC | SegD | SegF | SegG,
    };

    private const double Slant = 0.09;

    private static void Seg(DrawingContext context, double cx, double cy, double len, double t, bool horizontal, double baseY, IBrush color)
    {
        double hl = len / 2, ht = t / 2;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            void P(double x, double y, bool first = false)
            {
                double sx = x + (baseY - y) * Slant;
                if (first) c.BeginFigure(new Point(sx, y), true);
                else c.LineTo(new Point(sx, y));
            }
            if (horizontal)
            {
                P(cx - hl, cy, true); P(cx - hl + ht, cy - ht); P(cx + hl - ht, cy - ht);
                P(cx + hl, cy); P(cx + hl - ht, cy + ht); P(cx - hl + ht, cy + ht);
            }
            else
            {
                P(cx, cy - hl, true); P(cx + ht, cy - hl + ht); P(cx + ht, cy + hl - ht);
                P(cx, cy + hl); P(cx - ht, cy + hl - ht); P(cx - ht, cy - hl + ht);
            }
            c.EndFigure(true);
        }
        context.DrawGeometry(color, null, g);
    }

    /// <summary>Draws text (digits, ':', '-', space) with digit height h; returns the x after the last glyph.</summary>
    public double Draw(DrawingContext context, string text, double x, double y, double h, IBrush on, IBrush off, bool lit)
    {
        double w = h * 0.52;
        double t = h * 0.115;
        double gap = h * 0.17;
        double g = t * 0.18;
        double cx = x;
        double baseY = y + h;

        foreach (char ch in text)
        {
            if (ch == ':')
            {
                double dw = t * 1.1;
                for (int k = 0; k <= 1; k++)
                {
                    double dy = y + h * (0.32 + k * 0.36);
                    double sx = cx + (baseY - dy) * Slant;
                    context.DrawRectangle(lit ? on : off, null, new Rect(sx, dy - dw / 2, dw, dw));
                }
                cx += dw + gap;
                continue;
            }

            int mask = ch switch
            {
                >= '0' and <= '9' => Digits[ch - '0'],
                '-' => SegG,
                _ => 0,
            };

            double x0 = cx + t / 2;
            double x1 = cx + w - t / 2;
            double y0 = y + t / 2;
            double y1 = y + h - t / 2;
            double ym = y + h / 2;
            double hLen = x1 - x0 - 2 * g;
            double vLen = ym - y0 - 2 * g;

            IBrush C(int bit) => lit && (mask & bit) != 0 ? on : off;

            if (ch == '-' || ch == ' ')
            {
                // The sign position has only the middle segment.
                Seg(context, (x0 + x1) / 2, ym, hLen, t, true, baseY, C(SegG));
                cx += w + gap;
                continue;
            }

            Seg(context, (x0 + x1) / 2, y0, hLen, t, true, baseY, C(SegA));
            Seg(context, x1, (y0 + ym) / 2, vLen, t, false, baseY, C(SegB));
            Seg(context, x1, (ym + y1) / 2, vLen, t, false, baseY, C(SegC));
            Seg(context, (x0 + x1) / 2, y1, hLen, t, true, baseY, C(SegD));
            Seg(context, x0, (ym + y1) / 2, vLen, t, false, baseY, C(SegE));
            Seg(context, x0, (y0 + ym) / 2, vLen, t, false, baseY, C(SegF));
            Seg(context, (x0 + x1) / 2, ym, hLen, t, true, baseY, C(SegG));
            cx += w + gap;
        }
        return cx - gap;
    }
}
