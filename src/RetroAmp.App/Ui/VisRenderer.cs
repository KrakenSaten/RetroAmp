using Avalonia;
using Avalonia.Media;
using RetroAmp.Core;

namespace RetroAmp.App.Ui;

/// <summary>
/// The drawing code for the three classic visualisation modes, ported from the Android reference's
/// VisRenderer. Paths and tables are reused between frames.
/// </summary>
internal sealed class VisRenderer
{
    private const int RING = 36;
    private static readonly Color Glass = Color.Parse("#050D08");
    private static readonly Color Trace = RetroColors.Lerp(RetroColors.Lcd, RetroColors.Cyan, 0.62);

    private readonly float[] _xs = new float[Analyzer.WaveLength + 1];
    private readonly float[] _ys = new float[Analyzer.WaveLength + 1];
    private readonly float[] _ringCos = new float[RING];
    private readonly float[] _ringSin = new float[RING];
    private readonly float[] _pingAge = { 9f, 9f, 9f, 9f };
    private readonly float[] _waveCos;
    private readonly float[] _waveSin;
    private int _lastBeat;
    private long _lastNs;
    private float _eyeL;
    private float _eyeR;

    public VisRenderer()
    {
        _waveCos = new float[Analyzer.WaveLength / 2 + 1];
        _waveSin = new float[Analyzer.WaveLength / 2 + 1];
        for (int i = 0; i <= Analyzer.WaveLength / 2; i++)
        {
            double a = 2.0 * Math.PI * i / (Analyzer.WaveLength / 2) - Math.PI / 2;
            _waveCos[i] = (float)Math.Cos(a);
            _waveSin[i] = (float)Math.Sin(a);
        }
        for (int i = 0; i < RING; i++)
        {
            // Bass at the top, treble at the bottom; mirrored about the vertical axis.
            double a = -Math.PI / 2 + (i + 0.5) / RING * Math.PI;
            _ringCos[i] = (float)Math.Cos(a);
            _ringSin[i] = (float)Math.Sin(a);
        }
    }

    public static long NowNs() =>
        System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000_000L / System.Diagnostics.Stopwatch.Frequency;

    private static Pen Pen(Color color, double alpha, double width) =>
        new(RetroColors.Brush(color, alpha), width) { LineCap = PenLineCap.Round };

    /// <summary>Draws the first <paramref name="count"/> points of xs/ys as connected line segments.</summary>
    private static void Polyline(DrawingContext context, int count, float[] xs, float[] ys, Color color, double alpha, double width)
    {
        var pen = Pen(color, alpha, width);
        for (int i = 0; i < count - 1; i++)
            context.DrawLine(pen, new Point(xs[i], ys[i]), new Point(xs[i + 1], ys[i + 1]));
    }

    /// <summary>A vertical gradient fixed to absolute coordinates, mapped onto a sub-range (per-bar LED fills).</summary>
    private static IBrush SegmentGradient(Rect area, Rect sub, params (double offset, Color color)[] stops)
    {
        double span = Math.Max(0.001, area.Height);
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        foreach (var (offset, color) in stops)
        {
            // Map the absolute stop position into the sub-range, clamping outside values to the edges.
            double mapped = (area.Y + offset * span - sub.Y) / Math.Max(0.001, sub.Height);
            mapped = Math.Clamp(mapped, 0, 1);
            brush.GradientStops.Add(new GradientStop(color, mapped));
        }
        // Ensure monotonic offsets with distinct stops at the edges.
        if (brush.GradientStops.Count == 0 || brush.GradientStops[0].Offset > 0)
            brush.GradientStops.Insert(0, new GradientStop(stops[0].color, 0));
        if (brush.GradientStops[^1].Offset < 1)
            brush.GradientStops.Add(new GradientStop(stops[^1].color, 1));
        return brush;
    }

    // ---------- A: spectrum ----------

