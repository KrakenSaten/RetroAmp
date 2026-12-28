# RetroAmp Windows — M1 progress log

Keep this file current after each step: **done / next / known problems**.

## Step 1 — Commit the finished core port — DONE (2026-12-15)

**Done**

- `RetroAmp.Core` port committed: `Track`/`TrackInfo`/`AudioFormats`, `M3u` (parse/write/stream detect),
  `PathIndex`, `PlaylistOps` (Next/Previous/Move), `IAudioTap` contract.
- `RetroAmp.Core.Tests` (port of the Android `CoreLogicTest.kt`, 10 tests) — **10/10 passed**.
- `RetroAmp.sln` added (Core, App, Tests).

## Step 2 — Analyzer port — DONE (2026-12-15)

**Done**

- `RetroAmp.Core/Analyzer.cs`: 1:1 port of the Android `ui/vis/Analyzer.kt` — radix-2 FFT (2048),
  64 log bands with pink-noise tilt, peak-hold caps, triggered waveform (192) + 3 glow trails with AGC,
  VU ballistics per channel, bass-flux beat detection, silent-decay path. Zero allocation per frame.
- `AnalyzerTest.cs`: 8 tests — band discrimination (1 kHz → band 34 at 44.1/48 kHz), waveform trigger +
  clamp + AGC boost, VU rise/decay-to-silent, beat detection on bass pulses, range/NaN safety,
  no-signal path, low/high tone registration.
- Verified: `dotnet test` **18/18 passed** (10 core + 8 analyzer).

**Known problems**

- AGC gain is capped at 8x in the original; very quiet signals therefore never reach full waveform scale
  (faithful behaviour, noted so it is not mistaken for a defect).

## Step 3 — Library, M3U, settings and persistence — DONE (2026-12-15)

**Done**

