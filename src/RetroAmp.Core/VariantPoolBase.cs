namespace RetroAmp.Core;

/// <summary>
/// Shared selection/wrapping/randomisation/auto-rotation logic for the built-in variant pools
/// of the WP G original visualizations (Liquid Chromium, Event Horizon, Infinite Architecture).
/// Mirrors the semantics of <see cref="CrystalNexusVariantPool"/> (WP F) exactly — the pools
/// plug into the same host wiring (persisted <c>VisPreset</c> index + <c>VisAuto</c> flag,
/// <c>[</c> / <c>]</c> stepping, <c>R</c> random, 30 s AUTO cadence) — but as one shared base so
/// the three new pools cannot drift apart. The verified Crystal Nexus pool is intentionally
/// left untouched. Pure logic (no GPU/UI): fully unit-testable.
/// </summary>
public abstract class VariantPoolBase<T>
{
    /// <summary>
    /// Auto-rotation pace in seconds. Matches MilkDrop's 30 s (projectM's own default and the
    /// Android reference's AUTO_PRESET_MS) and Crystal Nexus, so all preset-like modes feel
    /// consistent.
    /// </summary>
    public const double RotationIntervalSeconds = 30.0;

    private readonly IReadOnlyList<T> _variants;
    private readonly Random _rng;
    private int _index;
    private bool _autoRotate = true;
    private double _rotationClock;

    protected VariantPoolBase(IReadOnlyList<T> variants, Random? rng = null)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
            throw new ArgumentException("A variant pool needs at least one variant.", nameof(variants));
        _variants = variants;
        _rng = rng ?? new Random();
    }

    public IReadOnlyList<T> Variants => _variants;
    public int Count => _variants.Count;

    /// <summary>The normalised pool index of the current variant (what the host persists).</summary>
    public int Index => Wrap(_index);

    public bool AutoRotate => _autoRotate;

    /// <summary>The current variant (always set — the pool is built-in).</summary>
    public T Current => _variants[Index];

    private int Wrap(int index) => ((index % Count) + Count) % Count;

    /// <summary>
    /// Push the persisted selection + rotation flag (the host calls this on activation and
    /// whenever the owner changes it). Returns true when the selected variant actually changed.
    /// </summary>
    public bool PushState(int presetIndex, bool autoRotate)
    {
        int wrapped = Wrap(presetIndex);
        bool changed = wrapped != _index;
        _index = wrapped;
        _autoRotate = autoRotate;
        _rotationClock = 0;
        return changed;
    }

    /// <summary>Step the selection by delta (wraps through the pool). Returns true when changed.</summary>
    public bool StepPreset(int delta)
    {
        int next = Wrap(_index + delta);
        bool changed = next != _index;
        _index = next;
        _rotationClock = 0; // a manual change resets the auto-rotation timer
        return changed;
    }

    /// <summary>Select a different variant at random. No-op (returns false) with a single-variant pool.</summary>
    public bool RandomPreset()
    {
        if (Count < 2) return false;
        int next;
        do { next = _rng.Next(Count); } while (next == _index);
        _index = next;
        _rotationClock = 0;
        return true;
    }

    /// <summary>Select the variant at absolute index (wraps through the pool). Returns true when changed.</summary>
    public bool SelectPreset(int index)
    {
        int wrapped = Wrap(index);
        bool changed = wrapped != _index;
        _index = wrapped;
        _rotationClock = 0;
        return changed;
    }

    /// <summary>
    /// Advance the auto-rotation clock; when rotation is on and the interval elapses, step to the
    /// next variant. Returns true when the variant advanced (the host then persists it). Call once
    /// per rendered frame with the frame delta; the clock only runs while the visual is rendering.
    /// </summary>
    public bool AdvanceRotation(double dtSeconds)
    {
        if (!_autoRotate || Count < 2 || dtSeconds <= 0) return false;
        _rotationClock += dtSeconds;
        if (_rotationClock < RotationIntervalSeconds) return false;
        _rotationClock = 0;
        _index = Wrap(_index + 1);
        return true;
    }
}