namespace RetroAmp.Core;

/// <summary>
/// One built-in look of the Event Horizon visualization (WP G). The pool is fixed — no user
/// import (preset-library management is WP I) — so each variant is a shader treatment +
/// camera/palette parameters + audio mapping that all share the one D3D11 engine.
/// </summary>
/// <param name="Id">Stable slug (diagnostics; the persisted selection is the pool <c>index</c>).</param>
/// <param name="Name">Display name, shown in the vis-bar name field while the mode is active.</param>
/// <param name="ShaderMode">Branch selector consumed by the Event Horizon fragment shader.</param>
public sealed record EventHorizonVariant(string Id, string Name, int ShaderMode);