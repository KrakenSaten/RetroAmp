namespace RetroAmp.Core;

/// <summary>
/// The built-in Infinite Architecture variant pool (WP G): three looks sharing the one engine —
/// the signature «infinite architecture» corridor (default), «glass cathedral» (taller, amber-
/// lit vertical space with large glass panels) and «monolith drive» (fast pass through massive
/// close slabs). Selection/wrapping/randomisation/auto-rotation come from
/// <see cref="VariantPoolBase{T}"/> (the shared WP G pool semantics, identical to Crystal
/// Nexus's WP F pool).
/// </summary>
public sealed class InfiniteArchitectureVariantPool : VariantPoolBase<InfiniteArchitectureVariant>
{
    /// <summary>The built-in variants in display order. Index 0 is the signature look.</summary>
    public static readonly IReadOnlyList<InfiniteArchitectureVariant> BuiltIn = new InfiniteArchitectureVariant[]
    {
        new("infinite-architecture", "INFINITE ARCHITECTURE", 0), // signature: endless ribbed corridor, cyan-white edges
        new("glass-cathedral",       "GLASS CATHEDRAL",       1), // tall vertical space, amber-lit glass panels
        new("monolith-drive",        "MONOLITH DRIVE",        2), // fast pass between massive close slabs
    };

    public InfiniteArchitectureVariantPool(Random? rng = null) : base(BuiltIn, rng) { }
}