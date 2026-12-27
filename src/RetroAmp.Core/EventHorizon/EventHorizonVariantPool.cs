namespace RetroAmp.Core;

/// <summary>
/// The built-in Event Horizon variant pool (WP G): three looks sharing the one engine —
/// the signature «event horizon» vortex (default), «deep field» (pulled back over a wide
/// star field with a distant vortex) and «accretion storm» (a bright, fast, turbulent disk).
/// Selection/wrapping/randomisation/auto-rotation come from <see cref="VariantPoolBase{T}"/>
/// (the shared WP G pool semantics, identical to Crystal Nexus's WP F pool).
/// </summary>
public sealed class EventHorizonVariantPool : VariantPoolBase<EventHorizonVariant>
{
    /// <summary>The built-in variants in display order. Index 0 is the signature look.</summary>
    public static readonly IReadOnlyList<EventHorizonVariant> BuiltIn = new EventHorizonVariant[]
    {
        new("event-horizon",  "EVENT HORIZON",  0), // signature: dark core + photon ring + blue accretion vortex
        new("deep-field",     "DEEP FIELD",     1), // pulled back: wide particle field, distant vortex
        new("accretion-storm","ACCRETION STORM",2), // bright, fast, turbulent accretion disk
    };

    public EventHorizonVariantPool(Random? rng = null) : base(BuiltIn, rng) { }
}