    public void Spectrum(DrawingContext context, Analyzer a, double w, double h)
    {
        double top = 11; // room for the mode name
        double areaH = h - top;
        if (areaH < 6) return;
        double gap = 2;
        int count = Math.Clamp((int)((w + gap) / (7 + gap)), 10, Analyzer.BandCount);
        double barW = (w - (count - 1) * gap) / count;
        double segH = areaH > 70 ? 3 : 2;
        double step = segH + 1;
        int rows = Math.Max(3, (int)(areaH / step));
        double bottom = h;
        double areaTop = bottom - rows * step;

        // Base gradient stops (absolute, from areaTop to bottom).
        (double off, Color col)[] baseStops =
        {
            (0.00, RetroColors.SpectrumTop),
            (0.16, RetroColors.Amber),
            (0.36, RetroColors.SpectrumMid),
            (0.60, RetroColors.SpectrumBottom),
            (1.00, Color.Parse("#12B34A")),
        };

        // Unlit segments are faintly visible, like on a real LED panel.
        var faint = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
        foreach (var (off, col) in baseStops) faint.GradientStops.Add(new GradientStop(RetroColors.Brush(col, 0.085).Color, off));
        context.DrawRectangle(faint, null, new Rect(0, areaTop, w, rows * step));

        for (int i = 0; i < count; i++)
        {
            int b0 = i * Analyzer.BandCount / count;
            int b1 = Math.Max(b0 + 1, (i + 1) * Analyzer.BandCount / count);
            float v = 0, p = 0;
            for (int b = b0; b < b1; b++) { if (a.Bands[b] > v) v = a.Bands[b]; if (a.Peaks[b] > p) p = a.Peaks[b]; }
            double x = i * (barW + gap);
            int lit = (int)Math.Round(v * rows);
            if (lit > 0)
            {
                var barRect = new Rect(x, bottom - lit * step, barW, lit * step);
                var barBrush = SegmentGradient(new Rect(0, areaTop, w, rows * step), barRect, baseStops);
                context.DrawRectangle(barBrush, null, barRect);
            }
            int pr = (int)Math.Round(p * rows);
            if (pr > 0 && pr >= lit)
            {
                double y = bottom - pr * step;
                context.DrawRectangle(RetroColors.Brush(RetroColors.Peak, pr > lit ? 0.95 : 0.6), null, new Rect(x, y + 1, barW, segH));
            }
        }

        for (int r = 0; r <= rows; r++)
            context.DrawRectangle(RetroColors.Brush(Glass), null, new Rect(0, bottom - r * step, w, 1));
        for (int i = 1; i < count; i++)
            context.DrawRectangle(RetroColors.Brush(Glass), null, new Rect(i * (barW + gap) - gap, areaTop, gap, rows * step));
    }

    // ---------- B: oscilloscope ----------

    public void Scope(DrawingContext context, Analyzer a, double w, double h)
    {
        double cy = h / 2;
        // Grid like on a scope screen.
        var grid = Pen(RetroColors.Lcd, 0.07, 1);
        for (int k = 1; k <= 9; k++) context.DrawLine(grid, new Point(w * k / 10f, 0), new Point(w * k / 10f, h));
        for (int k = 1; k <= 3; k++) context.DrawLine(grid, new Point(0, h * k / 4f), new Point(w, h * k / 4f));
        context.DrawLine(Pen(RetroColors.Lcd, 0.16, 1), new Point(0, cy), new Point(w, cy));
        double tx = 0;
        while (tx <= w)
        {
            context.DrawLine(Pen(RetroColors.Lcd, 0.16, 1), new Point(tx, cy - 2), new Point(tx, cy + 2));
            tx += w / 50f;
        }

        double amp = h * 0.45;
        double dx = w / (Analyzer.WaveLength - 1);
        // Afterglow: older curves fainter.
        for (int k = Analyzer.TrailCount - 1; k >= 0; k--)
        {
            var tr = a.Trail[k];
            for (int i = 0; i < Analyzer.WaveLength; i++) { _xs[i] = (float)(i * dx); _ys[i] = (float)(cy - tr[i] * amp); }
            Polyline(context, Analyzer.WaveLength, _xs, _ys, Trace, 0.22f * (1f - k / (float)Analyzer.TrailCount), 1);
        }
        for (int i = 0; i < Analyzer.WaveLength; i++) { _xs[i] = (float)(i * dx); _ys[i] = (float)(cy - a.Wave[i] * amp); }
        float energy = Math.Min(1f, 0.55f + a.Level * 0.9f);
        Polyline(context, Analyzer.WaveLength, _xs, _ys, Trace, 0.2f * energy, 5.5);
        Polyline(context, Analyzer.WaveLength, _xs, _ys, RetroColors.Lerp(Trace, Colors.White, 0.35), 1, 1.8);
    }

    // ---------- C: Iris ----------

