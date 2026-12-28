using RetroAmp.App.Visualization;

namespace RetroAmp.App.Ui;

/// <summary>
/// Opt-in performance instrumentation for the perf/sync round (M0). Enabled with the environment
/// variable <c>RETROAMP_PERF=1</c>; when disabled the cost at the call sites is a single bool read.
///
/// It measures, on the UI thread: the frame-loop tick interval distribution and the per-stage cost
/// (analyser, GPU render, GPU readback + blit copy, CPU draw), and on the audio output thread the
/// PCM handoff timeline (wall time, presentation position, block size). Beats are logged together
/// with a snapshot of the recent handoffs so the audio→visualisation offset can be reconstructed
/// offline. Everything is written to the Diag log as compact, parseable lines:
/// <c>PERF</c> (tick summaries), <c>PERFBEAT</c>, <c>PERFSYNC</c> (handoff cadence), <c>PERFLAT</c>
/// (player latency properties — logged by WasapiOutput).
/// </summary>
internal static class PerfProbe
{
    public static readonly bool Enabled =
        Environment.GetEnvironmentVariable("RETROAMP_PERF") == "1";

    // ---- Tick instrumentation (UI thread only) ----

    private const int SummaryEveryTicks = 120;  // ~2 s at 60 fps
    private const int RingCapacity = 900;       // ~15 s of tick intervals at 60 fps
    private const double FrameBudgetMs = 16.7;

    private static int _ticks;
    private static long _prevDoneNs;    // set by TickDone (done-to-done period basis)
    private static int _windowTicks;
    private static long _overruns; // ticks whose own UI-thread cost exceeded the frame budget

    // Current-window stage accumulators (ns).
    private static long _analyzerNs, _renderNs, _readbackNs, _drawNs, _panelRenderNs, _totalNs;

    // Rings of recent samples for percentiles (tick period + per-tick handler total).
    private static readonly long[] _periods = new long[RingCapacity];
    private static readonly long[] _totals = new long[RingCapacity];
    private static int _ringPos, _ringCount;

    /// <summary>Records one completed tick: this tick's own UI-thread cost + the period since the
    /// previous tick completed. <paramref name="tickTotalNs"/> is the caller-measured tick cost.</summary>
    public static void TickDone(int modeIndex, string modeName, long tickTotalNs)
    {
        if (!Enabled) return;
        long now = VisRenderer.NowNs();
        if (_prevDoneNs != 0)
        {
            long periodNs = now - _prevDoneNs;
            _periods[_ringPos] = periodNs;
            double periodMs = periodNs / 1_000_000.0;
            if (periodMs > 100)
            {
                // Spike attribution: the period-max spikes (130-230 ms) appear in every mode,
                // CPU and GPU alike — record GC generation counts + working set at the spike.
                Diag.Log($"PERFSPIKE period={periodMs:F1}ms gc0={GC.CollectionCount(0)}"
                    + $" gc1={GC.CollectionCount(1)} gc2={GC.CollectionCount(2)}"
                    + $" ws={System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)}MB");
            }
        }
        _totals[_ringPos] = tickTotalNs;
        _ringPos = (_ringPos + 1) % RingCapacity;
        if (_ringCount < RingCapacity) _ringCount++;
        _prevDoneNs = now;
        if (tickTotalNs > (long)(FrameBudgetMs * 1_000_000)) _overruns++;

        _ticks++;
        _windowTicks++;
        _totalNs += tickTotalNs;
        if (_windowTicks >= SummaryEveryTicks)
        {
            EmitSummary(modeIndex, modeName);
            _windowTicks = 0;
            _analyzerNs = _renderNs = _readbackNs = _drawNs = _panelRenderNs = _totalNs = 0;
            _overruns = 0;
        }
    }

    public static void AnalyzerNs(long ns) { if (Enabled) _analyzerNs += ns; }
    public static void GpuStages(long renderNs, long readbackBlitNs)
    {
        if (!Enabled) return;
        _renderNs += renderNs;
        _readbackNs += readbackBlitNs; // ReadPixelsBgra + bitmap lock/copy counted together
    }
    public static void CpuDrawNs(long ns) { if (Enabled) _drawNs += ns; }
    public static void PanelRenderNs(long ns) { if (Enabled) _panelRenderNs += ns; }

