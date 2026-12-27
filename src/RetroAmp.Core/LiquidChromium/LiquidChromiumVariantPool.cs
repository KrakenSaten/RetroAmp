namespace RetroAmp.Core;

/// <summary>
/// The built-in Liquid Chromium variant pool (WP G): three looks sharing the one engine —
/// the signature «liquid chrome» sculpture (default), «mercury bloom» (splitting droplets)
/// and «obsidian tide» (a low liquid-metal sea). Selection/wrapping/randomisation/auto-rotation
/// come from <see cref="VariantPoolBase{T}"/> (the shared WP G pool semantics, identical to
/// Crystal Nexus's WP F pool).
/// </summary>
public sealed class LiquidChromiumVariantPool : VariantPoolBase<LiquidChromiumVariant>
{
    /// <summary>The built-in variants in display order. Index 0 is the signature look.</summary>
    public static readonly IReadOnlyList<LiquidChromiumVariant> BuiltIn = new LiquidChromiumVariant[]
    {
        new("liquid-chrome",  "LIQUID CHROME",  0), // signature: one dominant liquid sculpture
        new("mercury-bloom",  "MERCURY BLOOM",  1), // the sculpture splits into orbiting droplets
        new("obsidian-tide",  "OBSIDIAN TIDE",  2), // a low, wide liquid-metal tide
    };

    public LiquidChromiumVariantPool(Random? rng = null) : base(BuiltIn, rng) { }
}