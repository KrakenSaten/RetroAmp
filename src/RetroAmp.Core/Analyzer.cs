namespace RetroAmp.Core;

/// <summary>
/// Real-time analysis of the audio being played: FFT into logarithmic bands, waveform, stereo levels
/// and beat detection. Ported 1:1 from the Android reference (ui/vis/Analyzer.kt).
/// Everything is pre-allocated; <see cref="Update"/> is called once per frame from the UI thread and
/// allocates nothing.
/// </summary>
public sealed class Analyzer
{
    public const int FftSize = 2048;
    public const int BandCount = 64;
    public const int WaveLength = 192;
    public const int TrailCount = 3;

    private const int WaveStep = 4;
    private const int RmsN = 1024;
    private const double LowHz = 36.0;
    private const int BassBands = 14; // up to ~140 Hz

    private readonly IAudioTap _tap;

    /// <summary>The shared PCM source. PcmTap reads are position-based (stateless window
    /// lookups), so multi-reader use is safe by design — the MilkDrop engine (WP D) shares it.</summary>
    public IAudioTap Tap => _tap;

    private readonly float[] _inL = new float[FftSize];
    private readonly float[] _inR = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _mag = new float[FftSize / 2];

    private readonly float[] _window = new float[FftSize];
    private readonly float[] _cosT = new float[FftSize / 2];
    private readonly float[] _sinT = new float[FftSize / 2];
    private readonly int[] _rev = new int[FftSize];

    /// <summary>Smoothed band levels 0..1 (low -> high frequency) and peaks with hold.</summary>
    public float[] Bands { get; } = new float[BandCount];

    /// <summary>Peak-hold caps per band.</summary>
    public float[] Peaks { get; } = new float[BandCount];

    private readonly float[] _peakAge = new float[BandCount];
    private readonly float[] _peakVel = new float[BandCount];

    /// <summary>Triggered waveform (-1..1) and previous frames for the glow trail: trail[0] is newest.</summary>
    public float[] Wave { get; } = new float[WaveLength];
    public float[][] Trail { get; } = Enumerable.Range(0, TrailCount).Select(_ => new float[WaveLength]).ToArray();

    private float _trailTimer;

    /// <summary>Needle deflection 0..1 with VU ballistics, per channel.</summary>
    public float VuL { get; private set; }
    public float VuR { get; private set; }

    /// <summary>Combined level, bass and treble (0..1, smoothed) and the beat pulse decaying from 1 to 0.</summary>
    public float Level { get; private set; }
    public float Bass { get; private set; }
    public float Treble { get; private set; }
    public float Beat { get; private set; }

    /// <summary>Increments by one for every registered beat.</summary>
    public int BeatCount { get; private set; }

    /// <summary>True when there is nothing left to draw (everything has fallen still).</summary>
    public bool Silent { get; private set; } = true;

    /// <summary>True when the last <see cref="Update"/> had real audio data.</summary>
    public bool HasSignal { get; private set; }

    private long _lastNs;
    private float _fluxAvg;
    private float _prevBass;
    private float _sinceBeat = 1f;
    private float _agc = 0.3f;
    private int _bandRate;

    private readonly float[] _bandLo = new float[BandCount];
    private readonly float[] _bandHi = new float[BandCount];
    private readonly float[] _bandTilt = new float[BandCount];