    private static void EmitSummary(int mode, string modeName)
    {
        // Percentiles over the recent ring (sorted copy; UI thread, <=900 longs).
        long[] Sorted(long[] src)
        {
            var a = new long[_ringCount];
            Array.Copy(src, a, _ringCount);
            Array.Sort(a);
            return a;
        }
        long P(long[] s, int pct) => s[Math.Min(_ringCount - 1, (int)((long)_ringCount * pct / 100))];
        double ms(long ns) => ns / 1_000_000.0;
        int w = Math.Max(1, _windowTicks);
        var periods = Sorted(_periods);
        var totals = Sorted(_totals);
        Diag.Log($"PERF mode={mode} '{modeName}' ticks={_windowTicks}"
            + $" period_ms p50={ms(P(periods, 50)):F2} p95={ms(P(periods, 95)):F2} max={ms(P(periods, 100)):F2}"
            + $" total_ms avg={ms(_totalNs) / w:F2} p95={ms(P(totals, 95)):F2} max={ms(P(totals, 100)):F2}"
            + $" analyzer_ms={ms(_analyzerNs) / w:F2}"
            + $" render_ms={ms(_renderNs) / w:F2}"
            + $" readback_blit_ms={ms(_readbackNs) / w:F2}"
            + $" draw_ms={ms(_drawNs) / w:F2}"
            + $" panel_render_ms={ms(_panelRenderNs) / w:F2}"
            + $" overruns={_overruns}/{_windowTicks}");
    }

    // ---- Beat ↔ handoff correlation (sync instrumentation) ----

    private const int HandoffCapacity = 512;
    private static readonly object _handoffLock = new();
    private static readonly (long WallNs, long PtsMs, int Frames)[] _handoffs =
        new (long, long, int)[HandoffCapacity];
    private static int _handoffPos, _handoffCount;
    private static long _handoffTotal;
    private static long _lastHandoffWallNs;
    private static long _lastHandoffPtsMs;
    private static int _handoffGapCount;
    private static long _handoffGapSumNs, _handoffGapPtsSumMs;

    /// <summary>Called from the output thread for every PCM block handed to the device.</summary>
    public static void Handoff(long wallNs, long ptsMs, int frames)
    {
        if (!Enabled) return;
        lock (_handoffLock)
        {
            _handoffs[_handoffPos] = (wallNs, ptsMs, frames);
            _handoffPos = (_handoffPos + 1) % HandoffCapacity;
            if (_handoffCount < HandoffCapacity) _handoffCount++;
            _handoffTotal++;

            if (_lastHandoffWallNs != 0)
            {
                _handoffGapCount++;
                _handoffGapSumNs += wallNs - _lastHandoffWallNs;
                _handoffGapPtsSumMs += ptsMs - _lastHandoffPtsMs;
            }
            _lastHandoffWallNs = wallNs;
            _lastHandoffPtsMs = ptsMs;

            if (_handoffTotal % 256 == 0)
                Diag.Log($"PERFSYNC handoffs={_handoffTotal} lastPtsMs={ptsMs}"
                    + (_handoffGapCount > 0
                        ? $" wallGapMs={_handoffGapSumNs / 1e6 / _handoffGapCount:F2}"
                        + $" ptsGapMs={_handoffGapPtsSumMs / (double)_handoffGapCount:F2}"
                        : ""));
        }
    }

    /// <summary>Logs a beat detection with the wall time and a snapshot of the recent handoffs.</summary>
    public static void Beat(int count, long wallNs)
    {
        if (!Enabled) return;
        lock (_handoffLock)
        {
            int n = Math.Min(6, _handoffCount);
            var recent = new List<(long WallNs, long PtsMs, int Frames)>(n);
            for (int i = 1; i <= n; i++)
            {
                int idx = (_handoffPos - i + HandoffCapacity) % HandoffCapacity;
                recent.Add(_handoffs[idx]);
            }
            recent.Reverse();
            string dump = string.Join(" ", recent.Select(h => $"({h.WallNs},{h.PtsMs},{h.Frames})"));
            Diag.Log($"PERFBEAT count={count} wallNs={wallNs} handoffs=[{dump}]");
        }
    }
}