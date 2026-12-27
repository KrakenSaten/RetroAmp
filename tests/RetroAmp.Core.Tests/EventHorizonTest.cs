using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// WP G unit tests for the Event Horizon built-in variant pool (selection, wrapping,
/// randomisation, auto-rotation, persisted-state push — shared semantics via
/// <see cref="VariantPoolBase{T}"/>) and the pure audio-envelope mapping. The GPU rendering
/// itself is verified via the probe harness/live smoke; everything here is the unit-testable
/// decision logic.
/// </summary>
public class EventHorizonTest
{
    // ---- the built-in pool ----

    [Fact]
    public void BuiltInPoolHasThreeDistinctVariantsSignatureFirst()
    {
        var pool = new EventHorizonVariantPool();
        Assert.Equal(3, pool.Count);
        Assert.Equal(3, pool.Variants.Count);

        // Index 0 is the signature «event horizon» look (the default selection).
        Assert.Equal("event-horizon", pool.Variants[0].Id);
        Assert.Equal("EVENT HORIZON", pool.Variants[0].Name);
        Assert.Equal(0, pool.Variants[0].ShaderMode);

        // Distinct ids + shader modes across the pool.
        Assert.Equal(3, pool.Variants.Select(v => v.Id).Distinct().Count());
        Assert.Equal(3, pool.Variants.Select(v => v.ShaderMode).Distinct().Count());
        Assert.Equal(new[] { 0, 1, 2 }, pool.Variants.Select(v => v.ShaderMode).ToArray());
    }

    [Fact]
    public void DefaultSelectionIsSignature()
    {
        var pool = new EventHorizonVariantPool();
        Assert.Equal(0, pool.Index);
        Assert.Equal("event-horizon", pool.Current.Id);
        Assert.True(pool.AutoRotate); // rotation on by default, like MilkDrop/Crystal Nexus
    }