    public void Iris(DrawingContext context, Analyzer a, double w, double h)
    {
        long nowNs = NowNs();
        float dt = _lastNs == 0 ? 0.016f : (float)Math.Clamp((nowNs - _lastNs) / 1e9, 0, 0.1);
        _lastNs = nowNs;
        if (a.BeatCount != _lastBeat)
        {
            _lastBeat = a.BeatCount;
            int oldest = 0;
            for (int k = 0; k < _pingAge.Length; k++) if (_pingAge[k] > _pingAge[oldest]) oldest = k;
            _pingAge[oldest] = 0f;
        }

        var c = new Point(w / 2, h / 2);
        double radius = Math.Min(h / 2, Math.Max(w * 0.25, Math.Min(w / 2, 70))) - 1;
        double r0 = radius * 0.6;
        double r1 = radius;
        float pulse = 1f + a.Beat * 0.035f;

        // Beats send out faint sonar rings.
        for (int k = 0; k < _pingAge.Length; k++)
        {
            float t = _pingAge[k] / 0.8f;
            if (t < 1f)
            {
                double pr = r0 + (Math.Max(w, h) * 0.62 - r0) * t;
                context.DrawEllipse(null, Pen(RetroColors.Lcd, 0.16 * (1 - t) * (1 - t), 2), c, pr, pr);
            }
            _pingAge[k] += dt;
        }

        // VU meters on each side when there is room.
        double side = (w - 2 * radius) / 2 - 8;
        if (side >= 64)
        {
            double gw = Math.Min(side, h * 1.3);
            double gh = Math.Min(h * 0.92, gw * 0.74);
            Gauge(context, new Rect((side - gw) / 2, (h - gh) / 2, gw, gh), a.VuL, "L");
            Gauge(context, new Rect(w - side + (side - gw) / 2, (h - gh) / 2, gw, gh), a.VuR, "R");
        }

        // Radial spectrum in LED segments.
        double ring = r1 - r0;
        context.DrawEllipse(null, Pen(RetroColors.Lcd, 0.045, ring), c, (r0 + r1) / 2, (r0 + r1) / 2);
        context.DrawEllipse(null, Pen(RetroColors.Lcd, 0.12, 1), c, r1, r1);
        double seg = Math.Max(2, ring / 9f);
        // Segments are coloured by length (green near the eye, amber towards the rim); a per-segment
        // solid colour keeps the radial falloff correct without gradient pens per stroke.
        double stroke = Math.PI * (r0 + ring * 0.45) / RING * 0.72;

        for (int i = 0; i < RING; i++)
        {
            int b0 = i * Analyzer.BandCount / RING;
            int b1 = Math.Max(b0 + 1, (i + 1) * Analyzer.BandCount / RING);
            float v = 0, p = 0;
            for (int b = b0; b < b1; b++) { if (a.Bands[b] > v) v = a.Bands[b]; if (a.Peaks[b] > p) p = a.Peaks[b]; }
            double len = Math.Round(v * ring / seg) * seg;
            double pk = r0 + p * ring;
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                double ux = _ringCos[i] * sgn;
                double uy = _ringSin[i];
                if (len > 0)
                {
                    // Colour by segment length: green near the eye, amber/red towards the rim.
                    float t = (float)(len / ring);
                    Color col = t < 0.5
                        ? RetroColors.Lerp(RetroColors.SpectrumBottom, RetroColors.SpectrumMid, t * 2)
                        : RetroColors.Lerp(RetroColors.SpectrumMid, RetroColors.Amber, (t - 0.5) * 2);
                    context.DrawLine(Pen(col, 1, stroke),
                        new Point(c.X + ux * r0, c.Y + uy * r0),
                        new Point(c.X + ux * (r0 + len), c.Y + uy * (r0 + len)));
                }
                if (p > 0.03f)
                {
                    context.DrawLine(Pen(RetroColors.Peak, 0.8, stroke),
                        new Point(c.X + ux * (pk - 1), c.Y + uy * (pk - 1)),
                        new Point(c.X + ux * (pk + 1), c.Y + uy * (pk + 1)));
                }
            }
        }

        // Segment division: thin dark rings over the columns.
        for (double gr = r0 + seg; gr < r1 - 1; gr += seg)
            context.DrawEllipse(null, Pen(Glass, 1, 1), c, gr, gr);

