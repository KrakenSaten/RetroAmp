# RetroAmp Windows — Session State (M2)

**Updated:** 2026-12-27 (Europe/Oslo) · **Session:** M3 — WP G (Liquid Chromium + Event Horizon + Infinite Architecture — three additional originals) VERIFIED; WP F (Crystal Nexus) + WP D (MilkDrop Heritage) + option (d) VERIFIED; M2 header below is historical
**Git HEAD:** ca524e9 (master) — WP G committed locally (no push / no tag / no PR); the docs commit follows
**Accepted M1 baseline:** source `79ffd94` (fix `229f666`) · published `publish/RetroAmp` (12:41 build)
**M2 delivery:** source `ef52cc9` · published `publish/RetroAmp` (win-arm64 self-contained M2 build, ARM64 PE32+)

## M1 — FORMALLY ACCEPTED by the owner (2026-12-16)

The owner manually tested drag-and-drop with the corrected published Windows ARM64 build
(`publish/RetroAmp`, 12:41): **drag-and-drop works**. Combined with the earlier owner-verified
file/folder pickers and real MP3 playback, **M1 is formally accepted**.

Accepted M1 scope (all owner-verified):
- Real audio pipeline: MF decode → gapless chain (predictor) → WASAPI shared, PCM tap → analyser.
- Library scan, M3U import, playlist/queue/shuffle/repeat/volume, settings + playlist persistence.
- Full UI port: LCD (clock, badges, marquee, drawn disc), spectrum/oscilloscope/iris, playlist,
  transport, Winamp keyboard, Norwegian text, retro visual identity.
- + FIL / + MAPPE pickers, drag-and-drop (single/multiple files, folders), command-line files.
- Self-contained win-arm64 portable build; runs independently of the dev environment.

**Do not repeat M1 investigations or acceptance tests.** The DnD root cause
(`DataTransferItem` wrapper unwrap via `DataTransfer.TryGetFiles()`) is fixed and accepted.

## M2 — scope (established, per the Director's approved plan v1.0/v1.1 + deferred M2 items)

From the plan: **M2 = media keys + system tray (unconditional)**; gapless (= prefetch) and
resampling were already delivered in M1 (TrackChain predictor + MF resampler); FLAC/Opus *decode*
is deferred (owner decision 4: no native toolchain until necessity is demonstrated); SMTC
taskbar-flyout/lock-screen stays conditional (the M0 SMTC probe was never run).

From the progress log, explicitly deferred to M2:
- **Tag metadata** (artist/album/embedded art) — Android reads these via MediaMetadataRetriever;
  the Windows reader deferred them. → Hand-rolled parsers (zero new dependencies), MP3 first.
- **Album-art rendering** on the LCD (ArtView parity) — the drawn disc is the stated fallback
  "until tag art arrives in M2".
- **Window icon** — "No window icon yet (M2 candidate)".

Plus two documented M1 leftovers that belong to M2 polish:
- **Context-menu compact-strip positioning** (opens at a fixed position; pointer/button position
  not threaded through).

### M2 work items — ALL DONE (2026-12-16)
1. **TagReader** (Core, `086a0da`): hand-rolled ID3v1/ID3v2.2/2.3/2.4 (MP3), FLAC vorbis+PICTURE,
   MP4 `ilst`; robust against malformed/truncated input; OGG/WMA documented as unsupported (the
   owner has none). 20 synthetic-container unit tests; verified against the owner's real collection
   (read-only): 336 files → 305 artist / 291 album / 239 art.
2. **Metadata wiring** (`086a0da`): `NaudioMetadataReader.ReadInfo` → `TagReader.Read` →
   `NowPlaying(Art, Artist, Album, Bitrate)`; runs on the engine's background metadata task.
3. **Album-art rendering** (`086a0da`): `LcdDisplay` ArtView parity — rounded 4px frame, 1.5px black
   stroke, ContentScale.Crop; the full variant always shows the art box, the slim variant only when
   art exists (Android `if (!slim || art != null)`); drawn-disc fallback preserved; art is decoded
   once per track in the Info setter (UI thread) and cached by reference.
4. **Window/exe icon** (`f7066f4`): SkiaSharp-generated retro vinyl / LCD-green disc + amber LED
   (matches RetroColors and the drawn-disc motif); multi-size `retroamp.ico` (16–256) via
   `ApplicationIcon` + embedded 256px PNG for `Window.Icon` (graceful fallback).
5. **Media keys** (`dc5d22b`): `WM_APPCOMMAND` window-proc subclass (`MediaKeysInterceptor`) →
   play/pause (14), next (11), previous (12), stop (13); engine calls deferred to the UI thread.
   Per-window (foreground); global/SMTC stays conditional (the M0 probe was never run).
6. **System tray** (`b019e73`): Avalonia `TrayIcon` — app icon, "RetroAmp" tooltip, left-click to
   restore, NativeMenu (Vis RetroAmp / Avspill-Pause / Forrige / Neste / Stopp / Avslutt); best
   effort (try/catch, disposed on close).