    [Fact]
    public void StepPresetWrapsInBothDirections()
    {
        var pool = new EventHorizonVariantPool();
        Assert.True(pool.StepPreset(1));
        Assert.Equal(1, pool.Index);
        Assert.True(pool.StepPreset(1));
        Assert.Equal(2, pool.Index);
        Assert.True(pool.StepPreset(-1));
        Assert.Equal(1, pool.Index);
        // Wrap backwards past the front.
        pool.SelectPreset(0);
        Assert.True(pool.StepPreset(-1));
        Assert.Equal(2, pool.Index); // wraps to the last variant
        // Wrap forwards past the end.
        pool.SelectPreset(2);
        Assert.True(pool.StepPreset(1));
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void StepPresetByLargeDeltaWraps()
    {
        var pool = new EventHorizonVariantPool();
        pool.StepPreset(4); // 0 + 4 = 4 -> wraps to 1 (count 3)
        Assert.Equal(1, pool.Index);
        pool.StepPreset(-4); // 1 - 4 = -3 -> wraps to 0
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void SelectPresetWrapsAbsoluteIndex()
    {
        var pool = new EventHorizonVariantPool();
        pool.SelectPreset(5); // 5 % 3 = 2
        Assert.Equal(2, pool.Index);
        pool.SelectPreset(-1); // -1 -> 2
        Assert.Equal(2, pool.Index);
    }

    [Fact]
    public void RandomPresetSelectsADifferentVariantDeterministically()
    {
        var a = new EventHorizonVariantPool(new Random(42));
        var b = new EventHorizonVariantPool(new Random(42));
        int before = a.Index;
        Assert.True(a.RandomPreset());
        Assert.True(b.RandomPreset());
        Assert.Equal(a.Index, b.Index); // same seed -> same pick
        Assert.InRange(a.Index, 0, a.Count - 1);
        Assert.NotEqual(before, a.Index); // always a *different* variant
    }

    [Fact]
    public void PushStateSetsSelectionAndRotationAndWraps()
    {
        var pool = new EventHorizonVariantPool();
        Assert.True(pool.PushState(4, false)); // 4 % 3 = 1, changed from 0
        Assert.Equal(1, pool.Index);
        Assert.False(pool.AutoRotate);
        // Pushing the same state again is idempotent (no change reported).
        Assert.False(pool.PushState(1, false));
        Assert.Equal(1, pool.Index);
    }

    [Fact]
    public void AdvanceRotationFiresOnlyAtIntervalWhenEnabled()
    {
        var pool = new EventHorizonVariantPool(); // autoRotate on by default
        Assert.False(pool.AdvanceRotation(29.9)); // not yet
        Assert.Equal(0, pool.Index);
        Assert.True(pool.AdvanceRotation(0.2)); // 30.1 >= 30 s -> advance
        Assert.Equal(1, pool.Index);
        // Clock reset: the next interval starts from zero.
        Assert.False(pool.AdvanceRotation(29.9));
        Assert.Equal(1, pool.Index);
    }

    [Fact]
    public void AdvanceRotationWrapsThroughThePool()
    {
        var pool = new EventHorizonVariantPool();
        pool.SelectPreset(2); // last variant
        Assert.True(pool.AdvanceRotation(EventHorizonVariantPool.RotationIntervalSeconds));
        Assert.Equal(0, pool.Index); // wraps to the signature
    }

    [Fact]
    public void AdvanceRotationIsDisabledWhenAutoRotateOff()
    {
        var pool = new EventHorizonVariantPool();
        pool.PushState(0, autoRotate: false);
        for (int i = 0; i < 100; i++)
            Assert.False(pool.AdvanceRotation(1.0));
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void ManualChangeResetsTheRotationClock()
    {
        var pool = new EventHorizonVariantPool();
        pool.AdvanceRotation(20.0); // partial interval (clock = 20)
        pool.StepPreset(1);         // manual change resets the clock to 0
        // If the clock had kept running (20 + 20 = 40) this would have fired; after the reset it must not.
        Assert.False(pool.AdvanceRotation(20.0));
        Assert.Equal(1, pool.Index); // still the manually selected variant
        Assert.True(pool.AdvanceRotation(10.0)); // 20 + 10 = 30 -> fires
        Assert.Equal(2, pool.Index);
    }

    // ---- pure audio-envelope mapping ----

    [Fact]
    public void DriveTargetIsClampedAndMonotonicInEveryEnvelope()
    {
        // Clamped to 0..1.
        Assert.Equal(0f, EventHorizonAudio.DriveTarget(0f, 0f, 0f));
        Assert.Equal(1f, EventHorizonAudio.DriveTarget(1f, 1f, 1f));
        Assert.Equal(1f, EventHorizonAudio.DriveTarget(5f, 5f, 5f));
        // Monotonic in each envelope (the others held).
        float prev = -1f;
        for (int i = 0; i <= 10; i++)
        {
            float x = i / 10f;
            float d = EventHorizonAudio.DriveTarget(x, 0.3f, 0.2f);
            Assert.True(d >= prev);
            prev = d;
        }
        // The bass envelope alone produces substantial drive (the infall is a primary motion,
        // not a side effect of the overall level).
        Assert.Equal(0.5f, EventHorizonAudio.DriveTarget(0f, 1f, 0f), 3);
        Assert.True(EventHorizonAudio.DriveTarget(0f, 1f, 0f) > 0.4f);
    }

    [Fact]
    public void InfallSpansTheBassRange()
    {
        Assert.Equal(0.30f, EventHorizonAudio.Infall(0f), 3);
        Assert.Equal(1.30f, EventHorizonAudio.Infall(1f), 3);
        // Out-of-range inputs clamp (defensive: the Analyzer envelopes are already 0..1).
        Assert.Equal(0.30f, EventHorizonAudio.Infall(-0.5f), 3);
        Assert.Equal(1.30f, EventHorizonAudio.Infall(2.0f), 3);
    }

    [Fact]
    public void TurbulenceSpansItsRangeAndIsMonotonic()
    {
        Assert.Equal(0.15f, EventHorizonAudio.Turbulence(0f, 0f), 3);
        Assert.Equal(1.00f, EventHorizonAudio.Turbulence(1f, 1f), 3);
        float prevMid = -1f;
        for (int i = 0; i <= 10; i++)
        {
            float x = i / 10f;
            float r = EventHorizonAudio.Turbulence(x, 0.2f);
            Assert.True(r >= prevMid);
            prevMid = r;
        }
    }

    [Fact]
    public void GlintIsClampedToTheControlledRange()
    {
        Assert.Equal(0f, EventHorizonAudio.Glint(0f, 0f));
        Assert.Equal(2f, EventHorizonAudio.Glint(5f, 5f)); // peaks stay bounded — no uncontrolled flashing
        Assert.InRange(EventHorizonAudio.Glint(0.4f, 0.3f), 0f, 2f);
    }

    [Fact]
    public void ShaderBandCountMatchesTheSharedConstant()
    {
        Assert.Equal(VisSpectrum.ShaderBandCount, EventHorizonAudio.ShaderBandCount);
    }

    // ---- mode wiring ----

    [Fact]
    public void EventHorizonIsAPresetModeAppendedAfterLiquidChromium()
    {
        Assert.True(Settings.IsPresetMode(Settings.VisModeEventHorizon));
        Assert.Equal(7, Settings.VisModeEventHorizon);
        Assert.Equal("EVENT HORIZON", Strings.VisModes[Settings.VisModeEventHorizon]);
        // Previously persisted modes keep their meanings.
        Assert.True(Settings.IsPresetMode(Settings.VisModeMilkDrop));
        Assert.True(Settings.IsPresetMode(Settings.VisModeCrystalNexus));
        Assert.True(Settings.IsPresetMode(Settings.VisModeLiquidChromium));
        Assert.True(Settings.VisModeLiquidChromium < Settings.VisModeEventHorizon);
        Assert.False(Settings.IsPresetMode(0));
        Assert.False(Settings.IsPresetMode(3));
    }
}