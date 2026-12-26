namespace RetroAmp.Core;

using System.Globalization;

/// <summary>Verdict of the one-shot MILKDROP FB0 surface-scale probe (WP D option d).</summary>
public enum MilkDropSurfaceVerdict
{
    /// <summary>The surface covers the window ~1:1 — MILKDROP renders full-frame.</summary>
    Healthy,
    /// <summary>The surface is defectively small — the engine latches to Iris for the session.</summary>
    Defective,
    /// <summary>Measurement inconclusive or borderline — MILKDROP is kept (a false latch loses the feature).</summary>
    Ambiguous,
}

/// <summary>
/// Pure analysis + decision logic for the MILKDROP default-framebuffer surface-scale probe
/// (WP D option d, task t_152ce6ed; owner decision 2026-12-26).
///
/// Root cause (fix round t_fcf6b632, E0-E4, re-measured 2026-12-26): the ARM64 NVIDIA ICD
/// (graphics component 621.14) allocates the WGL window-surface default framebuffer at ~1/4
/// the requested size per axis and renders the full frame into it at that reduced scale;
/// glReadPixels then wraps the narrow surface horizontally. There is no direct GL query for
/// the default-FB size, so the engine measures it empirically: a known-colour full-frame
/// raster fill + readback row-coverage analysis (MilkDropEngine.ProbeSurfaceScale). This
/// class contains ONLY the pure half — unit-tested with injected measurements; the GL half
/// stays in the App engine.
///
/// Documented decision rules (task §4.1):
/// - measurement failed (GL error / exception)      -> Ambiguous (keep MILKDROP, log)
/// - no rows above half-width coverage               -> Ambiguous (keep MILKDROP, log)
/// - coverage not anchored at GL row 0 (bottom)      -> Ambiguous (unexpected geometry)
/// - vertical coverage ratio >= <see cref="HealthyRatio"/> -> Healthy
/// - vertical coverage ratio <= <see cref="DefectiveRatio"/> -> Defective (latch to Iris)
/// - in between (borderline)                         -> Ambiguous (keep MILKDROP, log)
/// The thresholds bracket the measured defect (0.25) and the healthy case (~1.0) with wide
/// margins; the ambiguous middle keeps MILKDROP because a false latch loses the feature
/// entirely, while the persisted VisMode stays MILKDROP either way (auto-upgrade on a
/// driver fix or a compatible machine).
/// </summary>
public static class MilkDropSurfaceProbe
{
    /// <summary>Vertical coverage ratio at or above this counts as a healthy 1:1 surface.</summary>
    public const double HealthyRatio = 0.85;

    /// <summary>Vertical coverage ratio at or below this is the defective small-surface case
    /// (the measured defect is 0.25 per axis; 0.50 leaves generous margin for edge effects).</summary>
    public const double DefectiveRatio = 0.50;

    /// <summary>Row-coverage statistics of a known-colour readback (GL row order: row 0 = bottom).</summary>
    /// <param name="MatchedPixels">Total pixels matching the target colour (per-channel tolerance).</param>
    /// <param name="RowsAboveHalfWidth">Rows whose matched coverage exceeds half the row width.</param>
    /// <param name="RowMin">First (lowest) row index above half-width coverage, or -1 when none.</param>
    /// <param name="RowMax">Last (highest) row index above half-width coverage, or -1 when none.</param>
    public readonly record struct Coverage(int MatchedPixels, int RowsAboveHalfWidth, int RowMin, int RowMax);