7. **Context-menu fix** (`ef52cc9`): the compact-strip menu button now opens the menu above itself
   (right-aligned, clamped into the deck bounds) instead of a fixed top-right point; the
   cursor-anchored playlist right-click is unchanged.

### M2 verification (2026-12-16)
- Full solution build: 0 errors / 0 warnings (pinned SDK 10.0.405).
- Unit suite: **72/72 passed** (68 Core incl. 20 TagReader + 4 Audio).
- Real-file metadata (read-only harness): 336 files → 305 artist / 291 album / 239 art; SkiaSharp
  decoded 8/8 sampled covers (800×800 JPEG).
- Published win-arm64 self-contained build (`publish/RetroAmp`): ARM64 PE32+ GUI exe (icon
  embedded), 231 files.
- Smoke launch: the app starts, framework + MainWindow initialise, the window opens with the
  correct title, stays stable, with no crash and no Application-log error; a track was opened and
  played (TrackChain, state=Playing) during the run. The test instance was stopped afterwards; the
  owner's `playlist.m3u` is unchanged (the `settings.json` volume reflects an owner interaction
  during the run and was left as set).
- Desktop-bound (owner acceptance): visual fidelity of album art / LCD, tray appearance + menu,
  media-key response on the owner's keyboard, context-menu placement in the compact layout.

