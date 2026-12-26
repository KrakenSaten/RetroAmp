using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace RetroAmp.App;

/// <summary>
/// M0 platform probe control. Draws a 64-band LED spectrum + LCD glass strip entirely in code
/// (Skia via Avalonia), driven at ~60 fps, and records frame-time statistics for the M0 evidence report.
/// Geometry only for M0 — the full LCD (text, ghost segments, clock) and the real PCM->FFT Analyzer
/// arrive in M1/M2. This validates the rendering platform, not the audio analysis.
/// </summary>
public sealed class M0SpectrumControl : Control
{
    private const int Bands = 64;
    private const int TargetFps = 60;

    private readonly float[] _bands = new float[Bands];
    private readonly float[] _peaks = new float[Bands];
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Frame-interval + draw-cost statistics (rolling window).
    private readonly Queue<double> _intervals = new();
    private long _frameCount;
    private double _lastRenderMs = -1;
    private readonly string _logPath;

    // Palette from the Android reference (Theme.kt).
    // Avalonia brushes need no explicit freeze for single-threaded (UI) drawing.
    private static readonly IBrush SpecBottom = MakeBrush("#22D95A");
    private static readonly IBrush SpecMid = MakeBrush("#F2D43A");
    private static readonly IBrush SpecTop = MakeBrush("#FF4A38");
    private static readonly IBrush PeakCap = MakeBrush("#E9ECF5");
    private static readonly IBrush LcdGlass = MakeBrush("#07130B");
    private static readonly IBrush LcdEdge = MakeBrush("#0B2B15");
    private static readonly IBrush Chassis = MakeBrush("#1B1C23");

    private static IBrush MakeBrush(string hex) => new SolidColorBrush(Color.Parse(hex));

    public M0SpectrumControl()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RetroAmp");
        Directory.CreateDirectory(dir);
        _logPath = Path.Combine(dir, "m0-frame-times.log");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / TargetFps) };
        _timer.Tick += (_, _) => { Animate(); InvalidateVisual(); };
        _timer.Start();
        Diag.Log("M0SpectrumControl constructed; animation timer started");
    }

    private void Animate()
    {
        double t = _clock.Elapsed.TotalSeconds;
        var rnd = Random.Shared;
        for (int i = 0; i < Bands; i++)
        {
            double f = i / (double)(Bands - 1);
            // Moving spectral shape: a few travelling sine components + mild noise.
            double v = 0.45 + 0.35 * Math.Sin(t * 2.1 + f * 7.0) * Math.Sin(t * 0.8 + i * 0.35)
                            + 0.12 * Math.Sin(t * 5.3 + f * 21.0);
            v += rnd.NextDouble() * 0.10;
            _bands[i] = (float)Math.Clamp(v, 0.0, 1.0);
            if (_bands[i] >= _peaks[i]) _peaks[i] = _bands[i];
            else _peaks[i] = Math.Max(_peaks[i] - 0.012f, _bands[i]); // peak hold + decay
        }
    }

    public override void Render(DrawingContext context)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        if (_lastRenderMs >= 0)
        {
            double interval = now - _lastRenderMs;
            if (interval > 0 && interval < 1000)
            {
                _intervals.Enqueue(interval);
                if (_intervals.Count > 600) _intervals.Dequeue();
            }
        }
        _lastRenderMs = now;
        _frameCount++;
        if (_frameCount == 1) Diag.Log("first Render() call — render loop is running");

        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) { base.Render(context); return; }

        double w = bounds.Width, h = bounds.Height;

        // Chassis background.
        context.DrawRectangle(Chassis, null, new Rect(0, 0, w, h));

        // LCD glass strip across the top.
        double lcdH = Math.Min(96, h * 0.22);
        context.DrawRectangle(LcdGlass, new Pen(LcdEdge, 2), new Rect(12, 12, w - 24, lcdH), 8);

        // Spectrum area below the LCD.
        double top = lcdH + 28;
        double areaH = h - top - 16;
        if (areaH <= 0) { base.Render(context); return; }

        double barW = w / Bands;
        for (int i = 0; i < Bands; i++)
        {
            float v = _bands[i];
            double barH = v * areaH;
            double x = i * barW;
            double y = h - 8 - barH;
            if (barH < 0.5) continue;
            var rect = new Rect(x + 1, y, Math.Max(1, barW - 2), barH);
            // Gradient by band height: green low, yellow mid, red high (per-band colour).
            IBrush brush = v < 0.5 ? SpecBottom : (v < 0.8 ? SpecMid : SpecTop);
            context.DrawRectangle(brush, null, rect);

            // Peak-hold cap.
            float pk = _peaks[i];
            if (pk > 0.02f)
            {
                double py = h - 8 - pk * areaH;
                context.DrawRectangle(PeakCap, null, new Rect(x + 1, py - 2, Math.Max(1, barW - 2), 2));
            }
        }

        // Log a statistics summary every 60 frames.
        if (_frameCount % 60 == 0) LogStats();

        base.Render(context);
    }

    private void LogStats()
    {
        if (_intervals.Count < 30) return;
        var sorted = _intervals.ToArray();
        Array.Sort(sorted);
        double p50 = Percentile(sorted, 0.50);
        double p95 = Percentile(sorted, 0.95);
        double p99 = Percentile(sorted, 0.99);
        double max = sorted[^1];
        double avgFps = 1000.0 / (sorted.Average());
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"frame={_frameCount} t={_clock.Elapsed.TotalSeconds:F1}s " +
            $"interval_ms p50={p50:F2} p95={p95:F2} p99={p99:F2} max={max:F2} avgFps={avgFps:F1}");
        try { File.AppendAllText(_logPath, sb.ToString() + Environment.NewLine); }
        catch { /* logging is best-effort; never crash the UI */ }
    }

    private static double Percentile(double[] sorted, double p)
    {
        int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }
}