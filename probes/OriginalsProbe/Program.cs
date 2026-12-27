using RetroAmp.App.Visualization;
using RetroAmp.Core;

namespace RetroAmp.OriginalsProbe;

/// <summary>
/// WP G verification harness for the additional original visualizations (Liquid Chromium,
/// Event Horizon, Infinite Architecture). Runs headlessly (no desktop input) on the REAL code
/// path: the visualizations + GpuBackend (D3D11) + the shared Analyzer, fed by a synthetic
/// musical PCM tap (the same track as the WP F Crystal Nexus probe, so beat counts are
/// comparable). For every built-in variant it renders a short "track", captures representative
/// frames to PNG, and measures full-frame coverage — the hard acceptance criterion (the D3D11
/// offscreen path must render full-frame on SPARX). Additionally it measures the audio-vs-silent
/// coupling ratio (frame-to-frame change with music vs. with silence, WP D precedent) and the
/// per-frame render+readback cost at the probe size and at a realistic panel size (the 60 FPS
/// budget — measured, not assumed, per the WP K rule). Prints a metrics table and a JSON report.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        // Technical output (metrics table + JSON report) must be culture-invariant: the host
        // locale (nb-NO, Europe/Oslo) would otherwise render decimal commas and produce
        // invalid JSON. Rendering is unaffected.
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

        string outDir = args.Length > 0 ? args[0]
            : Path.Combine(Path.GetTempPath(), "retroamp-originals-probe");
        Directory.CreateDirectory(outDir);

        // Render at a realistic visualiser-panel aspect (16:9), device pixels.
        const int W = 960, H = 540;
        const int Frames = 200;          // ~9.3 s of synthetic audio (2048 samples/frame @ 44.1k)
        // Capture moments across the track's slow sub-bass swell (period 5 s of audio time):
        // f81 ~ quiet (sub minimum), f135 ~ energetic (sub maximum), f40/f180 mid-cycle.
        int[] captureAt = { 40, 81, 135, 180 };

        // The visuals under test (append per WP G stage). Variant counts/names come from the
        // pure Core pools so the probe can never drift from the shipped variant lists.
        var visuals = new VisualSpec[]
        {
            new("LIQUID CHROMIUM", "liquid-chromium", () => new LiquidChromiumVisual(),
                LiquidChromiumVariantPool.BuiltIn.Select(v => v.Name).ToArray()),
            new("EVENT HORIZON", "event-horizon", () => new EventHorizonVisual(),
                EventHorizonVariantPool.BuiltIn.Select(v => v.Name).ToArray()),
            new("INFINITE ARCHITECTURE", "infinite-architecture", () => new InfiniteArchitectureVisual(),
                InfiniteArchitectureVariantPool.BuiltIn.Select(v => v.Name).ToArray()),
        };

        Console.WriteLine($"Originals probe (WP G) — {W}x{H}, {Frames} frames/variant, out={outDir}");
        Console.WriteLine($"Visuals: {string.Join(", ", visuals.Select(v => v.Name))}");

        var report = new List<VisualReport>();
        var bgra = new byte[W * H * 4];

        foreach (var spec in visuals)
        {
            Console.WriteLine();
            Console.WriteLine($"=== {spec.Name} ===");
            var visual = spec.Factory();

            // Re-Init safety: initialize, render a few frames, shut down, re-initialize at a new
            // size, render again (mode switches / resizes / DPI changes must be safe).
            visual.Initialize(W, H, 1.5);
            long now = 0;
            var warmAnalyzer = new Analyzer(new SyntheticTap());
            for (int i = 0; i < 5; i++)
            {
                now += 16_000_000;
                warmAnalyzer.Update(now, true);
                visual.RenderFrame(MakeFrame(warmAnalyzer, now));
            }
            visual.Shutdown();
            visual.Initialize(W, H, 1.5); // re-init after shutdown
            Console.WriteLine("Re-Init safety: shutdown + re-initialize OK.");

            var pv = (IPresetVisualization)visual;
            var variantReports = new List<VariantReport>();

            for (int variant = 0; variant < spec.VariantNames.Length; variant++)
            {
                // Select the variant through the public preset API (no auto-rotation during capture).
                pv.PushState(variant, autoRotate: false);
                string varName = pv.CurrentPresetName;
                if (varName != spec.VariantNames[variant])
                    throw new InvalidOperationException(
                        $"Variant {variant}: expected '{spec.VariantNames[variant]}', pool reports '{varName}'.");

                now = 0; // fresh timeline per variant
                var frameStats = new List<FrameMetrics>();
                // One analyzer + tap per variant run (the envelopes must accumulate across frames).
                var tap = new SyntheticTap();
                var analyzer = new Analyzer(tap);
                for (int i = 0; i < Frames; i++)
                {
                    now += 16_000_000;
                    analyzer.Update(now, true);
                    visual.RenderFrame(MakeFrame(analyzer, now));

                    if (captureAt.Contains(i) || i == Frames - 1)
                    {
                        visual.ReadPixelsBgra(bgra);
                        var m = FrameMetrics.Compute(W, H, bgra);
                        frameStats.Add(m);
                        if (captureAt.Contains(i))
                            Png.WriteBgra(Path.Combine(outDir,
                                $"{spec.Slug}_{varName.ToLowerInvariant()}_f{i:D3}.png"), W, H, bgra);
                    }
                }

                variantReports.Add(new VariantReport
                {
                    Variant = variant,
                    Name = varName,
                    Frames = frameStats.Count,
                    MeanLuminance = frameStats.Average(f => f.MeanLuminance),
                    LitFraction = frameStats.Average(f => f.LitFraction),
                    BBoxX = frameStats.Average(f => f.BBoxWidthFrac),
                    BBoxY = frameStats.Average(f => f.BBoxHeightFrac),
                    GridLit = frameStats.Average(f => f.GridLitFraction),
                    EdgeMin = frameStats.Min(f => FrameMetrics.Min4(f.EdgeTop, f.EdgeBottom, f.EdgeLeft, f.EdgeRight)),
                    PeakLuminance = frameStats.Max(f => f.MeanLuminance),
                });
            }

            // Audio-vs-silent coupling (signature variant): how much more does the frame change
            // with music than with silence? (WP D precedent: 1.54x.)
            double coupling = MeasureCoupling(visual, W, H);

            // Frame cost at the probe size and at a realistic panel size (RenderFrame +
            // ReadPixelsBgra = the host's real per-frame GPU path, WP B measured 0.25-0.89 ms
            // readback at up to 4K on top of the render).
            var timingSmall = MeasureTiming(visual, W, H);
            var timingPanel = MeasureTiming(visual, 720, 900);

            report.Add(new VisualReport
            {
                Name = spec.Name,
                Slug = spec.Slug,
                Variants = variantReports,
                Coupling = coupling,
                TimingProbe = timingSmall,
                TimingPanel = timingPanel,
            });

            visual.Dispose();
        }

        // Audio-reactivity of the shared analysis itself (proves the signal drives the envelopes).
        var audio = MeasureAudioReactivity();

        Console.WriteLine();
        Console.WriteLine($"{"visual",-18} {"variant",-16} {"meanLum",8} {"litFrac",8} {"bboxX",7} {"bboxY",7} {"gridLit",8} {"edgeMin",8}");
        foreach (var vr in report)
            foreach (var r in vr.Variants)
                Console.WriteLine($"{vr.Name,-18} {r.Name,-16} {r.MeanLuminance,8:F2} {r.LitFraction,8:F3} {r.BBoxX,7:F3} {r.BBoxY,7:F3} {r.GridLit,8:F3} {r.EdgeMin,8:F2}");
        Console.WriteLine();
        foreach (var vr in report)
            Console.WriteLine($"{vr.Name}: coupling {vr.Coupling:F2}x (music vs silence) — " +
                              $"frame cost probe {vr.TimingProbe.W}x{vr.TimingProbe.H}: mean {vr.TimingProbe.MeanMs:F2} ms / max {vr.TimingProbe.MaxMs:F2} ms — " +
                              $"panel {vr.TimingPanel.W}x{vr.TimingPanel.H}: mean {vr.TimingPanel.MeanMs:F2} ms / max {vr.TimingPanel.MaxMs:F2} ms");
        Console.WriteLine();
        Console.WriteLine($"Audio envelopes over the track: bass {audio.BassMin:F3}..{audio.BassMax:F3}, " +
                          $"level {audio.LevelMin:F3}..{audio.LevelMax:F3}, treble {audio.TrebleMin:F3}..{audio.TrebleMax:F3}, " +
                          $"mid {audio.MidMin:F3}..{audio.MidMax:F3}, beats {audio.BeatCount}");
        Console.WriteLine();

        // Full-frame verdict per variant: content must span the frame, not a corner.
        bool allFullFrame = report.All(vr => vr.Variants.All(r =>
            r.BBoxX >= 0.80 && r.BBoxY >= 0.80 && r.GridLit >= 0.70 && r.EdgeMin >= 0.5));
        Console.WriteLine(allFullFrame
            ? "FULL-FRAME VERDICT: PASS — every variant spans the frame (bbox >= 0.80, grid >= 0.70, edges lit)."
            : "FULL-FRAME VERDICT: CHECK — see table (a variant may be intentionally dim at the edges).");

        // Write a JSON report for the record.
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine($"  \"size\": [{W}, {H}],");
        sb.AppendLine($"  \"framesPerVariant\": {Frames},");
        sb.AppendLine($"  \"fullFramePass\": {(allFullFrame ? "true" : "false")},");
        sb.AppendLine("  \"visuals\": [");
        for (int i = 0; i < report.Count; i++)
        {
            var vr = report[i];
            sb.AppendLine($"    {{ \"name\": \"{vr.Name}\", \"slug\": \"{vr.Slug}\", \"coupling\": {vr.Coupling:F3},");
            sb.AppendLine($"      \"timingProbe\": {{ \"meanMs\": {vr.TimingProbe.MeanMs:F3}, \"maxMs\": {vr.TimingProbe.MaxMs:F3} }},");
            sb.AppendLine($"      \"timingPanel\": {{ \"meanMs\": {vr.TimingPanel.MeanMs:F3}, \"maxMs\": {vr.TimingPanel.MaxMs:F3} }},");
            sb.AppendLine("      \"variants\": [");
            for (int j = 0; j < vr.Variants.Count; j++)
            {
                var r = vr.Variants[j];
                sb.AppendLine($"        {{ \"variant\": {r.Variant}, \"name\": \"{r.Name}\", \"meanLuminance\": {r.MeanLuminance:F3}, \"litFraction\": {r.LitFraction:F4}, \"bboxX\": {r.BBoxX:F4}, \"bboxY\": {r.BBoxY:F4}, \"gridLit\": {r.GridLit:F4}, \"edgeMin\": {r.EdgeMin:F3} }}{(j < vr.Variants.Count - 1 ? "," : "")}");
            }
            sb.AppendLine("      ]");
            sb.AppendLine($"    }}{(i < report.Count - 1 ? "," : "")}");
        }
        sb.AppendLine("  ],");
        sb.AppendLine($"  \"audio\": {{ \"bass\": [{audio.BassMin:F3}, {audio.BassMax:F3}], \"level\": [{audio.LevelMin:F3}, {audio.LevelMax:F3}], \"treble\": [{audio.TrebleMin:F3}, {audio.TrebleMax:F3}], \"mid\": [{audio.MidMin:F3}, {audio.MidMax:F3}], \"beats\": {audio.BeatCount} }}");
        sb.Append("}");
        File.WriteAllText(Path.Combine(outDir, "report.json"), sb.ToString());
        Console.WriteLine($"Report written to {Path.Combine(outDir, "report.json")}");

        return allFullFrame ? 0 : 2;
    }

    private static VisualizationFrame MakeFrame(Analyzer analyzer, long nowNs) =>
        new(analyzer, nowNs, 0.016, 960, 540, true);

    /// <summary>
    /// Audio-vs-silent coupling: render the signature variant for 100 frames with the synthetic
    /// music track, then 100 frames with silence (zeros), and compare the mean frame-to-frame
    /// luminance change (subsampled 2x2). Ratio = music / silence: how much the music adds to
    /// the visual motion above the ambient animation. (WP D measured 1.54x the same way.)
    /// </summary>
    private static double MeasureCoupling(IGpuVisualization visual, int w, int h)
    {
        var pv = (IPresetVisualization)visual;
        pv.PushState(0, autoRotate: false);
        const int Frames = 100;
        var bgra = new byte[w * h * 4];
        var prev = new byte[w * h * 4];

        double MusicDelta()
        {
            long now = 0;
            var tap = new SyntheticTap();
            var analyzer = new Analyzer(tap);
            double sum = 0;
            int pairs = 0;
            bool havePrev = false;
            for (int i = 0; i < Frames; i++)
            {
                now += 16_000_000;
                analyzer.Update(now, true);
                visual.RenderFrame(MakeFrameSize(analyzer, now, w, h));
                visual.ReadPixelsBgra(bgra);
                if (havePrev) { sum += MeanAbsLumaDiff(w, h, prev, bgra); pairs++; }
                Array.Copy(bgra, prev, bgra.Length);
                havePrev = true;
            }
            return pairs > 0 ? sum / pairs : 0;
        }

        double SilenceDelta()
        {
            long now = 0;
            var tap = new SilentTap();
            var analyzer = new Analyzer(tap);
            double sum = 0;
            int pairs = 0;
            bool havePrev = false;
            for (int i = 0; i < Frames; i++)
            {
                now += 16_000_000;
                analyzer.Update(now, true);
                visual.RenderFrame(MakeFrameSize(analyzer, now, w, h));
                visual.ReadPixelsBgra(bgra);
                if (havePrev) { sum += MeanAbsLumaDiff(w, h, prev, bgra); pairs++; }
                Array.Copy(bgra, prev, bgra.Length);
                havePrev = true;
            }
            return pairs > 0 ? sum / pairs : 0;
        }

        double music = MusicDelta();
        double silence = SilenceDelta();
        return silence > 1e-6 ? music / silence : double.PositiveInfinity;
    }

    /// <summary>Mean absolute luminance difference between two BGRA frames (subsampled 2x2).</summary>
    private static double MeanAbsLumaDiff(int w, int h, byte[] a, byte[] b)
    {
        double sum = 0;
        int n = 0;
        for (int y = 0; y < h; y += 2)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x += 2)
            {
                int i = row + x * 4;
                double la = 0.2126 * a[i + 2] + 0.7152 * a[i + 1] + 0.0722 * a[i];
                double lb = 0.2126 * b[i + 2] + 0.7152 * b[i + 1] + 0.0722 * b[i];
                sum += Math.Abs(la - lb);
                n++;
            }
        }
        return n > 0 ? sum / n : 0;
    }

    /// <summary>
    /// Per-frame cost of the host's real GPU path (RenderFrame + ReadPixelsBgra, the same pair
    /// VisualizerPanel.BlitGpu runs every frame) over 60 frames with music on.
    /// </summary>
    private static (double MeanMs, double MaxMs, int W, int H) MeasureTiming(
        IGpuVisualization visual, int w, int h)
    {
        visual.Initialize(w, h, 1.5); // re-init at the timing size (resize path)
        var pv = (IPresetVisualization)visual;
        pv.PushState(0, autoRotate: false);

        var bgra = new byte[w * h * 4];
        const int Frames = 60;
        long now = 0;
        var tap = new SyntheticTap();
        var analyzer = new Analyzer(tap);

        // Warm-up frames (first-frame shader/driver costs must not skew the measurement).
        for (int i = 0; i < 5; i++)
        {
            now += 16_000_000;
            analyzer.Update(now, true);
            visual.RenderFrame(MakeFrameSize(analyzer, now, w, h));
            visual.ReadPixelsBgra(bgra);
        }

        double sum = 0, max = 0;
        for (int i = 0; i < Frames; i++)
        {
            now += 16_000_000;
            analyzer.Update(now, true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            visual.RenderFrame(MakeFrameSize(analyzer, now, w, h));
            visual.ReadPixelsBgra(bgra);
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            sum += ms;
            if (ms > max) max = ms;
        }
        return (sum / Frames, max, w, h);
    }

    private static VisualizationFrame MakeFrameSize(Analyzer analyzer, long nowNs, int w, int h) =>
        new(analyzer, nowNs, 0.016, w, h, true);

    /// <summary>Run the analysis alone (no rendering) to capture envelope ranges + beat count.</summary>
    private static (float BassMin, float BassMax, float LevelMin, float LevelMax,
                   float TrebleMin, float TrebleMax, float MidMin, float MidMax, int BeatCount)
        MeasureAudioReactivity()
    {
        var tap = new SyntheticTap();
        var analyzer = new Analyzer(tap);
        float bMin = 1, bMax = 0, lMin = 1, lMax = 0, tMin = 1, tMax = 0, mMin = 1, mMax = 0;
        long now = 0;
        for (int i = 0; i < 200; i++)
        {
            now += 16_000_000;
            analyzer.Update(now, true);
            bMin = Math.Min(bMin, analyzer.Bass); bMax = Math.Max(bMax, analyzer.Bass);
            lMin = Math.Min(lMin, analyzer.Level); lMax = Math.Max(lMax, analyzer.Level);
            tMin = Math.Min(tMin, analyzer.Treble); tMax = Math.Max(tMax, analyzer.Treble);
            float m = VisSpectrum.MidLevel(analyzer);
            mMin = Math.Min(mMin, m); mMax = Math.Max(mMax, m);
        }
        return (bMin, bMax, lMin, lMax, tMin, tMax, mMin, mMax, analyzer.BeatCount);
    }

    private sealed record VisualSpec(string Name, string Slug, Func<IGpuVisualization> Factory, string[] VariantNames);

    private sealed class VisualReport
    {
        public string Name = "";
        public string Slug = "";
        public List<VariantReport> Variants = new();
        public double Coupling;
        public (double MeanMs, double MaxMs, int W, int H) TimingProbe;
        public (double MeanMs, double MaxMs, int W, int H) TimingPanel;
    }

    private sealed class VariantReport
    {
        public int Variant;
        public string Name = "";
        public int Frames;
        public double MeanLuminance;
        public double LitFraction;
        public double BBoxX;
        public double BBoxY;
        public double GridLit;
        public double EdgeMin;
        public double PeakLuminance;
    }

    private struct FrameMetrics
    {
        public double MeanLuminance;
        public double LitFraction;
        public double BBoxWidthFrac;
        public double BBoxHeightFrac;
        public double GridLitFraction;
        public double EdgeTop, EdgeBottom, EdgeLeft, EdgeRight;

        public static double Min4(double a, double b, double c, double d) => Math.Min(Math.Min(a, b), Math.Min(c, d));

        public static FrameMetrics Compute(int w, int h, byte[] bgra)
        {
            double sum = 0;
            int lit = 0;
            int minX = w, maxX = -1, minY = h, maxY = -1;
            // 4x4 grid occupancy.
            var gridHit = new bool[4, 4];
            // Edge-band luminance accumulators (outer ~8% margin).
            int band = Math.Max(2, (int)(Math.Min(w, h) * 0.08));
            double topSum = 0, bottomSum = 0, leftSum = 0, rightSum = 0;
            int topN = 0, bottomN = 0, leftN = 0, rightN = 0;

            const double threshold = 2.0; // out of 255
            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x * 4;
                    byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                    double y9 = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    sum += y9;
                    if (y9 > threshold)
                    {
                        lit++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        gridHit[Math.Min(3, y * 4 / h), Math.Min(3, x * 4 / w)] = true;
                    }
                    if (y < band) { topSum += y9; topN++; }
                    if (y >= h - band) { bottomSum += y9; bottomN++; }
                    if (x < band) { leftSum += y9; leftN++; }
                    if (x >= w - band) { rightSum += y9; rightN++; }
                }
            }

            int total = w * h;
            var m = new FrameMetrics
            {
                MeanLuminance = sum / total,
                LitFraction = (double)lit / total,
                BBoxWidthFrac = maxX >= 0 ? (double)(maxX - minX + 1) / w : 0,
                BBoxHeightFrac = maxY >= 0 ? (double)(maxY - minY + 1) / h : 0,
                GridLitFraction = CountGrid(gridHit) / 16.0,
                EdgeTop = topN > 0 ? topSum / topN : 0,
                EdgeBottom = bottomN > 0 ? bottomSum / bottomN : 0,
                EdgeLeft = leftN > 0 ? leftSum / leftN : 0,
                EdgeRight = rightN > 0 ? rightSum / rightN : 0,
            };
            return m;
        }

        private static int CountGrid(bool[,] gridHit)
        {
            int n = 0;
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) if (gridHit[y, x]) n++;
            return n;
        }
    }
}