- `MediaLibrary`: recursive folder scan (AddFolder order, depth limit, access-error tolerance),
  file/M3U/folder resolution, M3U import with direct-path + PathIndex fallback, http-stream skip,
  UTF-8/Windows-1252 decode (hand-rolled 1252 table — no extra package), path normalisation
  (backslash / forward slash / file:// URL).
- `PlaylistStore` + `Settings`: atomic playlist.m3u + settings.json in %LOCALAPPDATA%\RetroAmp,
  corrupt-file resilience, value clamping, persisted folder roots (M3U import survives restarts).
- `PcmTap`: port of the Android AudioTap ring buffer (1<<17 frames, position anchor, heard-position
  read window, 120 ms clamp, mono duplication, unit-range clamping) with an injectable clock.
- `PlaybackController`: port of PlayerEngine (play/pause/stop/next/prev, queue, shuffle/repeat,
  volume, messages, add paths/folder, remove/move/queue, duration scan, debounced save, load state);
  `IAudioOutput`/`IMetadataReader` abstractions keep Core free of audio dependencies.
- `Strings`: Norwegian UI text ported 1:1 from strings.xml.
- Tests: +28 (MediaLibrary 6, PlaylistStore 5, PcmTap 7, PlaybackController 10). Suite **46/46 passed**.

**Known problems**

- Playlist entries whose files no longer exist are dropped on load (Android keeps SAF URIs, which are
  always resolvable; Windows paths cannot be).
- Album art / artist / bitrate extraction is not implemented yet (app-layer metadata reader comes with
  step 4); the LCD falls back to the drawn disc and plain titles until then.

## Step 4 — Real audio pipeline — DONE (2026-12-15)

**Done**

- `WasapiOutput` (IAudioOutput): default render device via NAudio 3.3 (`WasapiPlayer`, shared mode,
  event sync, 200 ms latency); chain output format = device mix format as float32.
- `TrackChain`: gapless chain — Media Foundation decode (`RequestFloatOutput`), MF resampler to the
  mix rate, byte-level PCM→float and mono↔stereo adapters (NAudio's WaveToSampleProvider rejects
  PCM/extensible-float in 3.3, so conversion is hand-rolled), engine track predictor for gapless
  preparation (~1.5 s ahead), PCM tap of the final stream with played position.
- `NaudioMetadataReader`: duration from the decoded stream, average bitrate from size/duration.
  Tag fields (artist/album/art) deferred to M2 — no compressed test files on this machine.
- Core: `IAudioOutput` gains `SetTrackPredictor` + `TrackAdvanced`; controller syncs state on
  gapless advance and uses `Random.Shared` (predictor runs on the render thread).
- New test project `RetroAmp.Audio.Tests` (4 end-to-end tests against generated WAVs, headless WASAPI):
  playback + tap + auto-stop, gapless advance without device stop, seek, metadata.
- Suite **51/51 passed** (47 core + 4 audio), zero warnings.

**Known problems**

- Gapless works for consecutive local tracks with known duration; streams without duration fall back
  to stop-and-reopen (small gap). Device changes while playing are not handled (M1 scope).
- WasapiOutput construction throws if no active render device exists; the app has no graceful
  no-audio mode yet (will surface as a startup error dialog in step 5/6).

## Step 5 — Interface true to the Android version — DONE (2026-12-15)

**Done**

- Full UI port in `src/RetroAmp.App/Ui/`, drawn 1:1 from the Compose reference:
  - `RetroColors`/`Dims` — the complete palette and mouse dimensions.
  - `RetroButton` + `ButtonSkin` — recessed well, metallic cap, LED toggles, press/hover tweens.
  - `TransportGlyph`/`PanelGlyph` — vector transport and panel icons (never emoji).
  - `RetroSlider` — scrub/commit slider with LED fill and milled knob (seek + volume).
  - `LcdDisplay` — seven-segment clock, status icon, KBPS/KHZ/STEREO badges, SHUF/REP,
    track/volume/queue line, rolling marquee, drawn spinning disc, click = remaining/elapsed,
    wheel = volume. Slim variant for compact layout.
  - `VisualizerPanel` + `VisRenderer` — spectrum (LED segments + peak hold), neon oscilloscope
    with afterglow, Iris (magic eye, radial spectrum, VU gauges, beat pings). Frame loop runs
    only while playing/visible.
  - `PlaylistView` — owner-drawn rows, selection (Ctrl/Shift), drag reorder with insertion line,
    queue badges, playing marker, empty state, context menu hook, scrollbar.
  - `MainViewModel` — selection/cursor/anchor logic ported 1:1.
  - `KeyboardShortcuts` — Winamp keys (Z X C V B L Q, Space, Enter, Del, arrows, PgUp/PgDn,
    Home/End, Ctrl+A, Alt+arrows, +/-, left/right seek).
  - `DeckView` — wide/tall/compact layouts with the same breakpoints, expanded visualiser mode
    with vis bar, compact strip, context menu overlay, title strip with power LED.
  - `MainWindow` — engine wiring, file/folder dialogs, drag and drop from Explorer,
    command-line files, window title ("Spor - RetroAmp"), save on close.
  - `NullOutput` — graceful no-audio-device fallback (UI runs, engine reports failure).
- Core additions: `PlaybackController.Tap` now exposes the active output's tap (the analyser
  reads real PCM); `OutputSampleRate`/`OutputChannels` for the LCD badges.
- Strings: context menu labels added (exact Norwegian from the reference).
- Avalonia 12 API adaptations: public `Render`, `PointerWheelEventArgs.Delta.Y`,
  `PushedState` disposal, `DataTransfer.Items` drops, `RoundedRect`-free drawing.

**Verification**

