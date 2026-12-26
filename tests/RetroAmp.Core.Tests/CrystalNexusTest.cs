using RetroAmp.Core;
using Xunit;

namespace RetroAmp.Core.Tests;

/// <summary>
/// WP F unit tests for the Crystal Nexus built-in variant pool (selection, wrapping,
/// randomisation, auto-rotation, persisted-state push) and the pure audio-envelope mapping.
/// The GPU rendering itself is verified via the harness/live smoke (unattended — no desktop
/// interactive input); everything here is the unit-testable decision logic.
/// </summary>
public class CrystalNexusTest
{
    // ---- the built-in pool ----

    [Fact]
    public void BuiltInPoolHasFourDistinctVariantsSignatureFirst()
    {
        var pool = new CrystalNexusVariantPool();
        Assert.Equal(4, pool.Count);
        Assert.Equal(4, pool.Variants.Count);

        // Index 0 is the signature «crystalline nexus» look (the default selection).
        Assert.Equal("crystalline-nexus", pool.Variants[0].Id);
        Assert.Equal("CRYSTALLINE NEXUS", pool.Variants[0].Name);
        Assert.Equal(0, pool.Variants[0].ShaderMode);

        // Distinct ids + shader modes across the pool.
        Assert.Equal(4, pool.Variants.Select(v => v.Id).Distinct().Count());
        Assert.Equal(4, pool.Variants.Select(v => v.ShaderMode).Distinct().Count());
        Assert.Equal(new[] { 0, 1, 2, 3 }, pool.Variants.Select(v => v.ShaderMode).ToArray());
    }

    [Fact]
    public void DefaultSelectionIsSignature()
    {
        var pool = new CrystalNexusVariantPool();
        Assert.Equal(0, pool.Index);
        Assert.Equal("crystalline-nexus", pool.Current.Id);
        Assert.True(pool.AutoRotate); // rotation on by default, like MilkDrop
    }

    [Fact]
    public void StepPresetWrapsInBothDirections()
    {
        var pool = new CrystalNexusVariantPool();
        Assert.True(pool.StepPreset(1));
        Assert.Equal(1, pool.Index);
        Assert.True(pool.StepPreset(1));
        Assert.Equal(2, pool.Index);
        Assert.True(pool.StepPreset(-1));
        Assert.Equal(1, pool.Index);
        // Wrap backwards past the front.
        pool.SelectPreset(0);
        Assert.True(pool.StepPreset(-1));
        Assert.Equal(3, pool.Index); // wraps to the last variant
        // Wrap forwards past the end.
        pool.SelectPreset(3);
        Assert.True(pool.StepPreset(1));
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void StepPresetByLargeDeltaWraps()
    {
        var pool = new CrystalNexusVariantPool();
        pool.StepPreset(5); // 0 + 5 = 5 -> wraps to 1
        Assert.Equal(1, pool.Index);
        pool.StepPreset(-5); // 1 - 5 = -4 -> wraps to 0 (count 4)
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void SelectPresetWrapsAbsoluteIndex()
    {
        var pool = new CrystalNexusVariantPool();
        pool.SelectPreset(7); // 7 % 4 = 3
        Assert.Equal(3, pool.Index);
        pool.SelectPreset(-1); // -1 -> 3
        Assert.Equal(3, pool.Index);
    }

    [Fact]
    public void RandomPresetSelectsADifferentVariantDeterministically()
    {
        var a = new CrystalNexusVariantPool(new Random(42));
        var b = new CrystalNexusVariantPool(new Random(42));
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
        var pool = new CrystalNexusVariantPool();
        Assert.True(pool.PushState(6, false)); // 6 % 4 = 2, changed from 0
        Assert.Equal(2, pool.Index);
        Assert.False(pool.AutoRotate);
        // Pushing the same state again is idempotent (no change reported).
        Assert.False(pool.PushState(2, false));
        Assert.Equal(2, pool.Index);
    }

    [Fact]
    public void AdvanceRotationFiresOnlyAtIntervalWhenEnabled()
    {
        var pool = new CrystalNexusVariantPool(); // autoRotate on by default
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
        var pool = new CrystalNexusVariantPool();
        pool.SelectPreset(3); // last variant
        Assert.True(pool.AdvanceRotation(CrystalNexusVariantPool.RotationIntervalSeconds));
        Assert.Equal(0, pool.Index); // wraps to the signature
    }

    [Fact]
    public void AdvanceRotationIsDisabledWhenAutoRotateOff()
    {
        var pool = new CrystalNexusVariantPool();
        pool.PushState(0, autoRotate: false);
        for (int i = 0; i < 100; i++)
            Assert.False(pool.AdvanceRotation(1.0));
        Assert.Equal(0, pool.Index);
    }

    [Fact]
    public void ManualChangeResetsTheRotationClock()
    {
        var pool = new CrystalNexusVariantPool();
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
    public void MidLevelAveragesTheMidBandRange()
    {
        // 64 bands: bass = first 14, treble = last 20, mids = the 30 in between.
        var bands = new float[Analyzer.BandCount];
        for (int i = 0; i < bands.Length; i++) bands[i] = 0.5f;
        // Make bass and treble distinctive so a wrong range would show up.
        for (int i = 0; i < CrystalNexusAudio.BassBandCount; i++) bands[i] = 0.0f;
        for (int i = Analyzer.BandCount - CrystalNexusAudio.TrebleBandCount; i < bands.Length; i++) bands[i] = 1.0f;

        Assert.Equal(0.5f, CrystalNexusAudio.MidLevel(bands), 3);
        Assert.Equal(Analyzer.BandCount, CrystalNexusAudio.BassBandCount + CrystalNexusAudio.TrebleBandCount + CrystalNexusAudio.MidBandCount);
    }

    [Fact]
    public void MidLevelReturnsZeroWhenBandsAreTooFew()
    {
        Assert.Equal(0f, CrystalNexusAudio.MidLevel(new float[10]));
        Assert.Equal(0f, CrystalNexusAudio.MidLevel(Array.Empty<float>()));
    }

    [Fact]
    public void DownsampleBandsAveragesContiguousGroups()
    {
        var bands = new float[64];
        for (int i = 0; i < 64; i++) bands[i] = i; // 0..63
        var result = CrystalNexusAudio.DownsampleBands(bands, 16);
        Assert.Equal(16, result.Length);
        // Each output averages 4 contiguous inputs: [0]=avg(0..3)=1.5, [15]=avg(60..63)=61.5.
        Assert.Equal(1.5f, result[0], 3);
        Assert.Equal(61.5f, result[15], 3);
        // Monotonic increase for a monotonic input.
        for (int i = 1; i < result.Length; i++) Assert.True(result[i] > result[i - 1]);
    }

    [Fact]
    public void DownsampleBandsHandlesEdgeTargets()
    {
        var bands = new float[64];
        Assert.Empty(CrystalNexusAudio.DownsampleBands(bands, 0));
        Assert.Single(CrystalNexusAudio.DownsampleBands(bands, 1)); // whole range averaged
        Assert.Equal(64, CrystalNexusAudio.DownsampleBands(bands, 64).Length); // identity length
    }
}