/// <summary>
/// Synthetic musical PCM tap: a 120 BPM kick + sustained sub-bass + a mid chord pad + eighth-note
/// hi-hat noise. Drives the shared Analyzer's bass/treble/level envelopes, the 64-band spectrum and
/// beat detection, so the harness exercises genuine audio-reactivity without real music files.
/// Identical to the WP F Crystal Nexus probe's tap so beat counts are comparable.
/// </summary>
internal sealed class SyntheticTap : IAudioTap
{
    public int SampleRate { get; } = 44100;

    private long _pos;
    private readonly float[] _noise;

    public SyntheticTap()
    {
        _noise = new float[SampleRate];
        var rnd = new Random(1234);
        for (int i = 0; i < _noise.Length; i++) _noise[i] = (float)(rnd.NextDouble() * 2.0 - 1.0);
    }

    public bool Read(float[] outL, float[] outR, bool playing)
    {
        if (!playing) return false;
        int n = outL.Length;
        double rate = SampleRate;
        for (int i = 0; i < n; i++)
        {
            double s = Sample(_pos / rate);
            _pos++;
            outL[i] = (float)s;
            outR[i] = (float)(s * 0.96 + 0.04 * Sample((_pos) / rate)); // slight decorrelation
        }
        return true;
    }

    private double Sample(double t)
    {
        const double beatPeriod = 0.5; // 120 BPM
        double tBeat = t % beatPeriod;

        // Kick: decaying low sine with a slight pitch drop -> bass flux transient (beat detection).
        double kickFreq = 58.0 - 22.0 * Math.Min(1.0, tBeat / 0.18);
        double kick = Math.Sin(2.0 * Math.PI * kickFreq * tBeat) * Math.Exp(-tBeat * 15.0) * 0.9;

        // Sustained sub-bass (drives the bass envelope between kicks).
        double sub = Math.Sin(2.0 * Math.PI * 46.0 * t) * 0.30 * (0.7 + 0.3 * Math.Sin(2.0 * Math.PI * 0.2 * t));

        // Mid chord pad (A-C#-E) for the mid bands.
        double mid = (Math.Sin(2.0 * Math.PI * 220.0 * t)
                    + Math.Sin(2.0 * Math.PI * 277.2 * t)
                    + Math.Sin(2.0 * Math.PI * 329.6 * t)) * 0.10;

        // Hi-hat: white-noise burst every eighth note (0.25 s), fast decay -> treble.
        double tHat = t % 0.25;
        int ni = (int)(t * SampleRate) % _noise.Length;
        double hat = _noise[ni] * Math.Exp(-tHat * 55.0) * 0.26;

        double s = kick + sub + mid + hat;
        return Math.Clamp(s, -1.0, 1.0);
    }
}

