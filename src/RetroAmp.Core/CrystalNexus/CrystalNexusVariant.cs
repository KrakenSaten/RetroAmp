namespace RetroAmp.Core;

/// <summary>
/// One built-in look of the Crystal Nexus visualization (WP F). The pool is fixed — no user
/// import in WP F (preset-library management is WP I) — so each variant is a shader treatment +
/// motion/colour parameters + audio mapping that all share the one D3D11 engine.
/// </summary>
/// <param name="Id">Stable slug (diagnostics; the persisted selection is the pool <c>index</c>).</param>
/// <param name="Name">Display name, shown in the vis-bar name field while the mode is active.</param>
/// <param name="ShaderMode">Branch selector consumed by the Crystal Nexus fragment shader.</param>
public sealed record CrystalNexusVariant(string Id, string Name, int ShaderMode);