# RetroAmp Windows — Full Codebase Audit (read-only report)

**Task:** `t_52ff5439` · **Auditor:** Master of Code (@developer) · **Date:** 2026-12-28 11:19 (Europe/Oslo)
**Baseline:** `master` @ `34d00ee` · **Scope:** all 65 production `.cs` files under `src/` (13,822 lines) + targeted test review
**Mode:** static analysis only — no app launch, no audio playback, no `%LOCALAPPDATA%\RetroAmp` access, no source changes. The only repo change is this report (docs-only commit on `master`).

---

## 1. Methodology

1. **Baseline verification** — `git log` / `git status` matched the brief exactly (clean tree except untracked `LICENSE` + `README.md`).
2. **Intent reading** — `docs/PROGRESS.md`, `docs/SESSION_STATE.md`, `docs/PERF_SYNC.md`, `docs/M3_EXECUTION.md` read first, to avoid re-reporting documented/accepted behaviour and to understand the Android-port intent.
3. **Full static read** — every production file under `src/` read in full (or, for the four HLSL-in-C# shader files and two large visual wrappers, read structurally with targeted extraction; depth noted per file in §3).
4. **Evidence discipline** — every finding was cross-checked against the code (not the docs) and, where a claim depended on a call-site or library behaviour, verified by grep/trace. Claims that could not be verified locally (NAudio 3.3.0 internals, IL-only package) are marked **HYPOTHESIS** with the specific unknown stated.
5. **Baseline re-verification** — `dotnet build` + `dotnet test` run for context (brief-sanctioned): build 0 warnings / 0 errors; tests 189/189 green (Core 177 + Audio 12, 0 skipped). No source was touched.
6. **Library semantics** — NAudio 3.3.0 XML docs inspected from the local NuGet cache. The package ships IL only; event-ordering internals that could not be confirmed from docs/code are hypotheses, not findings.

## 2. Baseline verification (acceptance criterion 4)

| Check | Result |
|---|---|
| `git log --oneline -1` | `34d00ee docs(perf-sync): round completion record + progress entry` ✓ |
| `git status -s` | clean except untracked `LICENSE`, `README.md` ✓ |
| `dotnet build RetroAmp.sln -c Debug` | **0 Warning(s), 0 Error(s)** (SDK 10.0.405, per `global.json`) ✓ |
| `dotnet test RetroAmp.sln --no-build` | **189/189 passed** (RetroAmp.Core.Tests 177, RetroAmp.Audio.Tests 12), 0 failed, 0 skipped ✓ |

## 3. Coverage table (acceptance criterion 1)

Depth key: **F** = read in full · **S** = structural read (layout, call sites, uniform/buffer contracts; pixel-level shader correctness is the probe's job and was verified by WP F/G acceptance) · **P** = partial (noted reason).

### RetroAmp.App (38 files, 10,325 lines)

| File | Lines | Depth | Notes |
|---|---|---|---|
| `App.cs` | 25 | F | |
| `Program.cs` | 36 | F | STAThread, render-mode env, PerMonitorV2 |
| `MainWindow.cs` | 488 | F | DnD, pickers, media keys, tray, cmdline |
| `Diag.cs` | 76 | F | |
| `M0SpectrumControl.cs` | 160 | F | dead code (p2) |
| `Audio/TrackChain.cs` | 559 | F | decode chain, gapless, seek, adapters |
| `Audio/WasapiOutput.cs` | 229 | F | device/player/latency |
| `Audio/NullOutput.cs` | 38 | F | no-device fallback |
| `Audio/NaudioMetadataReader.cs` | 58 | F | |
| `Interop/MediaKeysInterceptor.cs` | 73 | F | |
| `Ui/DeckView.cs` | 987 | F | layout, seek-hold, menus, ticker |
| `Ui/LcdDisplay.cs` | 562 | F | |
| `Ui/MainViewModel.cs` | 163 | F | |
| `Ui/PlaylistView.cs` | 350 | F | |
| `Ui/RetroButton.cs` | 322 | F | |
| `Ui/RetroColors.cs` | 103 | F | |
| `Ui/RetroSlider.cs` | 169 | F | |
| `Ui/TransportGlyph.cs` | 217 | P | structure + logic read; glyph vector paths (lines ~60–217) are cosmetic drawing, skimmed only |
| `Ui/VisRenderer.cs` | 422 | F | |
| `Ui/VisualizerPanel.cs` | 386 | F | frame loop, fault latch |
| `Ui/KeyboardShortcuts.cs` | 126 | F | |
| `Ui/PerfProbe.cs` | 174 | F | |
| `Visualization/GpuBackend.cs` | 59 | F | |
| `Visualization/IVisualization.cs` | 144 | F | |
| `Visualization/VisualizationRegistry.cs` | 58 | F | |
| `Visualization/AuroraVisual.cs` | 277 | F | |
| `Visualization/RetroClassicsVisualization.cs` | 51 | F | |
| `Visualization/MilkDrop/MilkDropEngine.cs` | 958 | F | GL context, render loop, commands |
| `Visualization/MilkDrop/MilkDropVisual.cs` | 112 | F | |
| `Visualization/MilkDrop/ProjectM.cs` | 191 | F | P/Invoke surface |
| `Visualization/CrystalNexus/CrystalNexusVisual.cs` | 282 | F | |
| `Visualization/CrystalNexus/CrystalNexusShaders.cs` | 407 | S | cbuffer/u0–u6 layout cross-checked vs 28-float uniform array; constant-bound loops; no textures/discard |
| `Visualization/LiquidChromium/LiquidChromiumVisual.cs` | 295 | F | |
| `Visualization/LiquidChromium/LiquidChromiumShaders.cs` | 420 | S | cbuffer/u0–u7 vs 32-float array; same checks |
| `Visualization/EventHorizon/EventHorizonVisual.cs` | 296 | P | fields + RenderFrame + uniform layout read in full; remaining = D3D resource boilerplate identical to CrystalNexus (verified by diff-pattern); shader S below |
| `Visualization/EventHorizon/EventHorizonShaders.cs` | 384 | S | |
| `Visualization/InfiniteArchitecture/InfiniteArchitectureVisual.cs` | 296 | P | same rationale as EventHorizon |
| `Visualization/InfiniteArchitecture/InfiniteArchitectureShaders.cs` | 372 | S | |

### RetroAmp.Core (27 files, 3,497 lines)

| File | Lines | Depth |
|---|---|---|
| `Analyzer.cs` | 326 | F |
| `PcmTap.cs` | 167 | F |
| `PlaybackController.cs` | 722 | F |
| `MediaLibrary.cs` | 231 | F |
| `PlaylistStore.cs` | 191 | F |
| `PlaylistOps.cs` | 84 | F |
| `M3u.cs` | 141 | F |
| `TagReader.cs` | 558 | F |
| `Strings.cs` | 109 | F |
| `Track.cs` | 57 | F |
| `IAudioTap.cs` | 20 | F |
| `VisSpectrum.cs` | 68 | F |
| `VariantPoolBase.cs` | 107 | F |
| `MilkDropPresetPool.cs` | 145 | F |
| `MilkDropSurfaceProbe.cs` | 148 | F |
| `CrystalNexus/CrystalNexusAudio.cs` | 61 | F |
| `CrystalNexus/CrystalNexusVariant.cs` | 10 | F |
| `CrystalNexus/CrystalNexusVariantPool.cs` | 107 | F |
| `EventHorizon/EventHorizonAudio.cs` | 52 | F |
| `EventHorizon/EventHorizonVariant.cs` | 10 | F |
| `EventHorizon/EventHorizonVariantPool.cs` | 20 | F |
| `InfiniteArchitecture/InfiniteArchitectureAudio.cs` | 53 | F |
| `InfiniteArchitecture/InfiniteArchitectureVariant.cs` | 10 | F |
| `InfiniteArchitecture/InfiniteArchitectureVariantPool.cs` | 21 | F |
| `LiquidChromium/LiquidChromiumAudio.cs` | 49 | F |
| `LiquidChromium/LiquidChromiumVariant.cs` | 10 | F |
| `LiquidChromium/LiquidChromiumVariantPool.cs` | 20 | F |

### Tests (secondary — brief §4)

`PipelineTest.cs`, `SeekBehaviourTest.cs`, `VisFaultIsolationTest.cs` (RetroAmp.Audio.Tests) read in full; used as behavioural evidence for M1. The 177 Core tests were **not** individually read (suite green; test-quality observations limited to what the three Audio files reveal). Test-quality notes appear inline where a test masks or misses a production risk.

---

## 4. Findings

**Severity counts:** critical **0** · major **1** · minor **10** · polish **19** · hypotheses **3** (overlapping m1/p9/H2 — hypotheses are the unverifiable components of findings, listed separately in §4.6).

### 4.1 Critical

None found. No crash path, data-loss path, or security/privacy defect was identified in the LOCAL_ONLY context (no network surfaces, no credentials, no untrusted-input injection paths; library/tag parsing is defensive and bounded).

### 4.2 Major

#### M1 — Auto-advance on natural track end is dead: the `State == Ended` guard can never be true

- **Severity:** major · **Confidence:** high
- **Location:**
  - `src/RetroAmp.App/Audio/WasapiOutput.cs:195–214` (`OnPlaybackStopped` clears `_hasItem` at line 203 **before** raising `TrackEnded` at line 212)
  - `src/RetroAmp.App/Audio/WasapiOutput.cs:72–79` (`State` returns `OutputState.Idle` whenever `!_hasItem`)
  - `src/RetroAmp.Core/PlaybackController.cs:402–406` (`OnTrackEnded`: `if (_output.State == OutputState.Ended) Next(auto: true);`)
  - `src/RetroAmp.App/Audio/TrackChain.cs:283–291, 325` (predictor self-exclusion + silent open-failure; `return 0` natural end)
- **Description.** When a track ends *naturally* (`TrackChain.Read` returns 0 because no prefetch was prepared), `WasapiPlayer` stops → `OnPlaybackStopped` sets `_hasItem = false` → only then raises `TrackEnded`. By the time `PlaybackController.OnTrackEnded` runs (dispatched via `Post`), `_output.State` is `Idle`, never `Ended`, so the guard is false and `Next(auto: true)` never executes. `SyncPlayState` then parks the engine in `Stopped`. Gapless promotion (the predictor path) is unaffected — it never stops the device — which is why normal playlist playback works and hid this.
- **Reachable scenarios (all verified by trace):**
  1. **Unplayable file mid-playlist.** The predictor swallows the open failure silently (`TrackChain.cs:286` `catch (Exception) { _predictionDone = true; }` — `TrackFailed` is never raised), the previous track ends naturally, and playback **stops at the end of the previous track instead of skipping** to the next playable one. With the owner's ~336-file library, one corrupt/codec-problem file is a realistic trigger. The designed skip loop (`OnTrackFailed` → `_failures` → `Next`) is never reached because the failure is swallowed at prediction time.
  2. **Track with unknown duration.** `remaining = long.MaxValue` (`TrackChain.cs:274–276`) → prefetch never triggers → every track ends naturally → no auto-advance at all.
  3. **Single-track playlist + REPEAT.** The self-exclusion guard (`TrackChain.cs:283` `next.Id != _current.Track.Id`) correctly prevents self-prefetch, so the track ends naturally — and instead of looping, playback stops (the TrackEnded path that would have handled it is dead).
- **Evidence.** Test `GaplessChainAdvancesToNextTrackWithoutStopping` (PipelineTest.cs) asserts `endedCount == 1` and final `PlayState.Stopped` after a 2-track run — proving `TrackEnded` fires at true end and that `_hasItem` is already false there (both paths converge on `Stopped`, so the test cannot distinguish correct from broken). `PlaysWavThroughWasapiWithTapAndAutoStopsAtEnd` likewise only covers the single-track stop. Neither broken scenario (bad file mid-playlist, unknown duration, single-track repeat) has a test. Mid-track *decode* exceptions are unaffected: they propagate out of `TrackChain.Read` → `PlaybackStopped` with `e.Exception != null` → `TrackFailed` → skip works (WasapiOutput.cs:204–208).
- **Suggested fix.** Raise `TrackEnded`/`TrackFailed` *before* clearing `_hasItem` (or make `State`/the guard consult the player's own state rather than `_hasItem`); additionally have the predictor raise `TrackFailed` (or a distinct "prediction failed" signal) when `OpenStream` throws, so the skip loop engages for bad files; add regression tests for the three scenarios above.
- **Note.** This is the single highest-value fix in the report: it touches the gapless state machine, the most safety-critical audio code, and it directly affects core transport reliability (skip, repeat, continuous playback).

### 4.3 Minor

#### m1 — Stale one-shot `_expectStop` can swallow the next natural track end (HYPOTHESIS component H1)

- **Severity:** minor · **Confidence:** medium (mechanism verified; NAudio event semantics unverified — see H1)
- **Location:** `WasapiOutput.cs:34` (flag), `:145–152` (`Clear`), `:172–179` (`Stop`), `:195–202` (consume); call sites `PlaybackController.cs:497–498` (`RemoveIds`), `:511–512` (`Clear`), `:207–208` (`Play` catch — dead path, see p1).
- **Description.** `Stop()` and `Clear()` have identical bodies: each sets `_expectStop = true` and calls `_player.Stop()`. Removing or clearing the **currently playing** track calls both back-to-back (`PlaybackController.cs:497–498`), so the flag is set twice and the player is stopped twice. `_expectStop` is a one-shot boolean with no reset on `Open`/`Resume`. If NAudio's `WasapiPlayer.Stop()` does not re-fire `PlaybackStopped` for an already-stopped player (H1), the second `_expectStop = true` remains armed → the **next** natural track end is consumed as an "expected stop" → `_hasItem` stays true, `TrackEnded` is never delivered, and the UI freezes showing "Playing" with a frozen position; ▶/pause become unresponsive until ■ (Stop) re-syncs the state.
- **Scenario:** delete the currently-playing track (common cleanup), then let any subsequent track play to its natural end.
- **Suggested fix:** make the flag generation-based (increment on Stop/Clear, compare-and-consume in the handler), or set it only when the player is actually playing, or clear it on `Open`/`Resume`.

#### m2 — Render-thread lock is held across file I/O while the UI polls the same lock at ~30 Hz

- **Severity:** minor · **Confidence:** high (mechanism); medium (perceptibility on target hardware)
- **Location:** `TrackChain.cs:263–328` — the entire `Read()` body runs under `_lock`, including the predictor call (`:280`) and `OpenStream` (`:285`: file open + Media Foundation init + resampler setup). UI side: `WasapiOutput.cs:84–109` (`PositionMs` getter → `TakeAdvancedTrack` + `_chain.PositionMs`), polled by the LCD ticker (~33 ms, `DeckView.cs`), the seek-slider `ValueFunc`, `PlaybackController.cs:344` (`Prev`), `:360` (`SeekToFraction`), `:371` (`SeekBy`).
- **Description.** At every track boundary the render thread can hold `_lock` for the duration of the next track's `OpenStream` (realistically 10–150 ms on ARM64 with cold cache), while UI polling threads block on the same lock. This is exactly when the gapless handoff happens — the most perceptually sensitive moment. The perf round measured mid-track handler p95 ≤ 4.2 ms and rejected UI-thread saturation; boundary stalls were not separately characterised, and the owner reports the app "feels somewhat laggy".
- **Suggested fix:** predict under the lock, but perform `OpenStream` outside it (open → publish under lock), or split the lock (track-state vs stream-data). Feeds naturally into the WP K performance campaign.

#### m3 — Output device is `devices[0]`, not the default endpoint (comment/code mismatch)

- **Severity:** minor · **Confidence:** high
- **Location:** `WasapiOutput.cs:46–49` vs doc comment `:10–11` ("on the default render device").
- **Description.** `EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)` then `devices[0]` — enumeration order is not guaranteed to place the user's default device first. On a multi-output machine (HDMI + headphones, virtual cables) audio may land on the wrong endpoint, with no UI indication.
- **Suggested fix:** `GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)` with fallback to enumeration; correct the comment either way.

#### m4 — Volume drag writes `settings.json` synchronously on every pointer move

- **Severity:** minor · **Confidence:** high
- **Location:** `RetroSlider.cs` (`OnScrub` fires per pointer move during drag) → `DeckView.cs` (`_volume.OnScrub = f => engine.SetVolume(f, true)`) → `PlaybackController.cs:374–381` (`SetVolume` → `SaveSettings()` — JSON serialise + `File.WriteAllBytes` + atomic `File.Move`, on the UI thread).
- **Description.** A single volume drag produces tens of synchronous disk writes per second plus a `StateChanged` event and LCD message flicker per move. The engine already has a debounced `ScheduleSave` path that this call site bypasses.
- **Suggested fix:** use `ScheduleSave()` (or save on `OnCommit` only) in the scrub path.

#### m5 — `_failures` counter never resets on success; `NotifyMediaOpened` is dead wiring

- **Severity:** minor · **Confidence:** high (dead wiring is a fact; impact bounded)
- **Location:** `PlaybackController.cs:418–435` (`NotifyMediaOpened` — doc says "Called by the app layer when the output reports the track ready (STATE_READY)"); grep-verified: **zero call sites** in `src/`. `OnTrackFailed` (`:408–416`) resets only when `_failures >= Tracks.Count`.
- **Description.** Failures accumulate across the whole session; the counter is only cleared when it reaches the playlist length (which then also stops playback instead of skipping). After enough bad files in one session, the skip loop degenerates into a hard stop. The intended reset-on-success hook exists but was never wired.
- **Suggested fix:** call `NotifyMediaOpened` from `WasapiOutput.Open`'s success path (or reset `_failures` on the first successful `TrackAdvanced`/`Playing` state), and wire the duration pickup the method already implements.

#### m6 — M3U relative entries resolve against the process CWD, not the playlist's directory

- **Severity:** minor · **Confidence:** high
- **Location:** `MediaLibrary.cs` `ImportM3u` → `NormalizePath(loc)` → `File.Exists(candidate)`; relative entries like `song.mp3` are tested against the app's working directory. The `PathIndex` suffix-match fallback only rescues entries whose file name exists inside a user-known folder.
- **Description.** Many external tools write relative-path M3Us. Such entries silently fail to resolve (counted as `unresolved`) unless a same-named file happens to be in a known folder.
- **Suggested fix:** resolve relative entries against `Path.GetDirectoryName(m3uPath)` before falling back to `PathIndex`.

#### m8 — `MediaLibrary.Walk` follows symlinks/junctions (reparse points)

- **Severity:** minor · **Confidence:** high
- **Location:** `MediaLibrary.cs` `Walk` — `Directory.EnumerateDirectories` includes reparse points; no `FileAttributes.ReparsePoint` check.
- **Description.** A cyclic junction (or a link back into the scanned tree) is followed up to `MaxDepth = 32`; each cycle level multiplies the directory count, producing combinatorial blow-up and duplicate tracks. Bounded by depth, but a pathological folder tree can make a scan take minutes.
- **Suggested fix:** skip directories whose `FileAttributes` include `ReparsePoint`.

#### m9 — No-audio-device path walks the entire playlist with one error message per track

- **Severity:** minor · **Confidence:** high
- **Location:** `MainWindow.cs:42–49` (WasapiOutput ctor failure → `NullOutput`); `NullOutput.cs` (`Open` raises `TrackFailed` synchronously, events otherwise never raised, `State` permanently `Idle`); `PlaybackController.cs:408–416`.
- **Description.** With no audio device, every `Play` → `Open` → `TrackFailed` → `Next(auto)` → `Play` … walks the whole playlist at dispatcher speed, flashing `MsgCannotPlay` per track, until `_failures == Tracks.Count` stops it. The user also gets no startup indication that the device is missing (only a Diag line).
- **Suggested fix:** detect the NullOutput fallback at startup and show one clear "no audio device" message; alternatively make `NullOutput.Open` a no-op (it can never play) and surface the condition once.

#### m10 — Frame loop keeps rendering while the window is minimised

- **Severity:** minor · **Confidence:** high
- **Location:** `VisualizerPanel.cs` `Tick` (16 ms `DispatcherTimer`) — no visibility/WindowState gate; `UpdateLoop` stops only on `!playing && analyzer.Silent`.
- **Description.** Minimised + playing + GPU mode → analyzer update + D3D11 render + `WaitForIdle` readback + blit continue at ~40 fps into an invisible surface (wasted GPU/power; on a laptop, measurable battery cost). CPU modes: analyzer only (composition is skipped when minimised). Related: there is no minimise-to-tray behaviour (tray "Restore" is effectively vestigial; window close exits the app), so this is the only hide state.
- **Suggested fix:** gate `Tick` on `IsVisible`/window state (pause the timer, resume on restore).

#### m11 — First MilkDrop activation blocks the UI thread ~0.5 s before latching to Iris

- **Severity:** minor · **Confidence:** high (cost documented in code; latch itself is a known item)
- **Location:** `MilkDropVisual.cs` `Initialize` → `MilkDropEngine.RunPreInitOnce` (engine-side comment: "blocking: ~0.5 s once per process on the calling (host activation) thread"); latch path `VisualizerPanel.cs` (`ReadPixelsBgra` throws → mode 4 latched to Iris on this GPU).
- **Description.** On this machine the FB0 defect makes mode 4 latch to Iris anyway, so the ~0.5 s pre-init stall is pure loss per process — paid on the first switch to mode 4, on the UI thread.
- **Suggested fix:** run the pre-init on a background thread (or skip it when the surface probe already predicts failure). Distinct from the documented FB0 defect itself (out of scope); this is the activation-cost side of it.

### 4.4 Polish

#### p1 — `Play()`'s try/catch around `_output.Open` is unreachable
`PlaybackController.cs:200–209`: `WasapiOutput.Open` swallows all exceptions internally and signals via `TrackFailed` (WasapiOutput.cs:136–142), so the catch (Stop + Clear + error message) is dead code. Harmless, but it misleads readers about the error contract. *(This dead path also means the `_output.Stop(); _output.Clear()` pair at :207–208 never runs — relevant to m1's call-site list.)*

#### p2 — `M0SpectrumControl` is dead code
160 lines, zero references in production (grep-verified). An M0 platform-probe control that writes `%LOCALAPPDATA%\RetroAmp\m0-frame-times.log` every 60 frames and creates the app-data directory in its constructor. Remove it or move it behind an explicit probe flag.

#### p3 — `RetroButton.AnimateGlow` is a dead private method
Grep-verified: no call sites. Remove.

#### p4 — Stale doc comment in `PlaylistStore.Settings`
Says "Windows build has no MilkDrop/projectM (native dependency), so modes are 0 = spectrum, 1 = oscilloscope, 2 = iris" — MilkDrop exists (mode 4) and the registry has 9 modes. Docs-in-code lag; correct the comment.

#### p5 — `WasapiOutput` constructor failure path leaks enumerator/device
If mix-format retrieval, chain construction, or player build throws after `_enumerator`/`_device` are acquired (WasapiOutput.cs:45–65), neither is disposed. One-shot per process (MainWindow falls back to NullOutput), so impact is negligible — but the ctor should dispose what it acquired on failure.

#### p6 — `MilkDropEngine.AllocateBuffers` publishes size fields before the buffer swap
`_frontW/_frontH` are set on the render thread outside `_publishGate`, then `_front` is swapped inside it. The UI side can observe new sizes with the old buffer for one tick → one stale/garbage frame during resize. Guarded against OOB (`_front.Length < n * 4` check); cosmetic only. Publish both under the same lock.

#### p7 — `CrystalNexusVisual` allocates per frame while the WP G trio does not
`CrystalNexusVisual.cs` uses the allocating `CrystalNexusAudio.DownsampleBands` overload (new `float[16]` per frame ≈ 64 B); LiquidChromium/EventHorizon/InfiniteArchitecture use the zero-alloc `VisSpectrum.DownsampleBands` span overload. Negligible GC, but the inconsistency invites drift; the zero-alloc overload exists precisely for the render hot path.

#### p8 — `MediaKeysInterceptor` consumes every `WM_APPCOMMAND`
The subclassed WndProc returns TRUE for all app commands, including ones it does not handle (e.g. browser forward/back OEM keys). Chaining unhandled commands to the original proc would be more polite; current behaviour is benign on typical keyboards.

#### p9 — `MilkDropEngine.Shutdown` abandon-then-restart edge (see H3)
Shutdown joins the render thread for 2 s, then "abandons" it (documented). A subsequent `Start()` on the same instance clears `_thread` and could in theory run two render threads if the abandoned thread is stuck in a blocking GL call. Requires a stuck GL call + mode-switch-back; very low probability, but the instance has no guard against double-run.

#### p10 — `M3u.Write` does not escape newlines in `Location`
Titles are escaped (`Replace('\n', ' ')`), locations are written raw. Newline characters are legal in NTFS file names; a pathological location would corrupt the playlist line. Escape (or reject) control characters in locations.

#### p11 — TagReader MP4 `covr` art is not capped by `MaxArtBytes`
The ID3 and FLAC paths cap art at 20 MB; the MP4 `covr` payload can reach `MaxMetadataBytes` (40 MB) → a one-shot 40 MB `byte[]` decoded on the UI thread at track change. Cap `covr` like the other paths.

#### p12 — The four GPU-original visual wrappers duplicate ~90 % of their code
`Initialize`/`ReadPixelsBgra`/`DisposeSurface`/`CopyTo`/uniform plumbing are near-identical across CrystalNexus/LiquidChromium/EventHorizon/InfiniteArchitecture. A shared base class would reduce drift for future Originals. **Caveat:** the docs state Crystal Nexus is deliberately kept byte-identical (validated path) — do not refactor it; the proposal is for the WP G trio and any new Originals.

#### p13 — Fire-and-forget `Task.Run` in `AddPaths`/`AddFolder`
`PlaybackController.cs:440–467`: `_ = Task.Run(...)` with no continuation observation. The callees are internally defensive (ResolveFiles/ScanTree catch per-item; AppendAndMaybePlay → Play → Open catches), so the risk is low — but an unexpected throw would be silently unobserved. A `try/catch` + Diag inside the task would close the gap.

#### p14 — `PlaylistStore` crash-consistency and exception-scope gaps
`AtomicWrite` does not `FlushToDisk` before the rename (the Android `AtomicFile` equivalence claim is about atomicity, not power-loss durability — a crash between write and flush can leave a truncated settings file, which `LoadState` then discards as corrupt: graceful, but the playlist is lost). `SaveSettings`/`SavePlaylist` catch only `IOException`; `UnauthorizedAccessException` propagates (could crash the exit path under a locked-down profile).

#### p15 — `Diag` log hygiene
Unbounded growth (no rotation/size cap) and timestamps without a date (`HH:mm:ss.fff`) — ambiguous across days. Low volume, so growth is slow; still, a size cap or date in the stamp would help long-term forensics.

#### p16 — `PlaylistView.DrawRows` allocates per row per frame
`queueById.ToList()` is re-materialised for every visible row on every redraw. Negligible at current queue sizes; hoisting the list above the loop is free.

#### p17 — `IAudioOutput` UI-thread contract is violated by the background add paths
The interface doc says "all members UI-thread except events", but `AddPaths`/`AddFolder` → `AppendAndMaybePlay` → `Play` → `Open` runs on a thread-pool thread (`PlaybackController.cs:440–467`). Empirically fine (NAudio tolerates it; tests and the owner-verified DnD flow pass), but it is a latent risk if NAudio's thread-safety assumptions ever change. Either honour the contract (marshal `Open` to the UI thread) or document the exception.

#### p18 — MilkDrop PCM feed uses the oldest frames of the tap window
`MilkDropEngine` RunLoop audio feed: `_tap.Read(left, right, true)` fills the full 2048-frame window, but only the first `want` frames (~735 @ 44.1 kHz / 60 Hz) are fed to projectM — i.e. projectM receives audio ~30 ms *behind* the heard position (the window ends at the heard position; the feed takes its oldest slice). The comment "array is sized to `want`: Read fills up to Length" is misleading (the arrays are 2048). Dead path on this machine (mode 4 latches to Iris), but real on a compatible driver. Feed the last `want` frames, or pass `count = want`.

#### p19 — `ResolveFiles` adds audio paths without an existence check
`MediaLibrary.ResolveFiles`: the directory branch checks `Directory.Exists`, but the audio-file branch (`AudioFormats.IsAudio`) adds the path unconditionally. All current callers pre-filter (cmdline/DnD/text-drop all check `File.Exists`), so this is a defensive-layer gap, not a live bug — a phantom entry would show until restart (LoadState drops missing files) and fail-on-play with a skip.

### 4.5 Cross-cutting observations (no individual finding)

- **Benign races.** Several cross-thread reads/writes of non-volatile fields (`_state` snapshot in `PredictNextTrack`, `CurrentPresetName`, `_frontW/_frontH` ordering) are reference-atomic on ARM64 and guarded or cosmetic in effect. They are noted only where they produced a finding (p6); no action recommended beyond p6.
- **Error-handling posture.** The codebase is consistently defensive: per-item catches in library scans, best-effort metadata, bounded tag parsing, fault-latched visualizations. The main structural weakness is the natural-end path (M1) — the one place where a swallowed failure (predictor) combines with a dead guard (controller) to produce a silent stop.
- **Thread discipline.** UI-thread methods vs background tasks are mostly clean (Post marshalling, `_storeGate`, `_stateGate`). The exceptions are m4 (synchronous save during scrub) and p17 (background `Open`).
- **Resource lifetimes.** App-lifetime objects (registry, GpuBackend, engines) are intentionally never disposed (documented). Per-track MF readers are disposed via `ClearTrack`/promotion/seek paths — verified, no leak found beyond p5/p11.
- **Security/privacy (LOCAL_ONLY).** No network surfaces, no credentials, no telemetry. `Diag` logs file paths/titles/volume to `%LOCALAPPDATA%` — acceptable for a local-only app; see p15 for retention hygiene.

### 4.6 Hypotheses (explicitly unverified)

- **H1** *(component of m1)*: NAudio 3.3.0 `WasapiPlayer.Stop()` on an already-stopped player does **not** re-fire `PlaybackStopped`. The package ships IL only and the XML docs are truncated; this could not be confirmed locally. If it does re-fire, m1's staleness cannot occur. **Confidence:** medium.
- **H2**: `FloatChannelAdapter` (`TrackChain.cs:477–517`) uses a fixed `float[4096]` (16 KB) scratch; `srcFrames = buffer.Length / (4 * _srcChannels)` makes the consumed slice equal to the full request, so a `Read` request larger than 16 KB would throw `ArgumentOutOfRangeException` (→ `PlaybackStopped` with exception → TrackFailed → skip). Reachable only when source and output channel counts differ (mono↔stereo mismatch). Whether NAudio's event-sync client ever requests >16 KB buffers is unverifiable locally (no documented buffer size; IL only). **Confidence:** low–medium. Defensive fix: size the scratch from the request or loop in chunks.
- **H3** *(component of p9)*: a GL call stuck past the 2 s join timeout leaves the render thread alive; a subsequent `Start()` on the same instance could double-run. Requires a stuck GL call + mode-switch-back. **Confidence:** low.

---

## 5. Improvement proposals

Each: **what / why / effort / touches the approved look?** (default: no).

| # | Proposal | Why (owner value / risk reduction) | Effort | Look |
|---|---|---|---|---|
| P1 | **Fix M1** (natural-end advance) + regression tests for bad-file skip, unknown duration, single-track repeat | Core transport reliability: skip, repeat, continuous playback. Directly serves the owner's "tighter beat sync" / seamless-playback goals | S | No |
| P2 | **De-lock the predictor open** (m2): open outside `_lock`, publish under it | Removes UI stalls at track boundaries; feeds the WP K performance campaign | M | No |
| P3 | **Default-endpoint device selection** (m3) | Correctness on multi-output machines | S | No |
| P4 | **Debounce settings save on volume scrub** (m4) | Removes per-move disk I/O on the UI thread | S | No |
| P5 | **Wire `NotifyMediaOpened`** (m5) | Restores the intended failure-counter reset + duration pickup; the method already exists | S | No |
| P6 | **M3U relative-path resolution** (m6) | Compatibility with externally-created playlists | S | No |
| P7 | **Minimise gate for the frame loop** (m10) | GPU/power hygiene | S | No |
| P8 | **Shared GPU-visual base class** for future Originals (p12; leave Crystal Nexus as-is) | Lower drift cost as the owner expands visualisations (standing goal, 27.12) | M | No |
| P9 | **Dead-code cleanup** (p1, p2, p3) + stale comment fixes (p4, p18 comment) | Maintainability; removes a misleading error contract and a dead probe control | S | No |
| P10 | **Diag hygiene** (p15): size cap or rotation + date in timestamps | Long-term forensics | S | No |

**Known open items referenced, not re-proposed:** shader disk cache + ReadyToRun (PERF_SYNC §7 follow-ups), WP H (Retro Classics), WP I (Visualization Studio), WP K (performance campaign). M1's fix would naturally precede or fold into WP K.

### 5.a What the audit did NOT cover

- **Runtime behaviour.** Static analysis only, per the brief — no app launch, no audio, no live-device verification. Findings are code-trace conclusions; M1 in particular was verified by trace + existing-test evidence, not by live reproduction.
- **HLSL pixel-level correctness.** Shader files got structural review (cbuffer/uniform-layout cross-check, constant-bound loops, no textures/discard/clip). Visual correctness is the probe's domain and was accepted at WP F/G.
- **Library internals.** NAudio 3.3.0, Veldrid 4.9.0, Avalonia 12.2.1 behaviour is taken from docs/XML/observed contracts; internals (e.g. H1, H2) are hypotheses, not findings.
- **Android reference diff.** `C:\dev\RetroAmp` was not re-diffed this round; Android-faithfulness is assumed from the house docs.
- **The 177 Core tests** were not individually read (suite green); test-quality observations are limited to the three Audio test files.
- **`TransportGlyph` vector paths** (cosmetic drawing body) and the **prebuilt native libs** (libprojectM/GLEW) — out of reach / out of scope.

### 5.b Top-3 risks if nothing is fixed

1. **M1 — silent playback stop at the first unplayable file** (or unknown-duration track, or single-track repeat). With a ~336-file library this is a matter of time, not if; it erodes trust in the most basic transport behaviour.
2. **m2 + m4 — UI-thread latency at track boundaries and during volume drags.** Bounded and graceful, but it lands exactly where the owner perceives lag, and it compounds with the already-reported "somewhat laggy" feel.
3. **m10 + m11 — wasted GPU/power while minimised, plus a 0.5 s dead stall on first MilkDrop switch.** Individually small; together they are pure cost with zero user benefit on this machine.

### 5.c Quick wins (≤ half-day each)

P1 (fix + tests), P3 (device selection), P4 (debounced save), P5 (wire NotifyMediaOpened), P6 (M3U relative paths), P7 (minimise gate), P9 (dead-code cleanup), P10 (Diag hygiene). All are local, low-risk, and touch no approved visuals.

---

## 6. Known/documented items — cross-reference (context only, NOT re-reported as findings)

| Item | Where documented | Status |
|---|---|---|
| MilkDrop WGL FB0 surface defect (mode 4 latches to Iris on this GPU) | SESSION_STATE / engine triage comments | Out of scope per brief |
| 205 ms device latency constant; re-measure on device change | PERF_SYNC §, WasapiOutput.cs:15–24 | Characterised |
| Liquid Chromium HLSL compile 2.1–2.3 s; GPU init blocks UI 1.1–1.8 s post-show | PERF_SYNC §7 | Characterised; shader disk cache is an open follow-up |
| Cold-start floor ~3.7 s / warm ~0.85 s | PERF_SYNC | Measured floor documented |
| GPU-mode ~8 ms non-handler period gap; rare 130–230 ms environmental spikes | PERF_SYNC §6–§7 | Characterised; WP K open |
| Android-faithful analyzer ballistics / AGC 8× cap | PROGRESS (M1 known problem) | Accepted |
| Missing playlist files dropped on load (Windows vs SAF URIs) | PROGRESS | Accepted |
| Device change during playback unhandled | M2 scope note | Accepted |
| DnD `DataTransfer.TryGetFiles()` unwrap | Fixed + accepted (t_a84feb49) | Do not repeat |
| Heritage (MilkDrop/projectM) development parked | SESSION_STATE (owner decision 2026-12-26) | Parked |
| FLAC/Opus decode deferred | Owner decision 4 | Deferred |
| SMTC probe never run | PROGRESS | Open |

Note: m11 (MilkDrop pre-init stall) and p18 (MilkDrop feed window) are *adjacent* to the FB0 item but are distinct observations (activation cost; feed-timing bug on a compatible driver), reported as such.

---

## 7. Open questions for the owner

1. **M1 follow-up priority.** The fix touches the gapless state machine — the most safety-critical audio code. Should it be its own approved WP (with the three regression tests), or folded into WP K?
2. **Device selection (m3).** Default endpoint vs current enumeration-first — any preference for how a multi-output setup should behave?
3. **M3U relative paths (m6).** Worth adding for compatibility with externally-created playlists?
4. **Minimise gate (m10).** Desired, or is continuous rendering while minimised intentional (e.g. for keep-alive)?
5. **Diag retention (p15).** Keep unbounded, or add a size cap/rotation?

---

## 8. Repository state at hand-back

- Branch `master`, report committed as a docs-only commit (see commit message); `git diff <baseline>..HEAD -- src tests` is empty.
- Working tree: clean except untracked `LICENSE` + `README.md` (preserved untouched, per brief).
- Build 0W/0E, tests 189/189 re-verified after the audit (nothing changed).
- No app launched, no audio played, no `%LOCALAPPDATA%\RetroAmp` access. Scratch artifacts (NAudio XML parse helper) live under the worker profile cache, outside the repo.