/// <summary>Silent PCM tap (zeros): the coupling baseline — the analyzer decays to rest and the
/// visual's ambient animation is all that moves.</summary>
internal sealed class SilentTap : IAudioTap
{
    public int SampleRate { get; } = 44100;
    public bool Read(float[] outL, float[] outR, bool playing)
    {
        if (!playing) return false;
        Array.Clear(outL);
        Array.Clear(outR);
        return true;
    }
}

/// <summary>Minimal dependency-free PNG writer (RGB, 8-bit) using the BCL ZLibStream.</summary>
internal static class Png
{
    public static void WriteBgra(string path, int w, int h, byte[] bgra)
    {
        using var fs = File.Create(path);
        fs.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // IHDR: width, height, bit depth 8, colour type 2 (RGB), compression/filter/interlace 0.
        var ihdr = new byte[13];
        Be(ihdr, 0, (uint)w);
        Be(ihdr, 4, (uint)h);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // colour type RGB
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        Chunk(fs, "IHDR", ihdr);

        // IDAT: zlib-compressed scanlines (filter byte 0 + RGB per pixel, converted from BGRA).
        int stride = w * 3;
        var raw = new byte[h * (stride + 1)];
        for (int y = 0; y < h; y++)
        {
            int rawRow = y * (stride + 1);
            raw[rawRow] = 0; // filter: None
            int srcRow = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                raw[rawRow + 1 + x * 3 + 0] = bgra[srcRow + x * 4 + 2]; // R
                raw[rawRow + 1 + x * 3 + 1] = bgra[srcRow + x * 4 + 1]; // G
                raw[rawRow + 1 + x * 3 + 2] = bgra[srcRow + x * 4 + 0]; // B
            }
        }
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw);
            compressed = ms.ToArray();
        }
        Chunk(fs, "IDAT", compressed);
        Chunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void Be(byte[] b, int off, uint v)
    {
        b[off] = (byte)(v >> 24); b[off + 1] = (byte)(v >> 16); b[off + 2] = (byte)(v >> 8); b[off + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        Be(len, 0, (uint)data.Length);
        s.Write(len, 0, 4);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, 4);
        s.Write(data, 0, data.Length);
        uint crc = Crc32(typeBytes, data);
        var crcBytes = new byte[4];
        Be(crcBytes, 0, crc);
        s.Write(crcBytes, 0, 4);
    }

    private static readonly uint[] CrcTable = BuildCrc();
    private static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
    private static uint Crc32(byte[] type, byte[] data)
    {
        uint c = 0xFFFFFFFF;
        for (int i = 0; i < type.Length; i++) c = CrcTable[(c ^ type[i]) & 0xFF] ^ (c >> 8);
        for (int i = 0; i < data.Length; i++) c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}