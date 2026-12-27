# M3_EXECUTION — RetroAmp Windows, Project Renaissance (M2.1 + M3)

Authoritative continuation record for the autonomous overnight engineering mission
(owner directive, pasted 2026-12-16 ~20:21). Maintained throughout the session.

## Baseline (verified at mission start)

- Repository: `C:\dev\RetroAmp-Windows`, branch `master`, HEAD `dce6ccd` (clean tree).
- M1 accepted; M2 provisionally accepted; 72/72 regression tests passing.
- Target: Windows 11 ARM64, native, .NET 10 (per-user SDK 10.0.405 pinned via
  `DOTNET_ROOT=$LOCALAPPDATA/dotnet-sdk-10`), Avalonia 12.2.1, NAudio 3.3.0,
  SkiaSharp 3.119.4, xunit 2.9.3. Local/offline only.
- A RetroAmp.exe instance belonging to the owner was running at mission start —
  never terminate it; publish to a separate directory if the exe is locked.

## Mission objectives

Transform RetroAmp into a premium desktop music player: classic Winamp usability,
existing RetroAmp identity, reliable playback controls, historical MilkDrop
compatibility, modern GPU visualization, original cinematic 3D visualizations,
complete visualization management, native ARM64, offline operation.

## Ordered work packages and status

