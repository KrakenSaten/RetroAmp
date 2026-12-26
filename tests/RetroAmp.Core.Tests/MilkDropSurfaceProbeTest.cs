using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// Tests for the MILKDROP FB0 surface-scale probe decision logic (WP D option d, task
/// t_152ce6ed): synthetic readback measurements injected into the pure analysis/decision half
/// (MilkDropSurfaceProbe). The GL measurement half (MilkDropEngine.ProbeSurfaceScale) is
/// verified by the on-machine probe harness + live app smoke — it cannot be unit-tested
/// without a GL context. Requirements covered: 1:1 -> no latch; ~1/4 -> latch; borderline ->
/// the documented keep-and-log behaviour; failed/ambiguous measurement -> no latch.
/// </summary>
public class MilkDropSurfaceProbeTest
{
    private const int W = 100;
    private const int H = 80;
    private const byte PR = 0, PG = 255, PB = 0; // probe green
    private const int TOL = 10;

    /// <summary>Builds a tightly packed RGBA buffer (GL row order: row 0 = bottom) where the
    /// given rows are filled with the probe colour and all other rows are black.</summary>
    private static byte[] RowsColoured(int height, params int[] colouredRows)
    {
        var set = new HashSet<int>(colouredRows);
        var buf = new byte[W * height * 4];
        for (int y = 0; y < height; y++)
        {
            if (!set.Contains(y)) continue;
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                buf[i] = PR; buf[i + 1] = PG; buf[i + 2] = PB; buf[i + 3] = 255;
            }
        }
        return buf;
    }

    private static MilkDropSurfaceProbe.Coverage Measure(byte[] buf, int height) =>
        MilkDropSurfaceProbe.AnalyzeCoverage(buf, W, height, PR, PG, PB, TOL);

    // ---------------------------------------------------------------- verdict rules

    [Fact]
    public void FullCoverageIsHealthy()
    {
        var all = Enumerable.Range(0, H).ToArray();
        var cov = Measure(RowsColoured(H, all), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Healthy, verdict);
        Assert.Equal(1.0, ratio, 3);
        Assert.Contains("healthy", detail);
    }

    [Fact]
    public void QuarterCoverageIsDefective()
    {
        // The measured SPARX defect: content confined to the bottom quarter of the rows.
        var rows = Enumerable.Range(0, H / 4).ToArray(); // 0..19 of 80
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Defective, verdict);
        Assert.Equal(0.25, ratio, 3);
    }

    [Fact]
    public void HalfCoverageIsDefectiveInclusive()
    {
        var rows = Enumerable.Range(0, H / 2).ToArray(); // 0..39 of 80 -> ratio exactly 0.50
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out _);
        Assert.Equal(MilkDropSurfaceVerdict.Defective, verdict);
        Assert.Equal(0.50, ratio, 3);
    }

    [Fact]
    public void JustAboveDefectiveThresholdIsAmbiguous()
    {
        var rows = Enumerable.Range(0, 41).ToArray(); // 41/80 = 0.5125
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
        Assert.Contains("borderline", detail);
    }

    [Fact]
    public void BorderlineRatioKeepsMilkdrop()
    {
        var rows = Enumerable.Range(0, 56).ToArray(); // 56/80 = 0.70
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
        Assert.Contains("keeping MILKDROP", detail);
    }

    [Fact]
    public void JustBelowHealthyThresholdIsAmbiguous()
    {
        var rows = Enumerable.Range(0, 67).ToArray(); // 67/80 = 0.8375 < 0.85
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out _, out _);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
    }

    [Fact]
    public void HealthyThresholdInclusive()
    {
        var rows = Enumerable.Range(0, 68).ToArray(); // 68/80 = 0.85 exactly
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out double ratio, out _);
        Assert.Equal(MilkDropSurfaceVerdict.Healthy, verdict);
        Assert.Equal(0.85, ratio, 3);
    }

    [Fact]
    public void NoReadableRowsIsAmbiguous()
    {
        var cov = Measure(new byte[W * H * 4], H); // all black — nothing readable
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out _, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
        Assert.Contains("inconclusive", detail);
    }

    [Fact]
    public void CoverageNotBottomAnchoredIsAmbiguous()
    {
        var rows = Enumerable.Range(10, 40).ToArray(); // rows 10..49 — not anchored at GL row 0
        var cov = Measure(RowsColoured(H, rows), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, W, H, cov, null, out _, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
        Assert.Contains("not bottom-anchored", detail);
    }

    [Fact]
    public void MeasurementFailureIsAmbiguousAndNeverLatches()
    {
        var cov = default(MilkDropSurfaceProbe.Coverage);
        var verdict = MilkDropSurfaceProbe.Decide(false, W, H, cov, "GL error 0x0505", out _, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
        Assert.Contains("GL error 0x0505", detail);
        Assert.Contains("MILKDROP kept", detail);
    }

    [Fact]
    public void DegenerateWindowSizeIsAmbiguous()
    {
        var cov = Measure(RowsColoured(H, Enumerable.Range(0, H).ToArray()), H);
        var verdict = MilkDropSurfaceProbe.Decide(true, 0, 0, cov, null, out _, out _);
        Assert.Equal(MilkDropSurfaceVerdict.Ambiguous, verdict);
    }

    [Fact]
    public void DefectiveDetailCarriesDiagEvidence()
    {
        // The SPARX 596x692 measurement shape: content in GL rows 0..172 (fix-round E0).
        const int WW = 596, HH = 692;
        var buf = new byte[WW * HH * 4];
        for (int y = 0; y <= 172; y++)
            for (int x = 0; x < WW; x++)
            {
                int i = (y * WW + x) * 4;
                buf[i] = PR; buf[i + 1] = PG; buf[i + 2] = PB; buf[i + 3] = 255;
            }
        var cov = MilkDropSurfaceProbe.AnalyzeCoverage(buf, WW, HH, PR, PG, PB, TOL);
        var verdict = MilkDropSurfaceProbe.Decide(true, WW, HH, cov, null, out double ratio, out string detail);
        Assert.Equal(MilkDropSurfaceVerdict.Defective, verdict);
        Assert.Equal(173.0 / 692.0, ratio, 3);
        // The diag entry must carry the measured sizes + ratio + the latch decision.
        Assert.Contains("596x692", detail);
        Assert.Contains("173", detail);
        Assert.Contains("0.250", detail);
        Assert.Contains("Iris", detail);
        Assert.Contains("MILKDROP preserved for compatible drivers", detail);
    }

    // ---------------------------------------------------------------- analysis mechanics

    [Fact]
    public void AnalyzeCoverageRespectsPerChannelTolerance()
    {
        // Row 0: 60 px exact green + 20 px within tolerance + 20 px outside -> 80 matched (>50%).
        // Row 1: 50 px within tolerance + 50 px outside -> exactly 50% -> NOT counted (must exceed).
        var buf = new byte[W * 4 * 4];
        void Put(int y, int x, byte r, byte g, byte b)
        {
            int i = (y * W + x) * 4;
            buf[i] = r; buf[i + 1] = g; buf[i + 2] = b; buf[i + 3] = 255;
        }
        for (int x = 0; x < 60; x++) Put(0, x, PR, PG, PB);                       // exact
        for (int x = 60; x < 80; x++) Put(0, x, 8, 247, 6);                      // within tol (<=10)
        for (int x = 80; x < 100; x++) Put(0, x, 11, 244, 11);                   // outside tol
        for (int x = 0; x < 50; x++) Put(1, x, 5, 250, 5);                       // within tol
        for (int x = 50; x < 100; x++) Put(1, x, 200, 30, 200);                  // magenta-ish, outside
        var cov = MilkDropSurfaceProbe.AnalyzeCoverage(buf, W, 2, PR, PG, PB, TOL);
        Assert.Equal(130, cov.MatchedPixels);   // 80 (row 0) + 50 (row 1)
        Assert.Equal(1, cov.RowsAboveHalfWidth); // only row 0 exceeds half width
        Assert.Equal(0, cov.RowMin);
        Assert.Equal(0, cov.RowMax);
    }

    [Fact]
    public void AnalyzeCoverageIgnoresAlphaChannel()
    {
        // Alpha 0 everywhere must not affect matching (GL output alpha is undefined).
        var buf = new byte[W * H * 4];
        for (int i = 0; i < W * H; i++)
        {
            buf[i * 4] = PR; buf[i * 4 + 1] = PG; buf[i * 4 + 2] = PB; buf[i * 4 + 3] = 0;
        }
        var cov = Measure(buf, H);
        Assert.Equal(W * H, cov.MatchedPixels);
        Assert.Equal(H, cov.RowsAboveHalfWidth);
    }

    [Fact]
    public void AnalyzeCoverageDegenerateDimensionsReturnEmpty()
    {
        var cov = MilkDropSurfaceProbe.AnalyzeCoverage(Array.Empty<byte>(), 0, 0, PR, PG, PB, TOL);
        Assert.Equal(0, cov.MatchedPixels);
        Assert.Equal(-1, cov.RowMin);
        Assert.Equal(-1, cov.RowMax);
    }
}