- Build: 0 errors, 0 warnings (net10.0-windows).
- Suite: 51/51 passed (47 core + 4 audio).
- Smoke: app launches, creates the window and stays running without exceptions
  (headless session; visual check still needs André's interactive desktop).

**Known problems**

- Visual layout verified by code review only — pixel-level fidelity needs the desktop session.
- Context menu opens at a fixed position for the compact-strip menu button (pointer position
  not threaded through); track menu uses the right-click position correctly.
- No window icon yet (M2 candidate).

## Step 6 — Self-contained win-arm64 build — DONE (2026-12-15)

**Done**

- `dotnet publish src/RetroAmp.App -c Release -r win-arm64 --self-contained true`
  → portable folder `publish/RetroAmp/` (215 MB): `RetroAmp.exe` (PE32+ ARM64 GUI apphost)
  with the full .NET 10 + WindowsDesktop runtime, Avalonia and NAudio bundled.
- Verified: the exe starts and stays running with no dotnet CLI, SDK, Hermes or Emerald
  involved (fresh `m0-diag.log` entry; process killed only by the test timeout).
- `README.txt` (Norwegian) in the publish folder; tracked copy at `docs/README-portable.txt`.
- `publish/` added to `.gitignore` (the folder is a delivery artifact, not source).

**Known problems**

- win-x64 is not published (the target machine is ARM64); the RID can be changed with the
  same command if ever needed.

## M1 Recovery — reopened after real-world acceptance (2026-12-16)

M1 was reported complete, but the owner's real-world acceptance test found critical functional
failures: "+ FIL" / "+ MAPPE" produced no response, drag-and-drop produced no response, and
music could not be added or played. M1 was reopened (M2 explicitly not started). Root causes
were isolated with diagnostic evidence and fixed.

**Root causes (evidence-backed)**

1. **Button clicks dead (every `RetroButton`).** `OnPointerReleased` hit-tested the pointer's
   LOCAL position against parent-space `Bounds` → `Bounds.Contains` was always false → `Clicked`
   never fired. The same coordinate-space mismatch existed in `LcdDisplay`, `VisualizerPanel`
   (used the already-up button state at release) and `DeckView.ContextMenuOverlay` (menu rows and
   playlist→deck coordinates).
2. **Folder-picker selections silently dropped.** `OpenFolderAsync` gated on
   `folder.Path is { IsFile: false }`, but `Uri.IsFile` is a *scheme* check (true for every
   `file://` URI, folders included), so every folder was discarded. `OpenFilesAsync` shared the
   pattern.
3. **Drag-and-drop dead.** Avalonia's `DragDropDevice` only raises drag events when the first
   `Interactive` ancestor has `DragDrop.AllowDrop=true` (an inherited flag). RetroAmp never set
   it, so no drag event ever reached `OnDrop`.

**Corrections implemented**

- `RetroButton`/`LcdDisplay`/`VisualizerPanel`: local hit surface + pointer capture on press +
  `InitialPressMouseButton` on release.
- `DeckView`: context-menu rows made menu-local; playlist right-click position converted to deck
  space at subscription.
- `MainWindow.OpenFolderAsync`/`OpenFilesAsync`: accept the picker path unconditionally, project
  `IsFile ? LocalPath : ToString()`, and log the add.
- `MainWindow`: `DragDrop.SetAllowDrop(window, true)` + window-level DragOver/Drop handlers;
  `OnDrop` sets `Handled`; a leftover duplicate handler registration was removed (harmless —
  Avalonia's `EventRoute` skips a handler once `Handled` is set and `handledEventsToo=false` —
  but redundant).
- `WasapiOutput`: log `Pause`/`Resume` transitions for verifiable play state.

**Files changed** (commit `e43a9a1`)

`src/RetroAmp.App/Ui/RetroButton.cs`, `Ui/LcdDisplay.cs`, `Ui/VisualizerPanel.cs`, `Ui/DeckView.cs`,
`MainWindow.cs`, `Audio/WasapiOutput.cs`.

**Verification**

- Unit suite: **52/52 passed** (48 core + 4 audio), pinned SDK, zero warnings — including the new
  regression test `ProjectStoragePathAcceptsFileAndFolderUris` (folder-picker path extraction).
- Desktop synthetic verification: transport buttons, Winamp keys (Enter/X/C/Space/V/L/Shift+L/
  +/-), volume slider, seek (timing-confirmed), pause/resume (state logs), playlist + settings
  persistence across restart, clean close.
- **Owner-verified (real world):** the owner added a real MP3 (`C:\MP3\div\...mp3`) through the
  + FIL picker — added to the playlist, decoded (44100 Hz, 249208 ms) and playing. This confirms
  the critical add→play path with compressed audio.
- Norwegian dialog titles confirmed live: "Legg til lydfiler", "Velg mappe med musikk".

**Owner acceptance round 2 (2026-12-16) — drag-and-drop still fails**

The owner re-tested: adding individual MP3 files (button), adding an entire folder (+ MAPPE) and
actual MP3 playback all **PASS**. Drag-and-drop of individual files and of entire folders from
Explorer both **FAIL**. The AllowDrop fix is present in the tested build (the 09:59 publish DLL
contains `SetAllowDrop`), so that conclusion was incomplete.

Avalonia 12.2.1 was traced end to end (Win32 `OleDropTarget`/`OleContext`, `DragDropDevice`,
`DragDrop`): the window is registered as an OLE drop target only when the UI thread is STA, and
drag events are raised only when the hit element's first `Interactive` ancestor has the inherited
`AllowDrop`. A runtime diagnostic built this round proves all of that holds:

    DnD diag: thread=2 apartment=STA uiThread=True allowDrop(window)=True allowDrop(deck)=True

So the cause is not STA and not AllowDrop/inheritance. The remaining candidates are only observable
during a real drag (`RegisterDragDrop` result, OLE delivery/UIPI, the `GetTarget` hit-test at the
drop point, or the drop data), so a **diagnostic build** was published (`publish/RetroAmp`, 11:45)
that logs every drag event (`DragEnter`/`DragOver`/`DragLeave`/`Drop` + item counts and paths). An
owner Explorer drag will localize the break. The file/folder pickers and playback are untouched.

**Also fixed/cleaned this round**

- `PlaylistView.HitIndex`/`InsertIndex` 3px offset — FIXED: both now use the same `ListTop`
  (`BezelInset + HeaderHeight`) that `Render` draws rows at; the `BezelInset` constant is shared.
- Obsolete `InputProbe` diagnostic block removed from `MainWindow`; operational error logging kept.
- Context menu and wheel-volume end-to-end confirmation remain pending owner interaction.

**Owner acceptance round 3 (2026-12-16) — drag-and-drop root cause found and fixed**

The owner re-tested with the diagnostic build and dragged real files/folders from Explorer. The log
localized the break precisely:

    DnD: DragEnter arrived (items=2)
    Drop: 2 item(s), 0 path(s):
    Drop: no usable paths in the drop data
    Drop: 8 item(s), 0 path(s):

OLE delivery works (DragEnter/DragOver/Drop fire) and the drop DataTransfer contains the items, but
path extraction returned zero. Root cause: `DataTransfer.Items` enumerates `DataTransferItem`
wrappers, and `CollectPaths` type-switched on the wrapper itself (`case IStorageItem` / `case
string`), which never matches — so every item was skipped.

Fix (commit `229f666`): `CollectPaths` now reads the paths through Avalonia's typed accessor
`DataTransfer.TryGetFiles()` (which unwraps each item to its `IStorageItem` and collects all of
them), projected with the same `MediaLibrary.ProjectStoragePath` the pickers use; a `TryGetText()`
fallback covers text-format `file://` URIs. `OnDrop` keeps the folder→`AddFolder` / file→`AddPaths`
classification (the engine already skips unsupported files and scans folders audio-only) and now
logs failures. The temporary DnD diagnostics were removed; operational drop logging kept.

Verification: win-arm64 build clean (0 warnings); suite **52/52**; data flow source-verified. A real
Explorer drag (owner acceptance) and the republish are the remaining steps — the republish is
blocked while two instances run from `publish/RetroAmp` (owner permission required to close them).

## M1 acceptance (2026-12-16) — FORMALLY ACCEPTED

The owner manually tested drag-and-drop with the corrected published Windows ARM64 build
(`publish/RetroAmp`, 12:41): **drag-and-drop works** (single files, multiple files, folders and
mixed selections). Together with the previously owner-verified pickers and real MP3 playback,
**M1 is formally accepted**.

- **Accepted source baseline:** `79ffd94` (master), including the DnD fix `229f666`.
- **Accepted published executable:** `publish/RetroAmp/RetroAmp.exe` (self-contained win-arm64,
  12:41 build). This is the accepted M1 delivery baseline.
- All M1 investigations and acceptance tests are complete — do not repeat them.

## M2 — Metadata, artwork and desktop integration (started 2026-12-16)

**Scope** (Director's approved plan v1.0/v1.1 + the items this log deferred to M2):

| Item | Source | Status |
|---|---|---|
| Tag metadata (artist/album/embedded art) | deferred in steps 3/4 + `NaudioMetadataReader` | **done** `086a0da` |
| Album-art rendering on the LCD (ArtView parity) | `LcdDisplay` fallback note | **done** `086a0da` |
| Window/exe icon | step 5 known problem ("M2 candidate") | **done** `f7066f4` |
| Media keys (`WM_APPCOMMAND`/`VK_MEDIA_*`) | plan: unconditional M2 | **done** `dc5d22b` |
| System tray | plan: unconditional M2 | **done** `b019e73` |
| Context-menu compact-strip positioning | step 5 pending defect | **done** `ef52cc9` |

Already delivered in M1 (no M2 work): gapless (= prefetch via the TrackChain predictor) and
resampling (MF resampler to the mix format). Out of scope: FLAC/Opus *decode* via native
toolchain (owner decision 4), SMTC flyout/lock screen (conditional; M0 probe never run),
MilkDrop/projectM (M3).

**Approach:** tag parsing is hand-rolled in Core (zero new dependencies, matching the project's
hand-rolled-1252 precedent), MP3 first (the owner's collection), unit-tested with synthetic
containers; art decoding uses SkiaSharp (already a transitive dependency of Avalonia.Skia).

## M2 implementation — DONE (2026-12-16)

All six M2 items are implemented, committed locally and verified (no push / no tag / no PR):

- **Tag metadata + album art** (`086a0da`): `TagReader` (Core) hand-rolls ID3v1/ID3v2.2/2.3/2.4,
  FLAC vorbis+PICTURE and MP4 `ilst` (zero new dependencies, robust against malformed input;
  OGG/WMA unsupported — the owner has none). `NaudioMetadataReader.ReadInfo` now returns real
  artist/album/art on the engine's background metadata task. `LcdDisplay` renders the art with
  Android ArtView parity (rounded 4px frame, 1.5px black stroke, ContentScale.Crop; the full
  variant always shows the box, the slim variant only when art exists; drawn-disc fallback kept).
  20 new unit tests with synthetic containers.
- **Window/exe icon** (`f7066f4`): SkiaSharp-generated retro disc (RetroColors + drawn-disc motif);
  multi-size `retroamp.ico` (16–256) via `ApplicationIcon` + embedded PNG for `Window.Icon`.
- **Media keys** (`dc5d22b`): `WM_APPCOMMAND` window-proc subclass → play/pause, next, previous,
  stop (per-window/foreground; global SMTC stays conditional — the M0 probe was never run).
- **System tray** (`b019e73`): Avalonia `TrayIcon` — icon, tooltip, click-to-restore and a
  Norwegian transport menu; best effort, disposed on close.
- **Context-menu fix** (`ef52cc9`): the compact-strip menu button opens the menu above itself
  (right-aligned, clamped into the deck bounds) instead of a fixed top-right point; the playlist
  right-click is unchanged. This resolves the step-5 known problems "context menu opens at a fixed
  position" and "no window icon yet".

**Verification:** full build 0 errors / 0 warnings; suite **72/72** (68 Core incl. 20 TagReader +
4 Audio); real-file metadata 336 files → 305 artist / 291 album / 239 art (SkiaSharp decoded 8/8
sampled covers); published win-arm64 self-contained build (ARM64 PE32+ GUI exe, icon embedded,
231 files); smoke launch started, opened the window with the correct title, stayed stable and
played a track (TrackChain, state=Playing) with no crash and no Application-log error.
Desktop-bound visual / tray / media-key acceptance remains with the owner.

## Current status

**M1 accepted. M2 COMPLETE — metadata + album art + icon + media keys + tray + context-menu fix,
committed locally (`ef52cc9`) and published as a win-arm64 self-contained build. Awaiting the
owner's desktop acceptance.**


**Known problems (global)**

- M0 caveats still apply: GPU/ANGLE + touch/DPI need André's interactive desktop; the visual
  fidelity of the new UI has not been checked on a real screen yet.
- No compressed-audio test files or encoders on this machine (M0 finding); MP3 decode is
  owner-verified, FLAC/Opus/WMA decode remains unverified locally (MF decode is the owner's
  collection's responsibility; tag parsing for these formats is covered by M2). WAV is fully
  testable locally.
- Tag metadata (artist/album/embedded art) is implemented in M2 (see above); before M2 the LCD
  fell back to the drawn disc and plain titles, exactly like the Android original when a file
  carries no tags.

## M2.1 + M3 WP A–C (2026-12-16 night)

Owner mission: M2.1 playback corrections + M3 visualization renaissance. Details and evidence:
`docs/M3_EXECUTION.md` (authoritative continuation record).

- M2.1 (WP A) — VERIFIED, commits `175eb9b` / `046cd4e` / `4332247`: transport button
  pause/resume; seek never changes playback state; MP3 seek via async sequential discard-read
  (NAudio 3.3.0 `MediaFoundationReader.Position` probe-verified broken for MP3 — landings off
  by up to +232 s); absolute post-seek position (`StartPositionMs`); slider drag guards.
  Suite 81/81; live smoke passed; rollback copy `publish/rollback-m2.1`.
- Persistence race — fixed, commit `377913b`: unsynchronised `EngineState` read-modify-write +
  unserialised snapshot-then-write settings/playlist paths let a stale write roll settings back
  under thread-pool contention (repro harness: 2/24 failures before, 0/24 after). `_stateGate`
  + `_storeGate`.
- M3 WP B (+ C) — VERIFIED, commit `322bd91`: `Visualization/` layer (family model, registry
  keyed by persisted `VisMode`, CPU/GPU contracts), Veldrid 4.9 + D3D11 offscreen rendering with
  pixel blit (readback 0.25–0.89 ms/frame at up to 4K), project-wide lazy GPU backend with
  background warm-up, fault isolation (any GPU failure latches to Iris — verified live, never
  crashes, playback untouched), AURORA (first RetroAmp Original, audio-reactive shader), fourth
  mode. `InitAnalyzer` was never called → every visualisation was dead glass; fixed, completing
  the PCM→analysis→draw chain (WP C). Suite 83/83 ×3. Live smoke: AURORA palette + animation
  pixel-verified, analyzer bands reacting to real music (diag), playback uninterrupted; owner
  state files restored byte-identical.
- Dependencies added: Veldrid 4.9.0 + explicit Newtonsoft.Json 13.0.4 pin (overrides Veldrid's
  transitive 9.0.1, known vulnerability).
- WP D (MilkDrop Heritage) — VERIFIED, 2026-12-26: libprojectM 4.1.8 native ARM64 vendored
  app-local (4 DLLs, PE 0xAA64, SHA256 + licenses in `native/README.md`); MILKDROP wired as the
  fifth mode on the WP B architecture — dedicated render thread (hidden frameless window + WGL +
  projectM), 60 FPS, chunked PCM (≤576), `glReadPixels` (FBO 0) → blit, preset pool (8 bundled +
  user import), prev/next/random (`[`/`]`/`R`), 30 s auto-rotation, persisted `VisPreset` with
  engine write-back, fault isolation → Iris. Suite 94/94 (+11 vs HEAD). Headless engine harness
  (desktop input unavailable unattended): all checks pass — real content (631 colours), audio
  coupling 1.54×, reactivity 1.48×, preset switching + import + fault isolation. Live smoke:
  auto-rotation cycled at 30 s cadence, graceful close, owner state byte-identical.
  The machine-specific ARM64 surface defect (driver allocates the GL surface at ~1/4
  scale — picture confined to the bottom quarter band; present since the PoC) was
  root-caused by fix round `t_fcf6b632` (E0–E4: unfixable in code, driver route exhausted)
  and resolved by owner decision (d): full record in `docs/M3_EXECUTION.md` §WP D.
- WP D option (d) — FB0-defect detection + Iris fallback — VERIFIED, 2026-12-26
  (task `t_152ce6ed`): one-shot surface-scale probe at MILKDROP engine init
  (warmup + known-colour drawPixels + readback row-coverage; 10–21 ms) detects the
  defect (0.249–0.250 on this machine; ≈1.0 healthy); pure decision logic in
  `RetroAmp.Core/MilkDropSurfaceProbe.cs` — ≤0.50 → latch to Iris with measured diag,
  ≥0.85 → keep, borderline/ambiguous/measurement-failure → keep + log (never latch on
  a false positive). Persisted `VisMode` stays MILKDROP → auto-upgrade on a driver fix
  or compatible machine. Suite 109/109 (+15 tests); engine harness 16/16; live smoke:
  probe latches with measured diag, playback + AURORA/SPEKTRUM unaffected, graceful
  close, owner state byte-identical. Compatible-driver full-frame path implemented but
  untestable on this machine (unit tests + code review; owner acceptance is the gate).
- WP F (Crystal Nexus — flagship original visualization) — VERIFIED, 2026-12-26
  (task `t_fd7aa7f2`): RetroAmp's flagship original — one D3D11/Veldrid engine with four
  built-in variant looks (signature «crystalline nexus» A+B hybrid default + «nexus
  energy» + «crystal lattice» + «deep flow»), full-frame on SPARX via the proven D3D11
  path (bypasses the WGL/FB0 defect that blocks MilkDrop). `CrystalNexusVisual` =
  `IGpuVisualization` + `IPresetVisualization` on the shared `GpuBackend`, reusing the
  MilkDrop preset wiring/persistence (`[`/`]`/`R`/AUTO + persisted `VisPreset`/`VisAuto`);
  pure variant pool + audio mapping in `RetroAmp.Core/CrystalNexus`; driven solely from
  the shared Analyzer. CRYSTAL NEXUS appended as the 6th mode (index 5). Suite 125/125
  (+16); `probes/CrystalNexusProbe`: all four variants full-frame at 960×540 (bbox
  1.000×1.000, grid 1.000, edges lit), audio-reactive (19 beats); live smoke: VisMode=5
  → GPU backend ready, zero errors/latch, owner state byte-identical. AURORA/MILKDROP/
  (d)-latch unchanged. Owner visual acceptance is the final gate. Full record:
  `docs/M3_EXECUTION.md` §WP F.
- WP G (three additional originals — Liquid Chromium, Event Horizon, Infinite
  Architecture) — VERIFIED, 2026-12-27 (task `t_f243f18a`): the three
  remaining RetroAmp Originals on the proven D3D11/Veldrid offscreen path
  (WP F precedent), appended as mode indices 6/7/8 so every persisted
  `VisMode` keeps its meaning. Liquid Chromium (6): raymarched fluid-metallic
  sculpture, designed-studio chrome environment, three looks (liquid chrome /
  mercury bloom / obsidian tide). Event Horizon (7): volume-marched
  gravitational accretion vortex (Keplerian spiral arms + event-horizon
  capture + photon ring + Doppler beaming), three looks (event horizon / deep
  field / accretion storm). Infinite Architecture (8): raymarched endless
  ribbed corridor of glass and metal, luminous edges + seams, music-bent
  «impossible space», three looks (infinite architecture / glass cathedral /
  monolith drive). Shared pure Core infrastructure (`VisSpectrum`,
  `VariantPoolBase<T>`) + `probes/OriginalsProbe` harness; preset navigation
  + persistence reused unchanged. Suite 127/127 → 184/184 (+57); probe: all
  nine looks full-frame PASS (bbox 1.000×1.000, grid 1.000, edges lit), 19
  beats, coupling 2.48× / 3.65× / 2.56× (WP D precedent 1.54×), panel frame
  cost 1.78–3.26 ms (60 FPS budget); live smoke per new mode: GPU backend
  ready, playback uninterrupted, graceful close, zero fault-latches, owner
  state byte-identical. Visual QC locked at stylized-premium acceptability;
  owner visual acceptance is the final gate. Commits `527e708` + `ca524e9`.
  Full record: `docs/M3_EXECUTION.md` §WP G.
- Perf/sync round (task `t_b0d71d2d`, 2026-12-28, commits `777d0cc` +
  `03a285b` + record commit): owner-reported symptom cluster — vis lags
  music, slow startup, laggy UI — measured, root-caused, sync fixed. M0:
  opt-in instrumentation (`RETROAMP_PERF=1` PerfProbe + Diag startup stages +
  loopback calibration harness) + full baseline (startup stages cold/warm,
  all 9 modes tick stats, audio→vis sync offset). M1: `PcmTap.OutputLatencyUs`
  back-compensates the measured 205 ms handoff→heard latency + tap-anchor fix
  — beat detection went from 183 ms BEFORE the audible onset to 18 ms AFTER
  (|median| ≤ 50 ms target met, no drift, 5 new PcmTap tests; suite
  189/189). M2: UI-thread saturation hypothesis rejected by measurement
  (handler p95 ≤ 4.2 ms = 4× headroom, overruns 0–0.1%); GPU period gap
  (~8 ms, non-handler, not bitmap-size) + rare non-GC spikes characterized —
  no frame-loop changes, rationale recorded. M3: startup floor measured
  (window-opened ~0.6–0.85 s warm / ~3.7 s cold; post-show GPU shader compile
  2.1–2.3 s blocks UI — follow-ups recommended: shader disk cache,
  ReadyToRun). Full record: `docs/PERF_SYNC.md`.
- Audit-fix round (task `t_6a0093b4`, 2026-12-28, commits `404109a` … `dad54f9`):
  owner order «Rette feil» — corrected the 2026-12-28 codebase-audit findings.
  M1 (the highest-value fix): natural-end auto-advance was dead (`WasapiOutput`
  cleared `_hasItem` before raising `TrackEnded`, so the engine's `State == Ended`
  guard could never fire) — reworked the output state machine (`_hasItem`/`_ended`
  latch) so a natural end advances/skips/loops, and the gapless predictor now
  signals open-failures (`PredictionFailed`) so an unplayable mid-playlist file
  skips. Plus minors m1–m6, m8–m10 and zero-risk polish (p1–p6, p10, p11, p14,
  p16, p17, p19); deferred m11/p7/p8/p9/p12/p13/p15/p18 with reasons. 5 new tests
  (3 M1 regression + m5 + m6); suite 189 → 194 (Core 182 + Audio 12), 0W/0E.
  Full per-finding record: `docs/AUDIT_FIXES.md`.
- Resize-freeze fix (task `t_7cf25311`, 2026-12-28): owner live test — dragging
  the window resize froze the GPU visualizations ~5 s before resuming. Root
  cause (Director trace, verified in code before implementing):
  `VisualizerPanel.EnsureCurrentVisual` re-Initializes the GPU visual on every
  resize tick, and each GPU wrapper's `Initialize` recompiled BOTH HLSL shaders
  per call (constant, size-independent sources) on the UI thread — measured
  15 ms–2.9 s per resize tick by shader complexity (a Liquid Chromium drag of
  4 resizes blocked 11.6 s). Fix: shaders, pipeline, vertex/uniform buffers,
  layout and resource set are created once and cached; a resize rebuilds only
  the size-dependent surfaces (render target, staging texture, framebuffer);
  disposal split (`DisposeSurface` = resize path, `DisposeAll` = Shutdown /
  Dispose). Same pattern applied identically to all five D3D11 wrappers — the
  brief named four, but AURORA carries the identical defect and the owner's
  report covers all GPU Original modes. Post-fix measured: resize Initialize
  0.0–2.0 ms per visual (Liquid Chromium drag 11,644 ms → 0.7 ms); rendered
  output unchanged — 48/48 probe PNGs byte-identical pre/post fix, resize
  round-trip pixels identical for all five visuals (the cached pipeline stays
  valid across framebuffers of any size — Veldrid/D3D11, probe-verified),
  full-frame verdicts PASS. Suite 194/194, 0W/0E. No regression test added:
  no clean seam exists without a GpuBackend testability refactor (out of
  scope) — verification = probe evidence + the owner's live resize test.
- Next: owner live feel test of the perf/sync round (beat sync, startup, UI
  responsiveness — `docs/PERF_SYNC.md`), owner live re-test of the resize
  fix (drag-resize in a GPU mode must resume immediately, no freeze), and
  owner visual acceptance of WP G
  (the three new originals) — the «is it the coolest?» gate is his. Remaining
  mission work packages: WP H (Retro Classics), WP I (Visualization Studio),
  WP K (performance campaign) per the mission plan. The Heritage track
  (MilkDrop/projectM) is PARKED per owner decision 2026-12-26 — WP D +
  option (d) stay verified, no further work.