| WP | Scope | Priority | Status |
|----|-------|----------|--------|
| A | M2.1 playback corrections (Play/Pause, seek, slider) | P0 | VERIFIED |
| B | Visualization architecture (3 families, modular) | P1 | VERIFIED |
| C | Real-time audio analysis (PCM → visualizations) | P1 | VERIFIED (completed by WP B) |
| D | MilkDrop Heritage (engine evaluation + presets) | P1 | **VERIFIED (2026-12-26)** |
| E | RetroAmp Originals rendering architecture | P2 | PENDING |
| F | Crystal Nexus (flagship original visualization) | P2 | **VERIFIED (2026-12-26)** |
| G | Additional originals (Liquid Chromium, Event Horizon, Infinite Architecture) | P3 | **VERIFIED (2026-12-27)** |
| H | Retro Classics (spectrum, oscilloscope, VU, waterfall) | P3 | PENDING |
| I | Visualization Studio (library, embedded/expanded/immersive, Auto DJ) | P3 | PENDING |
| J | Historical visualization investigation (time-boxed) | P4 | PENDING |
| K | Performance and quality (measure, don't assume) | P4 | PENDING |
| — | Delivery: publish ARM64, rollback, docs, morning report | — | PENDING |

Execution protocol: one coherent work package at a time; inspect → implement →
focused verification → commit → update this file → next. No delegate_task.
No M4. Local commits only (no push/tag/PR).

## WP A — M2.1 playback corrections (VERIFIED)

Owner feedback: looks/works generally well; three issues — no clearly accessible
Pause button; seeking within a song does not work correctly; playback-position
slider behaves inconsistently.

### Root causes identified (evidence-backed)

1. **Play/Pause button** — `DeckView` wires the transport button to
   `PlaybackController.PlayPressed`, which while Playing calls `SeekTo(0)`
   (restarts the track). It never pauses, although the button glyph already shows
   "Pause" during playback. `PlayPausePressed` (the correct toggle: Stopped →
   play, otherwise → TogglePause) exists but is unwired. Keyboard (Space), media
   keys and tray all toggle pause correctly — the button is the inconsistent one.
2. **Icon state sync gap** — `PlayPressed`'s Paused branch calls `_output.Resume()`
   without `SyncPlayState()`, so the icon/LED can stay stale after resuming via
   that path. (`SyncPlayState` itself correctly reads the actual output state.)
3. **Seek resumes when paused** — `WasapiOutput.SeekTo` calls `_player.Play()`
   whenever the player is not Playing, so seeking a paused track starts playback
   and desynchronizes engine state from reality.
4. **MP3 Position-seek is broken (verified empirically)** — NAudio 3.3.0
   `MediaFoundationReader.Position` (bytes in decoded-output space) relies on
   Media Foundation's time↔byte mapping for the MP3 demuxer. Probe against the
   owner's real files (read-only) showed landings off by up to +232 s,
   non-monotonic, on the NF file; other MP3s showed mismatches too (probe data
   partially confounded by finding 5). FLAC is ~1-sample accurate and M4B is
   exact, so MP3 (326/338 files) is the affected format. WAV/PCM is exact
   (M1 regression tests pass).
5. **NAudio/MF garbage-sample quirk (probe + production relevance)** —
   `MediaFoundationReader.ReadNextDecoderBuffer` copies `cbBuffer` bytes reported
   by MF; for some MP3s MF occasionally reports buffers longer than the valid
   decoded audio, leaking uninitialized floats (huge/NaN samples) and inflating
   the reader's position accounting. Non-deterministic and geometry-dependent;
   playback-sized sequential reads were clean in a full-file check, but probe
   ground-truth reads hit it. Must be handled/documented; do not trust
   large-buffer reads.

### Fixes implemented (final decisions)

- **Button** — wired to `PlayPausePressed` (toggle: Stopped → play, otherwise
  pause/resume), matching glyph, Space, media keys and tray. `PlayPressed`
  keeps its Winamp restart semantics for its other callers; its Paused branch
  now calls `SyncPlayState()` after `Resume()` so the glyph cannot go stale.
  (`175eb9b`)
- **Seek state** — `WasapiOutput.SeekTo` only restarts a fully Stopped player;
  seeking never changes playback state (a paused track stays paused).
- **MP3 seek strategy — async sequential discard-read** (chosen over the
  alternatives): `TrackChain.Seek` branches on extension. MP3 builds the decode
  pipeline off the UI thread and discard-reads sequentially to the target —
  exactly the path playback uses, so the landing is correct by construction
  (measured 178–330 MB/s; live smoke: 114 ms for a 39 s landing). A generation
  counter + CancellationToken supersede in-flight seeks on newer seeks, track
  changes or clears; old audio keeps playing until a valid position exists.
  Non-MP3 (WAV/FLAC/M4B — probe-verified sample-accurate) keeps the synchronous
  Position seek. Rejected alternatives: frame-scan + pre-skipped stream (MF
  clobbers the offset — see decisions log) and `Mp3FileReader`/ACM (Position
  semantics are file-byte based, seek accuracy unverified; not worth the risk).
- **Garbage-tolerant discard accounting** — `DiscardThrough` counts only bytes
  up to the first clearly invalid float (non-finite or |v| > 1000); wholly
  invalid buffers count in full (stalling is worse than bounded overshoot);
  five consecutive abort the seek. Handles the NAudio/MF uninitialised-tail
  quirk (finding 5) without affecting clean streams.
- **Slider/position** — root cause extended beyond findings 3–4: `PositionMs`
  counted consumed frames only, so **every** seek restarted the displayed
  position at zero (all formats) — slider and LCD crept up relatively. Fixed
  with `TrackStream.StartPositionMs` + absolute `PositionOf` (seek offset +
  consumed frames); the async seek lands `ConsumedFrames` at the counted bytes.
  Drag handling itself was already correct. (`046cd4e`)

### Acceptance criteria

- Reliable Play/Pause (button/keyboard/media keys/tray consistent, icon immediate).
- Accurate seeking (MP3 + FLAC + M4B + WAV), state-preserving, no track changes.
- Stable slider interaction; regression suite passes; separate local M2.1 commit(s).

### WP A investigation evidence (scratch probes, outside repo)

`…\cache\scratch\seekprobe\` — probe 1–5 (A/B fingerprint seek accuracy,
feature-match landing estimation, garbage characterization, frame-walk sanity,
ACM availability, discard throughput). Owner music accessed read-only only.

## Technical decisions log

- 2026-12-16: Seek strategy for MP3 pending probe-5 results (decisive data:
  garbage-aware Position-seek accuracy per file class, ACM availability,
  discard-read throughput). Frame-scan + `StreamMediaFoundationReader` was
  prototyped and REJECTED as architecturally unsound: NAudio's
  `MfByteStreamFromStream` forwards `Seek`/`SetCurrentPosition` straight to the
  underlying stream, so MF can (and does) clobber the pre-skipped offset during
  probing — prototype decoded silence/garbage.
- 2026-12-16 (decided): **MP3 seek = async sequential discard-read.** Probe 6
  showed discard-read throughput of 178–330 MB/s (≈0.1–0.4 s mid-track) and
  that `Mp3FileReader` (ACM) is available on ARM64 but its `Position` space is
  file-byte based with unverified seek accuracy (probe 7's internal check was
  invalidated by mixed coordinate spaces — the "ACCURATE" rows were exactly
  the targets where the requested offset exceeded the file size). The
  discard-read needs no reader seek mapping at all and rides the proven
  playback path. Chosen.
- 2026-12-16 (probe 8): a WAV-content file named `.mp3` opens under MF
  (content sniffing) but its first read buffer is garbage — the fake-MP3
  hermetic e2e test idea was rejected as unreliable; the async path is covered
  by unit tests (DiscardThrough) + live smoke against the owner's real MP3s.
- 2026-12-16 (smoke-caught defect): the first async-seek implementation scaled
  `ConsumedFrames` by `rate/1000` (position read 48× too large → slider pinned
  + spurious gapless prefetch). Fixed to `counted / frameBytes` before commit;
  the live smoke run is what caught it — unit tests alone would not have.
- Garbage-sample quirk (finding 5): production reads are playback-sized;
  documented as a known NAudio/MF limitation. Any probe ground truth must use
  small chunks + garbage retries.
- 2026-12-16 (WP B): GPU presentation = offscreen render + pixel blit
  (revised from the child-HWND swapchain plan after readback measurement:
  0.25–0.89 ms/frame at up to 4K — blit wins on simplicity and risk).
- 2026-12-16 (WP B): fault isolation policy — every GPU failure latches to
  IRIS with a diag entry; a visualization fault must never crash the app or
  touch playback. Verified live during the smoke.
- 2026-12-16 (WP B): persistence/state serialisation — `_stateGate` (atomic
  EngineState read-modify-write) + `_storeGate` (snapshot+write serialised);
  fixes settings rollback under contention (repro 2/24 → 0/24). Commit
  `377913b`.

## Completed commits (this session)

- `175eb9b` fix(m2.1): transport button pauses/resumes instead of restarting
  the track (+ resume-resync, 3 regression tests).
- `046cd4e` fix(m2.1): correct seeking — async discard-read MP3 seek,
  state-preserving SeekTo, absolute post-seek position (6 new tests).
- `377913b` fix(core): serialise engine state updates and persistence
  writes (settings-rollback race; repro 2/24 → 0/24).
- `322bd91` feat(vis): visualization architecture — families, registry,
  D3D11 backend, AURORA (+ completes the WP C PCM→visualisation chain;
  suite 83/83).

## Verification evidence

- Baseline suite: 72/72 (inherited from M2, commit `dce6ccd`).
- Post-fix suite: **81/81** (Core 71 + Audio 10), build 0 errors/0 warnings.
- Published ARM64 build: `publish/RetroAmp` (231 files, PE32+ GUI, machine
  0xAA64, exe 210432 B, 22:44) — self-contained win-arm64.
- **Live smoke** (test instance on the published build, owner's real MP3 —
  Dr. Dre, 291.4 s; instance stopped afterwards; owner state files
  byte-identical to pre-test backup):
  - Space: Stopped→Playing, Playing→Paused, Paused→Playing (all logged).
  - C key: Paused + resumed (Winamp consistency).
  - Right (+5 s) while playing: `seek -> 39360 ms: counted 15114240/15114240
    bytes, position=39360 ms, installed=True` (114 ms; no spurious prefetch;
    playback continued from the landing).
  - Left (−5 s) while **paused**: `seek -> 46670 ms: counted 17921280/
    17921280, position=46670 ms, installed=True`, state stayed Paused
    (state-preserving seek verified live).
- Not verifiable headlessly (owner acceptance): visual glyph rendering,
  audible quality, media-key hardware, tray icon appearance (no vision on the
  local model; Avalonia custom-drawn UI exposes no AX elements beyond the
  title bar).

## Confirmed blockers

- None. (The owner's RetroAmp.exe exited before the smoke test; the smoke
  instance was mine and was stopped afterwards. Owner state files verified
  byte-identical to the pre-test backup.)

## Next concrete action

1. **WP D — MilkDrop Heritage**: read the full mission text
   (`AppData\Local\hermes\composer-pastes\pasted_content_2026-12-16_20-21-04-000_d88b73.txt`,
   sections 5–18) for the MilkDrop/preset requirements, then evaluate
   projectM on ARM64 (the Android reference uses JNI `libprojectM-4` +
   8 bundled `.milk` presets). Time-boxed; Iris remains the documented
   fallback if no viable ARM64 engine exists.
2. WP E/F follow (Originals rendering architecture is already in place via
   WP B; Crystal Nexus builds on `GpuBackend` + the `IGpuVisualization`
   contract).
3. Keep this file updated per work package; morning report in Norwegian
   Bokmål at mission end, ending with Europe/Oslo date/time.

---

## WP B — Visualization architecture (VERIFIED)

### Existing state (inspected)

- `RetroAmp.Core/Analyzer.cs` (322 lines) — already WP-C-grade analysis:
  2048-pt radix-2 FFT (pre-allocated, zero per-frame allocation), 64 log
  bands (36 Hz–17 kHz, pink-noise tilt, attack/fall smoothing), peak-hold,
  triggered waveform + 3-frame trail, per-channel VU ballistics, bass/treble/
  level envelopes, bass-flux beat detection, Silent/HasSignal gating. Fed by
  `PcmTap` (real decoded PCM from the playback thread).
- `RetroAmp.App/Ui/VisualizerPanel.cs` + `VisRenderer.cs` — CPU-drawn (Avalonia
  `DrawingContext`) retro modes: SPEKTRUM / OSCILLOSKOP / IRIS, 16 ms frame
  loop that halts when silent, real-audio driven. This is the seed of the
  **Retro Classics** family.
- Android reference (`C:\dev\RetroAmp`, read-only): `ui/vis/` has
  Analyzer.kt (ported 1:1), Visualizer.kt and **MilkDrop.kt — a JNI bridge to
  libprojectM-4** (`System.loadLibrary("projectM-4")`) plus 8 bundled `.milk`
  presets (assets/milkdrop). The Windows port skipped MilkDrop ("native
  dependency") — WP D evaluates projectM on ARM64.
- Engine state already carries `VisMode`/`VisPreset`/`VisAuto` (persisted);
  `CycleVisMode`/`StepVisPreset`/`ToggleVisAuto` exist; DeckView has mode
  buttons + expanded-mode toggle.

### GPU capability probes (2026-12-16, this machine, scratch/gpuprobe)

- System: `vulkan-1.dll`, `d3d11.dll`, `opengl32.dll`, `d3dcompiler_47.dll`
  all present; NVIDIA RTX Spark N1X (Blackwell), driver 32.0.16.2147.
- Published app process loads `av_libGLESv2.dll` (ANGLE), `d3d11.dll`,
  `d3dcompiler_47.dll` — Avalonia's GPU path initializes in the interactive
  session (M0's headless ANGLE stall does not apply here).
- Veldrid 4.9.0 probe (offscreen, no window):
  - `IsBackendSupported`: D3D11 ✓, Vulkan ✓, OpenGL ✓.
  - Vulkan device creation ✓ (DriverName NVIDIA, 621.47) — but shaders need a
    SPIR-V toolchain (not assumed present).
  - **D3D11 full render ✓**: device (67 ms warm; 16.4 s first-in-process cold
    driver init — production warms the GPU via ANGLE at startup anyway),
    HLSL compile via d3dcompiler ✓, offscreen draw ✓, readback pixel
    (25,229,102,255) ≈ expected ✓.
  - Gotcha: empty vertex layout / VB-less draw → E_INVALIDARG in Veldrid
    D3D11; standard vertex-buffer draws work.
  - Dependency note: Veldrid 4.9.0 pulls Newtonsoft.Json 9.0.1 (known high
    severity) — override with a pinned modern version in the App csproj.

### Decision — rendering architecture

- **RetroAmp Originals backend: Veldrid 4.9 + D3D11**, rendered **offscreen
  and blitted as pixels** (BGRA8 writeable bitmap via `Lock`/`ILockedFramebuffer`,
  memcpy from the D3D11 target). Revised during implementation: the original
  plan (Win32 child-HWND swapchain parented to the Avalonia window) was dropped
  after measuring readback at 0.25–0.89 ms/frame up to 3840×2160 — the blit is
  far cheaper than child-HWND parenting complexity/risk in Avalonia, keeps one
  rendering surface, and avoids resize/focus/z-order edge cases. Rationale
  retained: verified on target hardware, thin HAL (no game engine), HLSL via
  the system d3dcompiler, AnyCPU IL → native ARM64 execution, self-contained
  publish compatible. Vulkan documented as fallback (needs SPIR-V generation
  at build time).
- **Retro Classics** stay CPU-drawn (Avalonia `DrawingContext`) — 2D retro
  modes are cheap and already accepted; GPU compositing of the UI is free.
- **MilkDrop Heritage**: WP D evaluation (projectM ARM64 feasibility); Iris
  remains the documented fallback when no engine is available.
- Separation (mission §5): PCM delivery (`PcmTap`, Core) / analysis
  (`Analyzer`, Core) / rendering backends (per-family) / lifecycle
  (`VisualizationHost`) / preset management (WP D/I) / settings
  (engine state + settings.json) / UI integration (DeckView + panel host).

### WP B implementation plan

1. `Visualization/` in the App: `IVisualization` (Id/Name/Family/Author,
   Initialize/RenderFrame/Shutdown, IsGpuSurface), `VisualizationRegistry`,
   `VisualizationHost` (lifecycle: frame loop, idle-stop, DPI, size, backend
   dispatch), `RetroClassicsVisualization` (wraps the existing three modes),
   `VeldridGpuHost` (child-HWND D3D11 swapchain) + first GPU proof
   visualization (audio-reactive, dark/atmospheric — WP F's Crystal Nexus
   builds on this host in WP F).
2. UI: fourth mode in `Strings.VisModes` selecting the GPU proof visual;
   mode cycling/persistence already generic.
3. Tests: registry (order/favourites/lock/persistence), state transitions
   (init/shutdown/idle-stop on mode change), Analyzer response to known test
   signals (WP C acceptance: synthetic sine/pulse via fake tap).
4. Suite + live smoke (mode switching incl. GPU visual on the desktop,
   playback uninterrupted) + commit + docs (`docs/visualization-architecture.md`).

### WP B implementation results (2026-12-16, commit `322bd91`)

Architecture as built (deviations from the plan above, all deliberate):

- `Visualization/` in the App: `IVisualization.cs` (family model
  `RetroClassics` / `MilkDropHeritage` / `RetroAmpOriginals`;
  `IVisualization` / `ICpuVisualization` / `IGpuVisualization`;
  `VisualizationFrame`), `VisualizationRegistry` (`CreateBuiltIn()` =
  3 classics + AURORA; the list index **is** the persisted `VisMode`,
  kept in sync with `Strings.VisModes` by a regression test),
  `RetroClassicsVisualization` (per-mode wrapper around the existing
  `VisRenderer`), `GpuBackend` (project-wide lazy Veldrid/D3D11 device,
  background warm-up, `GpuUnavailableException`), `AuroraVisual` (first
  RetroAmp Original: night-sky + drifting teal/violet curtains, driven by
  the Analyzer's bass/level/treble/beat envelopes; fullscreen-triangle
  HLSL; `B8_G8_R8_A8_UNorm` offscreen target).
- No separate `VisualizationHost` class: `VisualizerPanel` **is** the
  lifecycle host (registry dispatch, CPU draw vs GPU pixel blit, 16 ms
  loop, idle-stop, DPI-aware sizing). Favourites/lock/preset management
  are WP I scope, not built here.
- Presentation: offscreen render + `WriteableBitmap` blit (see decision
  revision above), not a child-HWND swapchain.
- **Fault isolation (verified live)**: any GPU failure — device creation,
  shader compile, pipeline binding, blit — latches to IRIS, logs to the
  diag file and never crashes the app or touches playback. Proven during
  the smoke when a `ResourceSet` binding bug (pipeline declared zero
  layouts) fell back to Iris mid-run with playback uninterrupted.
- **Dead-code wiring fix**: `DeckView` never called `VisualizerPanel.
  InitAnalyzer`, so the analyser was never created and *every*
  visualisation mode was dead glass. Fixed; live diag now confirms
  `tapRate=48000`, `hasSignal=True`, bands/level reacting to real music.
  This also completes **WP C** (PCM → analysis → drawing chain): the
  Analyzer itself pre-existed (M2, 73-test suite incl. synthetic-signal
  tests via the fake tap); the missing leg was the wiring.

Defects found and fixed during WP B (all live-caught or probe-caught):

1. HLSL: each D3D stage compiles separately — the shared input struct must
   be defined in *both* stages (fragment shader referenced the vertex
   shader's `VSOut` → X3000). Verified with a compile-check probe that
   extracts the exact sources from `AuroraVisual.cs`.
2. `GraphicsPipelineDescription` must declare the resource layouts its
   resource sets bind (was `Array.Empty<ResourceLayout>()` → E_FAIL at
   first bind).
3. Persistence/state races in `PlaybackController` (commit `377913b`):
   unsynchronised `Update` read-modify-write + unserialised
   snapshot-then-write settings/playlist paths → stale snapshot could
   roll settings back under contention (repro 2/24 → 0/24 with the
   `_stateGate`/`_storeGate` fix). Found by the WP B suite run
   (`PlaylistRoundTripsThroughTheStore`, volume 0.8 vs 0.42) — the same
   intermittent failure that had flaked once during WP A.

### WP B verification evidence

- Build 0 errors / 0 warnings; suite **83/83** (Core 73 + Audio 10),
  three consecutive clean runs (incl. one after removing temporary
  diagnostics).
- Repro harness (`scratch/saverace`, outside repo): 8 concurrent workers ×
  24 iterations against the real `PlaybackController`: old code 2/24
  failures (impossible state combinations in the written file, e.g.
  `Volume 0.8 + Repeat true`), fixed code 0/24.
- Published `publish/RetroAmp`: win-arm64 self-contained, PE32+ GUI,
  machine 0xAA64, 246 files, `Veldrid.dll` + `Newtonsoft.Json.dll` (13.0.4
  pin overrides Veldrid's transitive 9.0.1) present.
- Live smoke on the owner's desktop (test instance; owner state files
  restored and verified identical afterwards; no RetroAmp process left):
  - **AURORA renders**: pixel analysis of window captures — stopped =
    empty glass (95 % dark), playing = teal 15.5 % + violet 3.2 % + dark
    sky (Aurora's exact shader palette), 20.8 % of pixels changing over
    2.5 s (continuous curtain drift), no GPU-failure entries in the diag
    log (visual active, not fallback).
  - **Analyzer live**: diag (temporary, removed after) showed
    `tapRate=48000 hasSignal=True` with bands moving with the music
    (band0 0.19→0.77, level ≈0.5 during Dr. Dre); the earlier "static
    spectrum" capture window coincided with the track's quiet intro
    (diag confirmed band0=0.000 there) — not a defect.
  - **Fault isolation**: induced binding failure → Iris fallback, logged,
    playback uninterrupted, app alive.
  - Playback unaffected throughout (diag: `Open ok; player state=Playing`).
- Not verifiable in this session: aesthetic judgement of the visuals
  (no vision on the local model server; pixel forensics used instead —
  owner acceptance pending), MilkDrop/projectM on ARM64 (WP D).

---

## WP D — MilkDrop Heritage (VERIFIED 2026-12-26 — integrated; completion record below)

### Feasibility findings (probed 2026-12-16)

- **Native ARM64 Windows libprojectM-4 exists**: MSYS2 package
  `mingw-w64-clang-aarch64-libprojectm` (file list shows
  `/clangarm64/bin/libprojectM-4-4.dll`). This machine's shell IS MSYS2
  clangarm64 (`git` resolves to `/clangarm64/bin/git`) — check for pacman;
  prefer downloading + extracting the package archive app-local over any
  system-wide install (mission §16: prefer application-local dependencies,
  do not install unnecessary system-wide software).
- Community proof of the ARM64 Windows path: crmne/spotifast PR #682
  (native windows-11-arm runner, arm64 MSVC tools + GLEW, "with MilkDrop
  included"); crmne/projectm-rs PR #2 (libprojectM-4.lib objects all AA64).
- **Toolchain probe on SPARX**: no VS/vswhere, no cmake, no clang/cl in
  PATH, no MinGW — only the MSYS2 clangarm64 base (git). Conclusion: use
  the pre-built MSYS2 DLL (app-local copy, version pinned, license
  recorded) rather than attempting a source build.
- **Integration architecture (fits the WP B contracts)**: P/Invoke
  libprojectM-4 from a MilkDropHeritage visualization implementing
  `IGpuVisualization` (the contract is backend-agnostic): hidden Win32
  HWND + OpenGL context (NVIDIA ICD via opengl32 — GPU probes confirmed
  `opengl32.dll` present) → projectM renders the active `.milk` preset →
  `glReadPixels` → the existing `WriteableBitmap` blit path. Feed PCM from
  `PcmTap` through projectM's sample-queue API — same guarantees as WP C
  (no microphone, no loopback, no blocking the audio thread, bounded).
- **Licensing (must document at delivery)**: projectM/libprojectM is
  GPL-family (verify the exact version from the package/source before
  bundling); RetroAmp is local-only (no conveyance) — record obligations
  anyway. Preset collections: do NOT redistribute without clear rights;
  the Android reference's 8 bundled `.milk` files need their licensing
  checked before any bundling — prefer owner-imported presets.

### PoC verification results (2026-12-17, harness: scratch/projectm-poc, outside repo)

**Dependencies — all native ARM64 (PE machine 0xAA64), app-local vendoring:**
- `libprojectM-4-4.dll` + `libprojectM-4-playlist-4.dll` — MSYS2
  `mingw-w64-clang-aarch64-libprojectm` **4.1.8-1**. DLL SHA256
  (`libprojectM-4-4.dll`): `2a042c2ee7bdb3871168e496b44874aa1aaae1afd9349ca63158a4d45894450d`;
  the MSYS2 package **archive** SHA256 is
  `b83bb78b0099f57823aad4165272793c312d8c68847672edeef00e598f8a204e`
  (the two were conflated in an earlier revision of this record — the DLL
  hash is the authoritative one; full per-DLL table in `native/README.md`).
  License **LGPL-2.1-or-later** (P/Invoke = dynamic linking; obligations
  light for a local-only app; license text ships from the package's
  `share/licenses/libprojectm/LICENSE.txt`).
- `glew32.dll` — MSYS2 `mingw-w64-clang-aarch64-glew` 2.3.1-4 (license in
  package `share/licenses/glew/LICENSE`; record full hash at vendoring).
- `libc++.dll` — MSYS2 clang-aarch64 LLVM C++ runtime (present in
  `/clangarm64/bin`; Apache-2.0 WITH LLVM-exception).
- Only other imports: system OPENGL32 (NVIDIA ICD) + UCRT. No MSYS2
  runtime beyond libc++ needed (verified by PE import dump).

**Empirically verified integration requirements:**
1. **`glewInit()` MUST run before `projectm_create`** (with a current GL
   context) — otherwise access violation (0xC0000005).
2. Hidden top-level window + WGL context: `ChoosePixelFormat`/
   `SetPixelFormat` live in **gdi32.dll**; `wgl*`/`gl*` in opengl32.dll.
   A never-shown window works for offscreen render + `glReadPixels`.
3. **PCM chunking**: `projectm_pcm_add_float` updates must be ≤
   `projectm_pcm_get_max_samples()` (576 @ 44.1 kHz) — larger updates are
   silently discarded (audio never reaches the analyzer).
4. **v4.1.8 renders only to the default framebuffer** — the FBO API
   (`projectm_opengl_render_frame_fbo`) was added AFTER 4.1.8 and is absent
   from the MSYS2 build (export dump: 47 exports, no `_fbo`). Bind FBO 0
   (`GL_FRAMEBUFFER`, read+draw) before `glReadPixels`: projectM leaves its
   internal ping-pong FBOs bound.
5. **Preset duration is sampled at load** (`TimeKeeper.StartPreset`) — set
   duration BEFORE loading; later changes need a reload to take effect.
6. **Preset switch contract**: respond to the switch-requested callback by
   loading the next preset — this also resets projectM's internal
   change-notified flag; ignoring the request blocks all later switches.
7. **Loudness guard artifact**: band relative-ratios are forced to 1.0 when
   the long-term average < 0.001 → sustained silence yields a fake volume
   jump (spurious hard-cut events). A/B tests must use a low noise floor,
   never pure silence.
8. Callbacks: Cdecl, `bool` = 1 byte (`UnmanagedType.I1`). The failed-load
   callback did not fire for garbage data via `load_preset_data` — failure
   reporting appears limited to the file path; treat load errors as silent.

**Verification results:**
- Rendering: built-in idle preset + owner `.milk` (01 Solnedgang) render
  real content — pixel-verified (idle: mean-lum 18.6, 11.1% colored;
  Solnedgang: dark sunset palette, animated, 1–2% frame change).
- **Audio reactivity (PROVEN)**: same preset, real-time paced, real music
  (Bad Meets Evil – Fast Lane, 12 s excerpt, NAudio-decoded) → mean
  frame-diff **0.78** vs quiet noise floor **0.17** (**4.6×**) → REACTIVE.
- Preset switch pipeline: duration-based event fires (hardCut=False);
  hard-cut beat events fire with audio (hardCut=True).
- Performance at 624×321: render 0.25–0.6 ms/frame (mean ≈ 0.3 ms);
  readback adds 0.3–0.9 ms → 60 FPS trivially; 1080p to be measured at
  integration (WP K).
- Screenshots: `docs/screenshots/m3/projectm-*.png` (6 PoC dumps, 2×
  nearest-upscaled for review).

**Preset licensing (RESOLVED):** the Android reference's 8 `.milk` files are
original RetroAmp works (generated by `tools/make_presets.py`); their
NOTICE.txt states they "are distributed as part of RetroAmp" → bundling
them into RetroAmp Windows is legitimate (ship NOTICE.txt alongside).

**Integration design (next step):** dedicated render thread (hidden window +
WGL + projectM instance), 60 FPS pacing, `PcmTap` → chunked PCM feed
(≤ max samples), `glReadPixels` → thread-safe latest-frame buffer →
`VisualizerPanel` blit (same path as CPU/GPU visuals). Fault isolation per
WP B policy: any engine failure latches to Iris, playback untouched. Native
DLLs vendored app-local (repo `native/win-arm64/` + csproj content copy);
`Strings.VisModes` +1 (MILKDROP), `VisModeCount` 5 + tests; preset
management: bundled pool + user import, prev/next/random, favorites,
auto-rotation (engine state already carries `VisPreset`/`VisAuto`).

### Plan (time-boxed per mission §7 — do not spend the session researching)

1. ~~Obtain `libprojectM-4-4.dll` + headers~~ **DONE 2026-12-17** (MSYS2
   package, checksums verified, licenses located; vendoring into repo at
   integration).
2. ~~PoC outside the repo~~ **DONE 2026-12-17** — renders real content,
   audio-reactive (4.6× frame-diff), requirements list above.
3. ~~If the PoC renders: integrate as the MilkDrop Heritage visualization +
   preset functionality~~ **DONE 2026-12-26** — see the completion record
   below.
4. If blocked after reasonable attempts: record the exact failure + likely
   root cause, keep Iris as the documented fallback, and continue with
   WP E/F (RetroAmp Originals — Crystal Nexus is the highest creative
   priority and the architecture already exists via WP B).

### WP D completion record (2026-12-26)

**Status: VERIFIED — integrated, committed on `master`.** One machine-specific
rendering limitation is documented below (ARM64 driver surface defect); the
integration code itself is complete and correct, and Iris remains the
zero-risk fallback mode.

**What was implemented** (continuation of the uncommitted WIP baseline):
- **Engine** (`Visualization/MilkDrop/MilkDropEngine.cs`): dedicated render
  thread (hidden frameless Win32 window + WGL 4.6 context + projectM 4.1.8),
  60 FPS pacing, PCM fed from the tap chunked ≤ `projectm_pcm_get_max_samples()`
  (576), `glewInit` before `projectm_create`, preset duration (30 s, Android
  parity) set before every load, soft transitions after the first load,
  switch-requested callback honored (auto-rotation advances the pool),
  `glReadPixels` (FBO 0 bound first) → thread-safe latest-frame buffer →
  RGBA→BGRA + vertical flip on copy-out.
- **Frame readback fix**: the WIP declared `glReadPixels` but never called it
  (visualizer was black); the readback + publish path is now complete.
- **Preset management** (`MilkDropPresetPool.cs` + UI): bundled pool (8
  `.milk` + NOTICE.txt) + user import (individual files and directories),
  names surfaced, prev/next/random (`[` / `]` / `R` shortcuts, MILKDROP only),
  auto-rotation (`VisAuto`, 30 s cadence), selection persisted (`VisPreset`)
  with engine write-back on every position change (auto-rotation, stepping,
  import selection).
- **UI wiring**: MILKDROP as the fifth mode (`Strings.VisModes`, registry
  order synced with the persisted `VisMode`), deck AUTO toggle + preset
  ticker, import menu items (Norwegian), persistence across restarts.
- **Fault isolation** per WP B policy: any engine failure latches the panel
  to Iris, logs to the diag file, never crashes the app, never touches
  playback (verified live: corrupting the preset dir kills the engine, the
  app and playback survive, panel latches to Iris).
- **Native vendoring**: four ARM64 DLLs app-local via csproj content copy;
  PE machine 0xAA64 verified on the shipped copies; SHA256 verified against
  `native/README.md` (DLL `2a042c2e…`; the `b83bb78b…` value is the MSYS2
  package archive hash — record corrected above). Licenses documented in
  `native/README.md` + `native/LICENSES/`.
- **Graceful-close fix**: the triage build showed the engine window
  off-screen (`SW_SHOWNOACTIVATE`); a visible top-level engine window made
  the app ignore WM_CLOSE (would not shut down). The engine window is now
  hidden (its correct design — a pure GL render surface); graceful close
  re-verified.

**Verification (2026-12-26):**
- Build: 0 errors / 0 warnings (pinned SDK 10.0.405). Suite: **94/94**
  (Core 84 + Audio 10) — WIP baseline was 83 at HEAD; +11 (pool/import/
  controller wrap/write-back coverage).
- Headless engine harness (scratch, outside repo; desktop interactive input
  is unavailable in unattended mode — the harness is the documented
  substitute): ALL CHECKS PASS — real content (631 distinct colours,
  15.2% non-black, Solnedgang dark palette), frame-to-frame change,
  audio coupling 1.54× (music vs silence baseline) and reactivity 1.48×
  (music vs quiet noise floor), preset step/random/import/auto-rotation,
  fault isolation. Reactivity ratios differ from the PoC's 4.6× (different
  track/preset/measurement region — the content band is a quarter of the
  frame on this machine; see the surface defect record) — the brief allows
  explaining a different ratio.
- Live app smoke (published win-arm64 build, owner state): MILKDROP
  auto-starts from the persisted `VisMode`, engine ready (projectM 4.1.8,
  695×807 @ 60 fps, pool 8), **auto-rotation observed cycling at the 30 s
  cadence live** (Solnedgang→Kaleidoskop→Nordlys→…), graceful close, owner
  state files restored byte-identical (SHA256-verified), no process left.
- Evidence: `docs/screenshots/m3/milkdrop-engine-music-{1,2,4}.png`
  (engine frames, real music), `retroamp-milkdrop-stopped.png` (app UI).

**ARM64 driver surface defect (root-caused, workarounded, documented):**
this machine's NVIDIA ARM64 driver (RTX Spark Blackwell, 621.14) allocates
the hidden window's GL surface at ~1/4 scale: render/clear reach only the
bottom quarter band and `glReadPixels` beyond it returns out-of-band data
(horizontal wrap → the content band appears tiled 4×). Empirical rule from
30+ triage runs: surface = intended frame size / 4, independent of window
size, window position, window style, visibility, DPI, GL context version
(4.6.0 confirmed), viewport size, readback height, or FBO redirection
(projectM 4.1.8 renders only to FB 0 — an own-FBO target reads back
all-black). The same band is present in the 2026-12-17 PoC frames (masked
there by zero-filled buffers) — it predates the integration and is a
driver/machine property, not a code defect. Mitigations in place: a
one-shot pre-init engine cycle (host-thread orchestrated) absorbs the
first-engine out-of-band garbage so later engines read back black above the
band; the engine window is frameless + hidden. **Limitation on this
machine:** the MILKDROP picture occupies the bottom quarter band of the
visualizer area (content real, undistorted, audio-reactive). Options for
the owner: (a) NVIDIA driver update may fix the surface allocation;
(b) a D3D11-backed renderer (à la AURORA) would bypass the WGL surface
path entirely but is a larger change; (c) accept the band on this machine.
On a normal GL driver the integration renders full-frame with no code
change.
*(Superseded 2026-12-26: the fix round `t_fcf6b632` (E0–E4) exhausted the
workaround route and the owner rejected the band; option (d) — FB0-defect
detection + Iris fallback — was chosen and implemented. See the option (d)
closeout below; the "bottom quarter band" limitation no longer applies —
on this machine MILKDROP now latches to Iris instead of showing the band.)*

**Deviations:** desktop interactive smoke was impossible (input blocked in
unattended single-query mode) — headless harness + diag/pixel evidence used
instead; the two stale 2026-12-17 live-playing screenshots (pre-fix era)
were moved non-destructively to scratch (`superseded-screenshots/`);
`publish/RetroAmp2` holds an intermediate build (the canonical delivery is
`publish/RetroAmp`, republished with the final hidden-window build).

### WP D option (d) — FB0-defect detection + Iris fallback (2026-12-26, task `t_152ce6ed`)

**Status: VERIFIED — implemented, committed on `master`.** The owner
rejected the quarter band («det er jo bedre enn ingenting, men dette må
forbedres!») and chose option **(d)** — precise FB0-defect detection with a
graceful Iris fallback on defective drivers («D og research», 2026-12-26) —
so the MILKDROP/.milk heritage stays in the code and renders full-frame on
compatible drivers with zero user action.

**Root cause — fix round `t_fcf6b632` (E0–E4, measured; recorded here so the
findings survive scratch pruning):**
- The ARM64 NVIDIA ICD (driver component 621.14, the newest for RTX Spark
  ARM64 — the 621.47 Studio package installs the same component,
  owner-verified) allocates the WGL window-surface **default framebuffer at
  1/4 the size per axis** (156×80 at a 624×321 window; confirmed size-
  independent: 149×173 at the app's 596×692 engine window). There is no
  direct GL query for the default-FB size.
- projectM 4.1.8 overrides the engine `glViewport` every frame and renders
  the full frame into the projectM-window-sized viewport; the rasterizer
  clips against the small FB0, so only the **bottom-left 1/16 corner** is
  ever stored. The 4× horizontal tiling seen in readbacks is
  `glReadPixels` wrap (autocorrelation period 156 = W/4).
- E1 — DPI awareness, window size, pixel format, loader: independent of the
  defect (all fail identically). E2 — pbuffer surface: `wglMakeCurrent`
  rejected on this ICD. E3 — oversized window/projectM: the viewport:FB0
  ratio stays fixed at 4:1. E4 — ANGLE: unreachable from projectM's static
  desktop-GL imports (`glew32.dll` + `OPENGL32.dll`).
- `wglCreateContextAttribsARB` returns NULL on this ICD; legacy
  `wglCreateContext` works (GL 4.6.0). The driver route is exhausted:
  621.14 is the newest graphics-driver component for this platform.

**Implementation (option d):**
- **Detection** — one-shot FB0 surface-scale probe at engine init
  (`MilkDropEngine.ProbeSurfaceScale`, after GL context creation, before
  `projectm_create`): 4× fixed-function warmup (clear + quadrant quads +
  read + swap — required for raster writes to be readable on the defective
  surface, probe-harness cell matrix) → full-frame known-colour
  `glDrawPixels` → `wglSwapBuffers` → zeroed `glReadPixels` → row-coverage
  analysis. Measured vertical ratio: **0.249–0.250 on this machine** (rows
  0..79 of 321 / rows 0..172 of 692 — matches E0 exactly); a healthy driver
  measures ≈1.0. Cost: **10–21 ms** measured on SPARX (five readbacks + one
  analysis pass, one-shot at init — not per frame). The single probe swap
  targets the hidden off-screen window; verified not to disturb projectM's
  subsequent rendering. The pre-init dummy cycle keeps the probe disabled
  (the proven ~400 ms absorption recipe is untouched).
- **Decision logic** — pure, unit-testable (`RetroAmp.Core/MilkDropSurfaceProbe.cs`):
  ratio ≤ 0.50 → **Defective** (latch); ≥ 0.85 → **Healthy** (continue);
  between → **Ambiguous** (borderline: keep MILKDROP + log, the documented
  behaviour). Failed/ambiguous measurement (GL error, exception, no readable
  rows, non-bottom-anchored coverage, degenerate size) → **never latch** —
  a false latch would lose the feature on healthy drivers (task §4.1(e)).
  Diag detail strings are culture-invariant.
- **Fallback** — reuses the WP B fault-isolation latch: the engine `Fail()`s
  with the measured diag entry → `MilkDropVisual` surfaces
  `GpuUnavailableException` → `VisualizerPanel._gpuFailed` latches the panel
  to **Iris for the session**; the persisted `VisMode` stays MILKDROP
  (auto-upgrade: a driver fix or compatible machine restores full-frame
  MILKDROP with no user action). Playback untouched; MILKDROP stays in the
  mode list and stays selected; no new UI.
- **Tests** — `MilkDropSurfaceProbeTest` (+15): 1:1 → no latch; 1/4 → latch;
  0.50 inclusive → latch; 0.85 inclusive → healthy; borderline → keep;
  no-readable-rows / not-bottom-anchored / measurement-failure / degenerate
  → no latch; diag-evidence content; coverage mechanics (per-channel
  tolerance, alpha ignored, half-width row rule).

**Verification (2026-12-26):**
- Build 0 errors / 0 warnings; suite **109/109** (Core 99 = 84 baseline +
  15 new; Audio 10).
- Engine harness (scratch, outside repo): **16/16 checks** — probe-enabled
  engine fails at 624×321 (rows 0..79, ratio 0.249) and 596×692 (rows
  0..172, ratio 0.250); visual latch path throws `GpuUnavailableException`;
  probe-disabled engine unchanged (ready + frames + band luma diag — the
  probe detects, it does not alter rendering); fault-isolation re-test
  (probe off + corrupt pool → classic reason → latch — the probe does not
  hijack the fault path).
- Live app smoke (published win-arm64 build, owner state, unattended):
  MILKDROP auto-starts from the persisted `VisMode=4` → probe latches with
  the measured diag entry (`FB0 surface defect detected: readable coverage
  GL rows 0..172 of 692 (vertical ratio 0.250; inferred FB0 ~149x173 vs
  window 596x692, uniform-scale model per fix-round E0) — latching to Iris
  for this session; MILKDROP preserved for compatible drivers`) +
  `GPU visualisation failed, falling back to IRIS: GpuUnavailableException`;
  playback `state=Playing` (real MP3, read-only); AURORA + SPEKTRUM
  spot-checks clean (playback OK, no diag errors); graceful close (WM_CLOSE)
  on every run; `VisMode` stays 4 across the MILKDROP session; owner state
  files restored byte-identical (SHA256-verified); no process left.
- **Compatible-driver path: implemented but untested on hardware** — no
  compatible ARM64 GL driver exists on this machine; unit tests + code
  review are the evidence (ratio 1:1 → `Healthy` → the engine proceeds
  exactly as before the probe existed). The owner's visual acceptance on a
  compatible machine (or after a driver fix) is the final gate.

### WP F — Crystal Nexus (VERIFIED 2026-12-26, task `t_fd7aa7f2`)

**Status: VERIFIED — implemented and committed on `master`.** RetroAmp's flagship
original visualization: **one D3D11/Veldrid engine with four built-in variant
looks**, rendered **full-frame on SPARX**. The D3D11 path bypasses the WGL/
default-framebuffer defect that blocks MilkDrop on this machine — AURORA's WP B
path already proved D3D11 renders full-frame here, so Crystal Nexus rides the
same proven host path. Owner visual acceptance («is it the coolest?») is the
final gate and stays with him; the technical evidence is below.

**Creative basis:** owner scope decision «1» (motor + varianter, 2026-12-26)
from concept exploration `t_5fb0b8b2` (The Artist: 3 directions + hybrid, 9
concept frames; owner liked all, chose «motor + varianter» = one engine,
several variant looks). Signature look = the A+B hybrid «crystalline nexus»
(concept frame B3). Key frames archived to `docs/design/crystal-nexus/`
(A1, B1, B3, C1 — downscaled 2720×1536 → 900×508; full-res originals remain in
the transient ComfyUI output).

**What was implemented:**
- **Engine** (`Visualization/CrystalNexus/CrystalNexusVisual.cs`):
  `IGpuVisualization` + `IPresetVisualization` on the shared `GpuBackend`
  (D3D11). `B8_G8_R8_A8_UNorm` offscreen target (BGRA — the host memcpies
  straight into an Avalonia `Bgra32` bitmap), staging-texture readback,
  fullscreen triangle via a vertex buffer (probe-verified VB requirement),
  HLSL compiled by the system d3dcompiler, re-Init safe (mode switches /
  resizes / DPI), fault-isolated via `GpuUnavailableException` → Iris latch
  (WP B policy). Driven entirely from the shared `Analyzer` — no second
  analysis path.
- **Variant pool** (`RetroAmp.Core/CrystalNexus/`): pure and unit-testable.
  Four built-in looks share the one engine (a fragment-stage branch on the
  variant selector): signature «crystalline nexus» (A+B hybrid, **default**),
  «nexus energy» (A), «crystal lattice» (B), «deep flow» (C). Selection /
  wrapping / randomisation / auto-rotation (30 s cadence — MilkDrop/projectM
  and Android parity) + persisted-state push. No user import in WP F (preset-
  library management is WP I).
- **Audio mapping** (`CrystalNexusAudio.cs`): bass/treble/mid envelopes + a
  64→16 band downsample from the shared Analyzer → shader uniforms. bass →
  core flare + shockwave + scale pulse; mid → filament brightness + node
  firing + travelling pulses; treble → sparks + glints + dispersion;
  level/drive → expansion + density + light speed; beat → shockwave ring.
- **Shaders** (`CrystalNexusShaders.cs`): one vertex stage + one fragment
  stage (four variant branches + shared utilities: voronoi crackle, fbm noise,
  spectral palette, shockwave, vignette + 1/255 temporal dither — the Aurora
  baseline). Particles render as soft round glints (not blocky cells); the
  lattice carries prismatic iridescent facet edges.
- **Integration:** `CRYSTAL NEXUS` appended as the 6th mode (index 5,
  `Strings.VisModes`) so every previously persisted `VisMode` keeps its
  meaning; registry order == `VisModes` order (test-asserted). Added
  `Settings.IsPresetMode`; the keyboard (`[` / `]` / `R`) and deck (AUTO
  toggle, vis-bar arrows, name ticker) preset gating now covers both preset
  modes. Variant selection persists through the existing `VisPreset` /
  `VisAuto` — the MilkDrop host wiring is family-agnostic and was reused
  unchanged (no new persistence schema, no host changes beyond the gating).

**Verification (2026-12-26):**
- Build: 0 errors / 0 warnings (pinned SDK 10.0.405). Suite: **125/125**
  (Core 115 = 99 baseline + 16 new; Audio 10).
- Unit tests (`CrystalNexusTest` +15, `PlaylistStoreTest` +1): variant pool
  (signature first, 4 distinct shader modes, wrap both directions, large-delta
  wrap, absolute-select wrap, deterministic random, `PushState` idempotence,
  rotation fires only at the 30 s interval and only when enabled, manual change
  resets the clock), audio mapping (mid-band average, downsample averaging +
  edge targets), `IsPresetMode` coverage.
- **Full-frame evidence (hard acceptance §10.2):** `probes/CrystalNexusProbe`
  (headless harness on the real D3D11/GpuBackend/Analyzer path, fed by a
  synthetic 120-BPM musical tap) renders all four variants at 960×540, 200
  frames each. Measured per-variant coverage: bounding box 1.000 × 1.000,
  4×4 grid lit 1.000, lit fraction 0.99–1.00, all four edge margins lit —
  content spans the whole frame (no corner clipping; contrast the WGL FB0
  defect's ~1/16 corner). Audio-reactive envelopes over the track: bass
  0.33–0.80, level 0.04–0.55, treble 0.08–0.31, mid 0.22–0.49, **19 beats**
  detected. Re-Init safety verified (shutdown + re-initialize).
- Visual QC (captured frames, `docs/screenshots/m3/crystal-nexus-*.png`): all
  four variants distinct and on-target — signature (faceted nodes + refractive
  filaments + prismatic flares + dominant core), nexus energy (white-hot core +
  starburst filaments + node mesh), crystal lattice (faceted crystals +
  silvery prismatic edges + amber inner glow), deep flow (warm ribbon spine +
  cool tendrils + plankton dust).
- Live app smoke (unattended, owner state): launched with persisted
  `VisMode=5` → `Main entry → framework initialized → MainWindow assigned →
  GPU backend ready (D3D11 warm-up)`, stable (~176 MB, Console session 1),
  **zero Crystal Nexus / GPU errors or fault-latch**; graceful kill; owner
  state files restored byte-identical (SHA256-verified: settings `f11cc442…`,
  playlist `84df88ed…`); no process left.
- Regression: AURORA shares `GpuBackend` unchanged; MILKDROP untouched (label
  fix `[^1]` → `[VisModeMilkDrop]`, same string); WP D option (d) FB0 detection
  + Iris latch unchanged (the diag history confirms the latch still fires for
  MILKDROP on this machine).

**Deviations / limitations:**
- Desktop interactive input is unavailable (unattended single-query mode) —
  the probe harness + captured frames + diag log are the documented substitute
  (WP D precedent). The live run verified launch / integration / persistence,
  not click-through.
- The owner's visual/judgement acceptance is the final gate — technical
  evidence is delivered; he approves the look in motion.
- `probes/CrystalNexusProbe` builds on demand (not part of `RetroAmp.sln`),
  following the `probes/AudioProbe` pattern.
- Concept frames archived downscaled (900×508) to keep the repo light.

### WP G — Liquid Chromium + Event Horizon + Infinite Architecture (VERIFIED 2026-12-27, task `t_f243f18a`)

**Status: VERIFIED — implemented and committed on `master`** (code: `527e708`
Liquid Chromium + Event Horizon, `ca524e9` Infinite Architecture; docs commit
follows). The three remaining **RetroAmp Originals**, each a genuinely distinct
premium cinematic visualization on the proven D3D11/Veldrid offscreen path
(WP F Crystal Nexus precedent — bypasses the WGL/FB0 defect that blocks
MilkDrop on this machine), appended as mode indices 6/7/8 so every persisted
`VisMode` keeps its meaning. Owner visual acceptance («is it the coolest?»)
is the final gate and stays with him; the technical evidence is below.

**Shared WP G infrastructure (new, pure Core, unit-tested):**
- `VisSpectrum` — band maths shared by the three visuals (14 bass / 20 treble /
  30 mid / 16 shader bands), mid-band envelope, and a zero-allocation
  `Span`-based 64→16 downsample for the render hot path. Crystal Nexus keeps
  its own verified helpers (untouched).
- `VariantPoolBase<T>` — the WP F pool semantics (30 s auto-rotation cadence,
  wrap both directions, large-delta wrap, absolute-select wrap, deterministic
  random, `PushState` idempotence, manual change resets the rotation clock)
  as a generic base for the three new pools. The Crystal Nexus pool itself is
  byte-for-byte unchanged to protect the verified WP F path.
- `probes/OriginalsProbe` — one shared probe harness for all three visuals:
  full-frame metrics (bounding box, 4×4 grid, lit fraction, edge margins),
  beat count over the synthetic 120-BPM track (identical tap to WP F), the
  audio-vs-silent coupling ratio, and per-frame render+readback cost at probe
  (960×540) and panel (720×900) sizes; JSON report + PNG capture. Builds on
  demand (not part of `RetroAmp.sln`), following the `CrystalNexusProbe`
  pattern.

**What was implemented (per visualization):**

- **LIQUID CHROMIUM (index 6)** — «a reflective, fluid metallic sculpture.
  Organic deformation. Silver and deep-blue palette.» Raymarched metaball +
  fbm-displacement field with chrome shading from a **designed studio
  environment** (sharp horizon line + rectangular softbox windows + fine
  LED-scale detail — multi-scale reflection structure is what reads as
  mirror; a smooth gradient dome reads matte), filmic exposure tone map,
  temporal dither. Shading normals come from the undisplaced field (sculpture
  variants) or the displaced field (tide — its waves are the surface detail).
  Three built-in looks: «liquid chrome» (signature: dark sculpture, silver +
  deep blue), «mercury bloom» (anchor sphere + six close-orbiting droplets),
  «obsidian tide» (wide dark-metal mound field). Audio mapping: bass drives
  the primary swell (`DriveTarget` bass weight 0.5 — a primary motion),
  midrange articulates surface ripple, treble sharpens specular glints; the
  drive follower's release keeps energetic passages smooth (no uncontrolled
  flashing).
- **EVENT HORIZON (index 7)** — «a deep-space-inspired audiovisual
  environment. Three-dimensional particle fields. Gravitational movement.
  Central vortex. Strong spatial depth. Blue-white lighting.»
  Volume-marched gravitational accretion vortex: Keplerian differential
  rotation, logarithmic spiral arms swept inward by the bass (with silence
  the vortex nearly stands still — a wide, measurable audio range), analytic
  ray–sphere event-horizon capture (sharp black shadow) + a screen-space
  photon ring that is **not** density-gated (a lensing phenomenon, visible
  even where the disk is thin), stylized Doppler beaming asymmetry, a wide
  white-hot inner zone cooling to deep blue, soft round noise stars + faint
  nebula, and a beat light-pulse travelling down the disk. Three built-in
  looks: «event horizon» (signature), «deep field» (pulled back over a wide
  star field), «accretion storm» (bright turbulent disk). Audio mapping:
  bass → infall (0.30–1.30), mid → turbulence (0.15–1.00), treble → glints,
  level + beat kick → a bounded energy pulse (a controlled heartbeat, never
  a strobe). The «particle fields» are the volumetric dust-glint system +
  star field — designed, depth-carrying, not cheap star particles.
- **INFINITE ARCHITECTURE (index 8)** — «an evolving abstract architectural
  environment. Endless geometric structures. Glass and metal. Luminous
  edges. Strong perspective. Camera movement through impossible spaces.»
  Raymarched endless corridor: repeating ribbed modules (protruding
  rectangular-ring frames), glass panels between the frames (dark tint +
  fresnel + accent reflection), metal shell reflecting the corridor's own
  lights as environment bands, luminous edges (rib inner-edge strips +
  junction lines + a beat light pulse travelling down the corridor),
  luminous panel seams (normal-aware — walls get horizontal seams too),
  per-module edge rhythm (hash variation — the corridor is not a uniform
  zoom loop), a gentle corridor-curve domain warp («impossible space»,
  music-driven), and a camera flight (constant graceful dolly + bounded beat
  push + sway/bob/roll) through space that dissolves into vanishing-point
  glow («endless»). Three built-in looks: «infinite architecture» (signature:
  cyan-white corridor), «glass cathedral» (amber-lit tall vertical space),
  «monolith drive» (fast pass between massive close slabs). Audio mapping:
  bass → dolly multiplier + rib breath (the corridor tightens with the low
  end), mid → corridor twist/curve, treble → luminous-edge power, beat →
  light pulse + camera push.

**Mode wiring (house pattern, WP F precedent):** indices appended last (6/7/8);
`Strings.VisModes` 9 entries; `Settings.VisModeCount` 9 +
`VisModeLiquidChromium`/`VisModeEventHorizon`/`VisModeInfiniteArchitecture`
constants + `IsPresetMode` extended; registry order == `VisModes` order
(test-asserted). Variant navigation (`[` / `]` / `R` / AUTO) and persistence
(`VisPreset` / `VisAuto`) reused unchanged — no second persistence scheme, no
host changes beyond the gating + appended registry entries. Per-mode fault
isolation (3c26404) preserved: a failure in one new mode latches only that
mode to Iris; playback is never affected.

**Verification (2026-12-27):**
- Baseline (measured before changes): HEAD `3c26404`, suite **127/127**.
  Final: suite **184/184** (Core 172 + Audio 12; +57 net new — `VisSpectrum`
  + the three per-visual suites + `PlaylistStoreTest` updates). Build
  0 errors / 0 warnings (pinned SDK 10.0.405).
- **Full-frame evidence (acceptance §8.2):** `OriginalsProbe` renders all
  nine built-in looks at 960×540, 200 frames each — **FULL-FRAME VERDICT:
  PASS** on every variant (bounding box 1.000×1.000, 4×4 grid lit 1.000, all
  edge margins lit; mean luminance 6.8–40.7/255 across looks — deep-space
  looks are intentionally dark but span the frame).
- **Audio reactivity (acceptance §8.3):** 19 beats detected over the
  synthetic track (WP F parity); audio-vs-silent coupling ratios — Liquid
  Chromium **2.48×**, Event Horizon **3.65×**, Infinite Architecture
  **2.56×** (WP D precedent 1.54×). Envelopes over the track: bass
  0.33–0.80, level 0.04–0.55, treble 0.08–0.31, mid 0.22–0.49.
- **Frame cost (acceptance §5):** panel size 720×900 — Liquid Chromium mean
  3.13 ms, Event Horizon 3.26 ms, Infinite Architecture 1.78 ms (max ≤ 12.1
  ms) — all inside the 60 FPS budget (16.7 ms) with the readback/blit path.
  Render loops are allocation-free (uniforms + band downsample into
  pre-allocated buffers).
- **Visual QC (captured frames, `docs/screenshots/m3/liquid-chromium-*.png`,
  `event-horizon-*.png`, `infinite-architecture-*.png`):** iterative review
  of the actual rendered output with refinement rounds (mission rule). Liquid
  Chromium locked at stylized-premium acceptability: signature 8/10, obsidian
  tide 7/10, mercury bloom 5/10 (droplets reflect a near-constant environment
  region — accepted as stylization). Event Horizon: «acceptable as a
  stylized premium deep-space visualization» (spiral structure 7/10, hot
  inner disk 8/10, Doppler asymmetry 6/10). Infinite Architecture: signature
  7/10 («reads as constructed space»), glass cathedral 7/10 («polished,
  high-end»), monolith drive 6/10 and clearly distinct. The nine looks are
  visibly distinct from each other and from AURORA / CRYSTAL NEXUS (subject,
  palette and motion language all differ; no rainbow cycling anywhere).
- **Live smoke (acceptance §8.6, 2026-12-27 11:18–11:21 Oslo):** published
  win-arm64 self-contained to `publish/wp-g-smoke` (alternate dir); launched
  once per new mode (VisMode 6/7/8) with a command-line test track — each
  run: `Main entry → framework initialized → GPU backend ready (D3D11
  warm-up) → Open ok; player state=Playing → classic desktop lifetime
  exited` (graceful close), **zero new errors or fault-latches** (the only
  `failed` entries in the diag history are the documented MILKDROP FB0
  defect from prior sessions), ~210–212 MB working set, playback
  uninterrupted. Owner state files restored byte-identical (SHA256-verified:
  settings `ed266c8c…`, playlist `84df88ed…`); no process left.
- **Regression:** the six pre-existing modes untouched (registry appends
  only); AURORA / CRYSTAL NEXUS share `GpuBackend` unchanged; MILKDROP +
  option-(d) latch unchanged; the persisted `VisMode` 0–5 semantics preserved
  (test-asserted). One pre-existing test-side race fixed:
  `AddPathsAppendsAndPlaysFirstWhenStopped` asserted `Playing` immediately
  after the track count converged, racing the async playback start — verified
  pre-existing at baseline `3c26404` in a throwaway worktree (failed 3/4),
  fixed by waiting for the state transition. A rare `AtomicWrite` MoveFile
  conflict (~1-in-4) was observed between two controller test instances
  sharing one store directory (same `.tmp` path) — a test-infrastructure
  race, not a single-instance product defect; the product persistence code
  was deliberately left untouched.

**Deviations / limitations:**
- Desktop interactive input is unavailable (unattended single-query mode) —
  the probe harness + captured frames + diag log are the documented
  substitute (WP D/F precedent). The live runs verified launch / integration /
  persistence per mode, not click-through. Interactive paths **not** covered
  by headless verification (named explicitly per acceptance §8.7): mode-button
  clicks, deck vis-bar arrows, `[` / `]` / `R` / AUTO key handling in the
  running GUI, window resize while a new visual runs, and expanded/compact
  layouts. These flow through the WP F-verified host wiring (`IsPresetMode`
  gating + `PlaybackController` preset methods, unit-tested) with the
  registry/label additions only.
- The visual-quality bar is stylized-premium acceptability (mission §4.3
  allows convincing approximations; the looks are not path-traced
  references). Known approximation limits: Event Horizon has no gravitational
  lensing of background stars (screen-space ring approximation); Infinite
  Architecture's large shell planes are smooth gradients without micro-texture.
  The owner's visual/judgement acceptance is the final gate.
- `probes/OriginalsProbe` builds on demand (not part of `RetroAmp.sln`).