### Out of M2 scope (documented)
- FLAC/Opus *decode* via native toolchain (owner decision 4; tag parsing is included, decode is MF's job).
- SMTC taskbar flyout + lock screen (conditional; M0 probe never run — media keys + tray are the fallback).
- MilkDrop/projectM (M3, native toolchain).
- Device-change-while-playing handling (edge case; revisit if the owner hits it).

## M3 — Project Renaissance (started 2026-12-16 night)

Owner mission (pasted ~20:21): M2.1 playback corrections + M3 visualization
renaissance. Authoritative continuation record: `docs/M3_EXECUTION.md`.

- **WP A (M2.1) — VERIFIED**: transport-button pause/resume, state-preserving
  seek, async discard-read MP3 seek (NAudio Position-seek broken for MP3,
  probe-verified), absolute post-seek position, slider drag guards.
  Commits `175eb9b`, `046cd4e`, `4332247`. Suite 81/81; live smoke passed;
  rollback copy at `publish/rollback-m2.1`.
- **WP B (visualization architecture) — VERIFIED**: `Visualization/` layer
  (families/registry/contracts), Veldrid 4.9 + D3D11 offscreen render with
  pixel blit, fault isolation (any GPU failure latches to Iris, never
  crashes), AURORA as first RetroAmp Original, fourth mode wired.
  `InitAnalyzer` wiring fix completed the dead PCM→analysis→draw chain
  (= WP C). Commits `377913b` (persistence/state race fix) and `322bd91`.
  Suite 83/83 ×3; live smoke: AURORA renders + analyzer reacts to real
  audio + playback uninterrupted; owner state files restored identical.
- **WP D (MilkDrop Heritage / projectM ARM64) — VERIFIED (2026-12-26)**:
  libprojectM 4.1.8 (native ARM64, vendored app-local) integrated as the
  fifth visualization mode (MILKDROP) on the proven architecture: dedicated
  render thread (hidden frameless window + WGL + projectM), 60 FPS, chunked
  PCM feed, `glReadPixels` → blit path, full preset management (bundled
  pool + user import, prev/next/random, 30 s auto-rotation, persisted
  selection with engine write-back), fault isolation latching to Iris.
  Suite 94/94; headless engine harness all-pass (real content, audio
  coupling 1.54×); live smoke: auto-rotation cycled at 30 s cadence, owner
  state restored byte-identical. The machine-specific ARM64 surface defect
  (driver allocates the GL surface at ~1/4 scale) was root-caused by the
  fix round `t_fcf6b632` (E0–E4 — unfixable in code; driver route
  exhausted) and resolved by owner decision.
- **WP D option (d) — FB0-defect detection + Iris fallback — VERIFIED
  (2026-12-26, task `t_152ce6ed`)**: owner rejected the quarter band and
  chose detection + graceful fallback («D og research»). One-shot
  surface-scale probe at MILKDROP engine init (warmup + known-colour
  drawPixels + readback row-coverage; 10–21 ms) measures the FB0 defect
  (0.249–0.250 on this machine, ≈1.0 on healthy drivers); pure decision
  logic in `RetroAmp.Core/MilkDropSurfaceProbe.cs` (≤0.50 latch / ≥0.85
  healthy / borderline + any ambiguity → keep MILKDROP and log — never
  latch on a false positive). Defective → engine fails with the measured
  diag entry → panel latches to Iris for the session; persisted `VisMode`
  stays MILKDROP (auto-upgrade on a driver fix / compatible machine).
  Suite 109/109 (+15 probe tests); engine harness 16/16 (incl. fault-
  isolation re-test); live smoke: probe latches with measured diag,
  playback + AURORA/SPEKTRUM unaffected, graceful close, owner state
  byte-identical. Compatible-driver full-frame path: implemented but
  untestable on this machine (unit tests + code review; owner acceptance
  is the final gate). Full record: `docs/M3_EXECUTION.md` §WP D.
- **WP F (Crystal Nexus — flagship original visualization) — VERIFIED
  (2026-12-26, task `t_fd7aa7f2`)**: RetroAmp's flagship original
  visualization — one D3D11/Veldrid engine with four built-in variant looks
  (signature «crystalline nexus» A+B hybrid as default, plus «nexus energy»,
  «crystal lattice», «deep flow»), rendered **full-frame on SPARX** via the
  proven D3D11 path (bypasses the WGL/FB0 defect that blocks MilkDrop).
  `CrystalNexusVisual` implements `IGpuVisualization` + `IPresetVisualization`
  on the shared `GpuBackend`, reusing the MilkDrop preset wiring/persistence
  (variant navigation `[` / `]` / `R` / AUTO + persisted `VisPreset` /
  `VisAuto`); the pure variant pool + audio-envelope mapping live in
  `RetroAmp.Core/CrystalNexus` (unit-testable); everything is driven from the
  shared Analyzer (no second analysis path). CRYSTAL NEXUS appended as the
  6th mode (index 5) so every persisted `VisMode` keeps its meaning. Suite
  125/125 (+16); `probes/CrystalNexusProbe` harness: all four variants
  full-frame at 960×540 (bounding box 1.000×1.000, 4×4 grid lit 1.000, edge
  margins lit) and audio-reactive (19 beats over the synthetic track); live
  smoke: launched with `VisMode=5` → GPU backend ready, zero errors/latch,
  owner state restored byte-identical. AURORA / MILKDROP / option-(d) latch
  unaffected. Owner visual acceptance («is it the coolest?») is the final
  gate. Full record: `docs/M3_EXECUTION.md` §WP F.
- **WP G (three additional originals — Liquid Chromium, Event Horizon,
  Infinite Architecture) — VERIFIED (2026-12-27, task `t_f243f18a`)**: the
  three remaining RetroAmp Originals, each a genuinely distinct premium
  cinematic visualization on the proven D3D11/Veldrid offscreen path (WP F
  precedent — bypasses the WGL/FB0 defect), appended as mode indices 6/7/8
  so every persisted `VisMode` keeps its meaning. **Liquid Chromium** (6):
  raymarched fluid-metallic sculpture, chrome shading from a designed studio
  environment (horizon line + softbox windows + LED detail), three looks
  (liquid chrome / mercury bloom / obsidian tide); bass-driven swell, mid
  ripple, treble glints. **Event Horizon** (7): volume-marched gravitational
  accretion vortex — Keplerian spiral arms swept by the bass, event-horizon
  capture + screen-space photon ring, Doppler beaming, blue-white emission,
  soft star field, three looks (event horizon / deep field / accretion
  storm). **Infinite Architecture** (8): raymarched endless ribbed corridor
  of glass and metal with luminous edges + seams, music-bent «impossible
  space» curve, camera flight into vanishing-point glow, three looks
  (infinite architecture / glass cathedral / monolith drive). Shared pure
  Core infrastructure (`VisSpectrum`, `VariantPoolBase<T>`, `OriginalsProbe`
  harness); preset navigation + persistence reused unchanged; per-mode fault
  isolation preserved. Suite 127/127 → **184/184** (+57); probe: all nine
  looks **full-frame PASS** (bbox 1.000×1.000, grid 1.000, edges lit), 19
  beats, audio-vs-silent coupling 2.48× / 3.65× / 2.56× (WP D precedent
  1.54×), panel frame cost 1.78–3.26 ms (60 FPS budget); live smoke per new
  mode (VisMode 6/7/8): GPU backend ready, playback uninterrupted, graceful
  close, zero fault-latches, owner state restored byte-identical (SHA256
  `ed266c8c…` / `84df88ed…`). Visual QC locked at stylized-premium
  acceptability (mission allows approximations); owner visual acceptance
  («is it the coolest?») is the final gate. Commits `527e708` + `ca524e9`.
  Full record: `docs/M3_EXECUTION.md` §WP G.
- Next: owner visual acceptance of WP G (the three new originals) — the
  «is it the coolest?» gate is his. Remaining mission work packages: WP H
  (Retro Classics), WP I (Visualization Studio), WP K (performance campaign)
  per the mission plan; WP E (Originals rendering architecture) is satisfied
  by the WP B host + WP F/WP G engines. The Heritage track (MilkDrop/
  projectM) is PARKED per owner decision 2026-12-26 — WP D + option (d) stay
  verified, no further work.

## Notes
- Do NOT modify the owner's music files; test audio lives in `%TEMP%\retroamp-test-audio`.
- Android reference `C:\dev\RetroAmp` is read-only.
- Diagnostic log: `%LOCALAPPDATA%\RetroAmp\m0-diag.log`.
- Do not push/tag/PR. Preserve native win-arm64 + self-contained deployment.
- Build: per-user SDK pinned (`DOTNET_ROOT=%LOCALAPPDATA%\dotnet-sdk-10`, `global.json` 10.0.405).
