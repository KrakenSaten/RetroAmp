namespace RetroAmp.Core;

/// <summary>
/// The built-in Crystal Nexus variant pool (WP F): selection, wrapping, randomisation,
/// auto-rotation and the persisted-state push. Pure logic (no GPU/UI) so it is unit-testable;
/// the App-layer <c>CrystalNexusVisual</c> wraps it with the D3D11 engine. The built-in pool
/// plays the role the preset pool plays for MilkDrop Heritage, reusing the host's
/// <c>IPresetVisualization</c> wiring (persisted <c>VisPreset</c> index + <c>VisAuto</c> flag),
/// so variant selection survives restarts exactly like MilkDrop's.
/// </summary>
public sealed class CrystalNexusVariantPool
{
    /// <summary>
    /// Auto-rotation pace in seconds. Matches MilkDrop's 30 s (projectM's own default and the
    /// Android reference's AUTO_PRESET_MS) so the two preset-like modes feel consistent.
    /// </summary>
    public const double RotationIntervalSeconds = 30.0;

    /// <summary>
    /// The built-in variants in display order. Index 0 is the signature «crystalline nexus»
    /// look (the A+B hybrid, concept frame B3) and is the default selection.
    /// </summary>
    public static readonly IReadOnlyList<CrystalNexusVariant> BuiltIn = new CrystalNexusVariant[]
    {
        new("crystalline-nexus", "CRYSTALLINE NEXUS", 0), // signature (A+B hybrid), frame B3
        new("nexus-energy",      "NEXUS ENERGY",      1), // direction A, frames A1/A3
        new("crystal-lattice",   "CRYSTAL LATTICE",   2), // direction B, frames B1/B2
        new("deep-flow",         "DEEP FLOW",         3), // direction C, frames C1/C3
    };

    private readonly Random _rng;
    private int _index;
    private bool _autoRotate = true;
    private double _rotationClock;

    public CrystalNexusVariantPool(Random? rng = null) => _rng = rng ?? new Random();

    public IReadOnlyList<CrystalNexusVariant> Variants => BuiltIn;
    public int Count => BuiltIn.Count;

    /// <summary>The normalised pool index of the current variant (what the host persists).</summary>
    public int Index => Wrap(_index);

    public bool AutoRotate => _autoRotate;
    public CrystalNexusVariant Current => BuiltIn[Index];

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