    /// <summary>
    /// Analyses a glReadPixels RGBA buffer (tightly packed, GL row order: row 0 = bottom):
    /// counts pixels matching the target colour within a per-channel tolerance and finds the
    /// rows whose matched coverage exceeds half the row width. A row counts only above half
    /// width so partially-written/garbage rows cannot fake coverage.
    /// </summary>
    public static Coverage AnalyzeCoverage(ReadOnlySpan<byte> rgba, int width, int height,
        byte targetR, byte targetG, byte targetB, int tolerance)
    {
        if (width <= 0 || height <= 0) return new Coverage(0, 0, -1, -1);
        if (tolerance < 0) tolerance = 0;
        int matched = 0, rowsAbove = 0, rowMin = -1, rowMax = -1;
        int halfWidth = width / 2;
        for (int y = 0; y < height; y++)
        {
            int rowMatched = 0;
            int rowOffset = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = rowOffset + x * 4;
                if (Abs(rgba[i] - targetR) <= tolerance
                    && Abs(rgba[i + 1] - targetG) <= tolerance
                    && Abs(rgba[i + 2] - targetB) <= tolerance)
                    rowMatched++;
            }
            matched += rowMatched;
            if (rowMatched > halfWidth)
            {
                rowsAbove++;
                if (rowMin < 0) rowMin = y;
                rowMax = y;
            }
        }
        return new Coverage(matched, rowsAbove, rowMin, rowMax);
    }

    /// <summary>
    /// Applies the documented decision rules (see the class remarks). Returns the verdict and
    /// writes the vertical coverage ratio and a diag-ready detail string to the out parameters.
    /// </summary>
    public static MilkDropSurfaceVerdict Decide(bool measurementOk, int windowWidth, int windowHeight,
        Coverage coverage, string? measurementError, out double ratio, out string detail)
    {
        ratio = 0;
        if (!measurementOk)
        {
            detail = "surface probe measurement failed" +
                     (string.IsNullOrEmpty(measurementError) ? "" : ": " + measurementError) +
                     " — MILKDROP kept (no latch; a false latch loses the feature)";
            return MilkDropSurfaceVerdict.Ambiguous;
        }
        if (windowWidth <= 0 || windowHeight <= 0)
        {
            detail = $"surface probe: degenerate window size {windowWidth}x{windowHeight} — MILKDROP kept (no latch)";
            return MilkDropSurfaceVerdict.Ambiguous;
        }
        if (coverage.RowsAboveHalfWidth == 0 || coverage.RowMax < 0)
        {
            detail = "surface probe: no readable rows above half-width coverage — measurement inconclusive; MILKDROP kept (no latch)";
            return MilkDropSurfaceVerdict.Ambiguous;
        }
        if (coverage.RowMin != 0)
        {
            detail = $"surface probe: coverage not bottom-anchored (GL rows {coverage.RowMin}..{coverage.RowMax} of {windowHeight}) — unexpected geometry; MILKDROP kept (no latch)";
            return MilkDropSurfaceVerdict.Ambiguous;
        }

        int coveredRows = coverage.RowMax - coverage.RowMin + 1;
        ratio = coveredRows / (double)windowHeight;
        // Invariant formatting: diag entries are technical artifacts and must be locale-stable.
        string ratioStr = ratio.ToString("F3", CultureInfo.InvariantCulture);
        if (ratio >= HealthyRatio)
        {
            detail = $"surface probe: healthy — full-frame coverage (GL rows 0..{coverage.RowMax} of {windowHeight}, ratio {ratioStr})";
            return MilkDropSurfaceVerdict.Healthy;
        }
        if (ratio <= DefectiveRatio)
        {
            int fbH = coveredRows;
            int fbW = (int)Math.Round(windowWidth * ratio);
            detail = $"FB0 surface defect detected: readable coverage GL rows 0..{coverage.RowMax} of {windowHeight} " +
                     $"(vertical ratio {ratioStr}; inferred FB0 ~{fbW}x{fbH} vs window {windowWidth}x{windowHeight}, " +
                     $"uniform-scale model per fix-round E0) — latching to Iris for this session; " +
                     $"MILKDROP preserved for compatible drivers";
            return MilkDropSurfaceVerdict.Defective;
        }
        detail = $"borderline surface ratio {ratioStr} (coverage GL rows 0..{coverage.RowMax} of {windowHeight}) — " +
                 $"keeping MILKDROP for this session (no latch; borderline ratios are documented as keep-and-log)";
        return MilkDropSurfaceVerdict.Ambiguous;
    }

    private static int Abs(int v) => v < 0 ? -v : v;
}