    public Analyzer(IAudioTap tap)
    {
        _tap = tap;
        for (int i = 0; i < FftSize; i++)
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        for (int i = 0; i < FftSize / 2; i++)
        {
            _cosT[i] = (float)Math.Cos(-2.0 * Math.PI * i / FftSize);
            _sinT[i] = (float)Math.Sin(-2.0 * Math.PI * i / FftSize);
        }
        int bits = (int)Math.Log2(FftSize);
        for (int i = 0; i < FftSize; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++)
                if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
            _rev[i] = r;
        }
    }

    private void LayoutBands(int rate)
    {
        _bandRate = rate;
        double top = Math.Min(17000.0, rate * 0.46);
        double ratio = Math.Pow(top / LowHz, 1.0 / BandCount);
        double binHz = rate / (double)FftSize;
        for (int b = 0; b < BandCount; b++)
        {
            double f0 = LowHz * Math.Pow(ratio, b);
            double f1 = f0 * ratio;
            _bandLo[b] = (float)(f0 / binHz);
            _bandHi[b] = (float)(f1 / binHz);
            // Music falls roughly like pink noise; lift the treble so the whole spectrum stays alive.
            _bandTilt[b] = Math.Clamp((float)(3.6 * Math.Log(Math.Sqrt(f0 * f1) / 1000.0) / Math.Log(2.0)), -9f, 14f);
        }
    }

    public void Update(long nowNs, bool playing)
    {
        float dt = _lastNs == 0 ? 0.016f : Math.Clamp((float)((nowNs - _lastNs) / 1e9), 0.001f, 0.1f);
        _lastNs = nowNs;

        int rate = _tap.SampleRate;
        HasSignal = playing && rate > 0 && _tap.Read(_inL, _inR, true);
        if (HasSignal)
        {
            if (rate != _bandRate) LayoutBands(rate);
            Analyze(dt);
        }
        else
        {
            Decay(dt);
        }

        // Peaks: hold for a moment, then fall with increasing speed.
        bool any = false;
        for (int b = 0; b < BandCount; b++)
        {
            if (Bands[b] >= Peaks[b])
            {
                Peaks[b] = Bands[b]; _peakAge[b] = 0f; _peakVel[b] = 0f;
            }
            else
            {
                _peakAge[b] += dt;
                if (_peakAge[b] > 0.45f)
                {
                    _peakVel[b] += dt * 1.6f;
                    Peaks[b] = Math.Max(Bands[b], Peaks[b] - _peakVel[b] * dt);
                }
            }
            if (Peaks[b] > 0.004f) any = true;
        }

        Beat *= MathF.Exp(-dt * 7f);
        _sinceBeat += dt;
        Silent = !HasSignal && !any && VuL < 0.004f && VuR < 0.004f && Beat < 0.01f && Level < 0.004f;
    }

    private void Analyze(float dt)
    {
        float sumL = 0, sumR = 0, peak = 0;
        for (int i = 0; i < FftSize; i++)
        {
            float l = _inL[i];
            float r = _inR[i];
            float m = (l + r) * 0.5f;
            _re[i] = m;
            if (i >= FftSize - RmsN) { sumL += l * l; sumR += r * r; }
            float a = m < 0 ? -m : m;
            if (a > peak) peak = a;
        }
        float rmsL = MathF.Sqrt(sumL / RmsN);
        float rmsR = MathF.Sqrt(sumR / RmsN);

        // Waveform: find a rising zero crossing so the curve sits still, and gently boost quiet parts.
        int start = FftSize - WaveLength * WaveStep - 1;
        int searchFrom = FftSize - WaveLength * WaveStep - 640;
        for (int i = start; i > searchFrom + 1; i--)
        {
            if (_re[i - 1] < 0f && _re[i] >= 0f) { start = i; break; }
        }

        _agc += (Math.Max(peak, 0.05f) - _agc) * (1f - MathF.Exp(-dt * (peak > _agc ? 12f : 0.8f)));
        float gain = Math.Min(0.92f / _agc, 8f);

        _trailTimer += dt;
        if (_trailTimer >= 0.028f)
        {
            _trailTimer = 0f;
            float[] last = Trail[TrailCount - 1];
            for (int k = TrailCount - 1; k >= 1; k--) Trail[k] = Trail[k - 1];
            Trail[0] = last;
            Array.Copy(Wave, last, WaveLength);
        }
        for (int k = 0; k < WaveLength; k++)
        {
            float v = _re[start + k * WaveStep] * gain;
            Wave[k] = v > 1f ? 1f : v < -1f ? -1f : v;
        }

        Array.Clear(_im, 0, FftSize);
        for (int i = 0; i < FftSize; i++) _re[i] *= _window[i];
        Fft();
        float norm = 4f / FftSize;
        for (int i = 0; i < FftSize / 2; i++) _mag[i] = MathF.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]) * norm;

        float attack = 1f - MathF.Exp(-dt * 38f);
        float fall = dt * 1.35f;
        float bassSum = 0, trebleSum = 0;
        int bassN = 0, trebleN = 0;
        float all = 0;
        for (int b = 0; b < BandCount; b++)
        {
            float lo = _bandLo[b];
            float hi = _bandHi[b];
            float m;
            int i0 = (int)lo;
            int i1 = (int)hi;
            if (i1 <= i0)
            {
                // Narrower than one FFT bin: interpolate at the band's centre frequency.
                float c = (lo + hi) * 0.5f;
                int k = Math.Clamp((int)c, 1, FftSize / 2 - 2);
                float t = c - k;
                m = _mag[k] * (1f - t) + _mag[k + 1] * t;
            }
            else
            {
                m = 0f;
                for (int i = Math.Max(1, i0 + 1); i <= Math.Min(i1, FftSize / 2 - 1); i++)
                    if (_mag[i] > m) m = _mag[i];
            }
            float db = 20f * MathF.Log10(m + 1e-7f) + _bandTilt[b];
            float v = Math.Clamp((db + 70f) / 48f, 0f, 1f);
            float cur = Bands[b];
            Bands[b] = v > cur ? cur + (v - cur) * attack : Math.Max(v, cur - fall);
            all += Bands[b];
            if (b < BassBands) { bassSum += v; bassN++; }
            if (b >= BandCount - 20) { trebleSum += v; trebleN++; }
        }

        float bassNow = bassSum / bassN;
        Bass += (bassNow - Bass) * (1f - MathF.Exp(-dt * (bassNow > Bass ? 30f : 6f)));
        float trebleNow = trebleSum / trebleN;
        Treble += (trebleNow - Treble) * (1f - MathF.Exp(-dt * 14f));
        float levelNow = all / BandCount;
        Level += (levelNow - Level) * (1f - MathF.Exp(-dt * 10f));

        // Beat: a sudden rise in the bass compared with the recent normal.
        float flux = Math.Max(0f, bassNow - _prevBass);
        _prevBass = bassNow;
        if (flux > _fluxAvg * 2.2f + 0.035f && _sinceBeat > 0.16f && bassNow > 0.3f)
        {
            Beat = 1f;
            BeatCount++;
            _sinceBeat = 0f;
        }
        _fluxAvg += (flux - _fluxAvg) * (1f - MathF.Exp(-dt * 2.5f));

        // VU: -40 dB .. +3 dB over scale, with the slow integration of a real instrument.
        float vuK = 1f - MathF.Exp(-dt / 0.11f);
        VuL += (VuTarget(rmsL) - VuL) * vuK;
        VuR += (VuTarget(rmsR) - VuR) * vuK;
    }

    private static float VuTarget(float rms)
    {
        float vu = 20f * MathF.Log10(rms + 1e-6f) + 8f; // 0 VU at approx. -8 dBFS RMS, where the red zone starts
        return Math.Clamp((vu + 23f) / 32f, 0f, 1f);
    }

    private void Decay(float dt)
    {
        float fall = dt * 1.35f;
        for (int b = 0; b < BandCount; b++) Bands[b] = Math.Max(0f, Bands[b] - fall);
        float k = MathF.Exp(-dt * 6f);
        for (int i = 0; i < WaveLength; i++) Wave[i] *= k;
        foreach (var t in Trail) for (int i = 0; i < WaveLength; i++) t[i] *= k;
        float kv = 1f - MathF.Exp(-dt / 0.11f);
        VuL -= VuL * kv;
        VuR -= VuR * kv;
        Level *= k;
        Bass *= k;
        Treble *= k;
        _prevBass = 0f;
    }

    /// <summary>Radix-2 FFT in place over <c>_re</c>/<c>_im</c> (same algorithm as the Kotlin original).</summary>
    private void Fft()
    {
        int n = FftSize;
        for (int i = 0; i < n; i++)
        {
            int j = _rev[i];
            if (j > i) { ( _re[i], _re[j]) = (_re[j], _re[i]); }
        }
        int len = 2;
        while (len <= n)
        {
            int half = len >> 1;
            int step = n / len;
            int i = 0;
            while (i < n)
            {
                int k = 0;
                for (int j = i; j < i + half; j++)
                {
                    float wr = _cosT[k];
                    float wi = _sinT[k];
                    float xr = _re[j + half] * wr - _im[j + half] * wi;
                    float xi = _re[j + half] * wi + _im[j + half] * wr;
                    _re[j + half] = _re[j] - xr;
                    _im[j + half] = _im[j] - xi;
                    _re[j] += xr;
                    _im[j] += xi;
                    k += step;
                }
                i += len;
            }
            len <<= 1;
        }
    }
}