        // The waveform bent into a ring around the eye.
        double rw = r0 * 0.86;
        double wa = r0 * 0.11;
        int n = Analyzer.WaveLength / 2;
        for (int k = 0; k <= n; k++)
        {
            int i = (k % n) * 2;
            float taper = (float)Math.Sin(Math.PI * (k % n) / n);
            double rr = rw + a.Wave[i] * wa * Math.Min(1f, taper * 3f);
            _xs[k] = (float)(c.X + _waveCos[k] * rr);
            _ys[k] = (float)(c.Y + _waveSin[k] * rr);
        }
        Polyline(context, n + 1, _xs, _ys, Trace, 0.2, 4.5);
        Polyline(context, n + 1, _xs, _ys, Trace, 0.95, 1.4);

        // Magic eye: phosphor disc with two shadow sectors that close as the level rises (L/R channel).
        _eyeL += (a.VuL - _eyeL) * (1f - (float)Math.Exp(-dt * 18f));
        _eyeR += (a.VuR - _eyeR) * (1f - (float)Math.Exp(-dt * 18f));
        double re = r0 * 0.7 * pulse;
        float glow = Math.Min(1f, 0.5f + a.Level * 0.7f + a.Beat * 0.2f);
        context.DrawEllipse(RetroColors.Brush(RetroColors.Lcd, 0.10 * glow), null, c, re * 1.12, re * 1.12);

        var eye = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
        };
        eye.GradientStops.Add(new GradientStop(RetroColors.Lerp(Color.Parse("#0A3A1A"), RetroColors.Lcd, 0.25 * glow), 0));
        eye.GradientStops.Add(new GradientStop(RetroColors.Lerp(Color.Parse("#0E5A28"), RetroColors.Lcd, glow), 0.55));
        eye.GradientStops.Add(new GradientStop(RetroColors.Lerp(Color.Parse("#0B3F1C"), RetroColors.Lcd, 0.55 * glow), 0.9));
        eye.GradientStops.Add(new GradientStop(Color.Parse("#06200F"), 1));
        context.DrawEllipse(eye, null, c, re, re);

        var shadow = Color.Parse("#02100A");
        double sweepL = 6 + (1 - _eyeL) * 96;
        double sweepR = 6 + (1 - _eyeR) * 96;
        DrawPie(context, c, re, 180 - sweepL / 2 - 4, sweepL + 8, RetroColors.Brush(shadow, 0.4));
        DrawPie(context, c, re, 180 - sweepL / 2, sweepL, RetroColors.Brush(shadow, 0.92));
        DrawPie(context, c, re, -sweepR / 2 - 4, sweepR + 8, RetroColors.Brush(shadow, 0.4));
        DrawPie(context, c, re, -sweepR / 2, sweepR, RetroColors.Brush(shadow, 0.92));
        context.DrawEllipse(null, Pen(Colors.Black, 0.7, 1.5), c, re, re);

        double cap = re * 0.3;
        var capBrush = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.35, 0.35, RelativeUnit.Relative),
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.65, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.65, RelativeUnit.Relative),
        };
        capBrush.GradientStops.Add(new GradientStop(Color.Parse("#20242A"), 0));
        capBrush.GradientStops.Add(new GradientStop(Color.Parse("#07080A"), 1));
        context.DrawEllipse(capBrush, null, c, cap, cap);
        context.DrawEllipse(RetroColors.Brush(Colors.White, 0.35), null, new Point(c.X - cap * 0.35, c.Y - cap * 0.35), cap * 0.16, cap * 0.16);
        context.DrawEllipse(null, Pen(RetroColors.Lcd, 0.3 * glow, 1), c, cap, cap);

        // Glass reflection over the eye.
        context.DrawGeometry(null,
            new Pen(RetroColors.Brush(Colors.White, 0.10), 2) { LineCap = PenLineCap.Round },
            LcdDisplay.ArcGeometry(c, re * 0.82, 200, 70));
    }

    /// <summary>Filled pie sector (Android drawArc with useCenter = true).</summary>
    private static void DrawPie(DrawingContext context, Point c, double r, double startDeg, double sweepDeg, IBrush brush)
    {
        double a0 = startDeg * Math.PI / 180;
        double a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(c, true);
            ctx.LineTo(p0);
            ctx.ArcTo(p1, new Size(r, r), 0, Math.Abs(sweepDeg) > 180,
                sweepDeg > 0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
            ctx.EndFigure(true);
        }
        context.DrawGeometry(brush, null, g);
    }

    /// <summary>Analogue VU meter: warm backlit scale, red zone and needle with inertia.</summary>
    private void Gauge(DrawingContext context, Rect at, float value, string channel)
    {
        double r = 5;
        context.DrawRectangle(RetroColors.Brush(Colors.Black), null, at.Inflate(2), 7);
        var warm = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        warm.GradientStops.Add(new GradientStop(Color.Parse("#FFE7A8"), 0));
        warm.GradientStops.Add(new GradientStop(Color.Parse("#F2B95A"), 0.5));
        warm.GradientStops.Add(new GradientStop(Color.Parse("#B9772A"), 1));
        context.DrawRectangle(warm, null, at, r);

        var pivot = new Point(at.Center.X, at.Bottom + at.Height * 0.02);
        double rs = at.Height * 0.74;
        var ink = Color.Parse("#1B1408");
        double span = 47;

        using (context.PushClip(at))
        {
            context.DrawGeometry(null, Pen(ink, 1, 1.2),
                LcdDisplay.ArcGeometry(pivot, rs, -90 - span, span * 2 * 0.72));
            context.DrawGeometry(null, Pen(Color.Parse("#C0281A"), 1, 3.5),
                LcdDisplay.ArcGeometry(pivot, rs, -90 - span + span * 2 * 0.72, span * 2 * 0.28));
            for (int k = 0; k <= 10; k++)
            {
                double ang = (-90.0 - span + span * 2 * k / 10.0) * Math.PI / 180;
                double ca = Math.Cos(ang), sa = Math.Sin(ang);
                bool longTick = k % 2 == 0;
                double inner = rs - (longTick ? 7 : 4);
                context.DrawLine(Pen(k >= 8 ? Color.Parse("#C0281A") : ink, 1, longTick ? 1.4 : 1),
                    new Point(pivot.X + ca * inner, pivot.Y + sa * inner),
                    new Point(pivot.X + ca * rs, pivot.Y + sa * rs));
            }
            var vuLabel = LcdDisplay.LcdText("VU", Dims.Label, 9, ink, bold: true);
            context.DrawText(vuLabel, new Point(at.Center.X - vuLabel.Width / 2, at.Y + at.Height * 0.5));
            var chLabel = LcdDisplay.LcdText(channel, Dims.Label, 9, ink, bold: true);
            context.DrawText(chLabel, new Point(at.X + 6, at.Bottom - chLabel.Height - 3));

            // Needle with shadow.
            double ang2 = (-90.0 - span + span * 2.0 * Math.Clamp(value, 0f, 1f) * 1.03) * Math.PI / 180;
            var tip = new Point(pivot.X + Math.Cos(ang2) * rs * 1.06, pivot.Y + Math.Sin(ang2) * rs * 1.06);
            context.DrawLine(Pen(Colors.Black, 0.25, 2), new Point(pivot.X + 2, pivot.Y + 2), new Point(tip.X + 2, tip.Y + 2));
            context.DrawLine(Pen(Color.Parse("#14100A"), 1, 1.6), pivot, tip);
            context.DrawEllipse(RetroColors.Brush(Color.Parse("#14100A")), null, new Point(pivot.X, at.Bottom), at.Height * 0.1, at.Height * 0.1);

            // Top lamp.
            bool hot = value > 0.86f;
            var led = new Point(at.Right - 9, at.Y + 9);
            if (hot) context.DrawEllipse(RetroColors.Brush(Color.Parse("#FF3B25"), 0.3), null, led, 6, 6);
            context.DrawEllipse(RetroColors.Brush(hot ? Color.Parse("#FF3B25") : Color.Parse("#5A1A10")), null, led, 3, 3);
        }

        // Glass reflections and edge.
        var refl = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        refl.GradientStops.Add(new GradientStop(RetroColors.WithAlpha(Colors.White, 0.28), 0));
        refl.GradientStops.Add(new GradientStop(Colors.Transparent, 0.4));
        context.DrawRectangle(refl, null, at, r);
        var shade = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        shade.GradientStops.Add(new GradientStop(Colors.Transparent, 0.6));
        shade.GradientStops.Add(new GradientStop(RetroColors.WithAlpha(Colors.Black, 0.3), 1));
        context.DrawRectangle(shade, null, at, r);
        context.DrawRectangle(null, Pen(Colors.Black, 0.6, 1), at, r);
    }
}
