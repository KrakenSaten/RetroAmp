# RetroAmp Windows — Audit Fix Round (implements `CODE_AUDIT.md`)

**Task:** `t_6a0093b4` · **Implementer:** Master of Code (@developer) · **Date:** 2026-12-28 13:42 (Europe/Oslo)
**Owner order:** «Rette feil» (fix the errors) — 2026-12-28, dispatched via The Director.
**Audit implemented:** `docs/CODE_AUDIT.md` (written against `34d00ee`; this round starts from `dee45d1`).
**Mode:** LOCAL_ONLY, static + automated tests only. No app launch, no audio playback, no `%LOCALAPPDATA%\RetroAmp` access, no remote operations. All commits local on `master`.

---

## 1. Summary

| Metric | Value |
|---|---|
| Findings in the audit | 30 (1 major + 10 minor + 19 polish; there is no `m7`) |
| **Fixed** | **22** |
| **Deferred** (left in code, reason recorded) | **8** |
| New tests | 5 (3 M1 regression + 1 m5 wiring + 1 m6 resolution) |
| Commits | 7 (local, `master`) |
| Build | **0 W / 0 E** |
| Tests | **194/194** (Core 182 + Audio 12), 0 failed, 0 skipped |

Baseline was 189/189 (Core 177 + Audio 12); +5 new tests → 194.

---

## 2. Fixed findings (22)

| ID | Sev | What changed | File(s) | Test |
|---|---|---|---|---|
| **M1** | major | Reworked the WasapiOutput natural-end state machine: replaced the `_expectStop`/`_hasItem` ordering with a `_hasItem`/`_ended` latch so `State` reports `Ended` at natural end — the engine's `State == Ended` guard → `Next(auto)` now fires (advance / skip / loop). A deliberate Stop/Clear clears the item *before* stopping the player (recognised as deliberate); a natural end latches `_ended` *before* raising `TrackEnded`. TrackChain now raises `PredictionFailed` when the predicted next track cannot be opened (previously swallowed), surfaced by WasapiOutput, so an unplayable mid-playlist file skips at the natural-end boundary. | `WasapiOutput.cs`, `TrackChain.cs` | 3 regression (a/b/c) |
| m1 | minor | The stale one-shot `_expectStop` is gone — replaced by the `_hasItem`/`_ended` state machine, cleared on `Open`/`Resume`, so it can no longer swallow the next natural track end. | `WasapiOutput.cs` | (covered by M1 tests) |
| m2 | minor | `TrackChain.Read` now opens the predicted next track **outside** `_lock` (predict under lock → open outside → publish under lock only if the prediction is still valid). The render thread no longer holds the lock across file I/O while the UI polls `PositionMs` at ~30 Hz during the gapless handoff. | `TrackChain.cs` | — |
| m3 | minor | Output device selection changed from `devices[0]` to `GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)` with an enumeration fallback; stale comment corrected. | `WasapiOutput.cs` | — |
| m4 | minor | `SetVolume` gained a `persist` flag; the volume-slider **scrub** path uses `persist: false` (no synchronous `settings.json` write per pointer move), while commit + wheel/keyboard persist. `Dispose`→`SaveNow` flushes the final volume. | `PlaybackController.cs`, `DeckView.cs` | — |
| m5 | minor | Added a `MediaOpened` event to `IAudioOutput`; `WasapiOutput.Open` raises it on success; the engine subscribes → `NotifyMediaOpened`, which resets `_failures` and picks up the reported duration (was dead wiring with zero call sites). | `PlaybackController.cs`, `WasapiOutput.cs`, `NullOutput.cs` | m5 duration-pickup test |
| m6 | minor | `ImportM3u` resolves relative entries against the playlist's own directory before the `PathIndex` suffix-match fallback. | `MediaLibrary.cs` | m6 test |
| m8 | minor | `MediaLibrary.Walk` skips reparse points (symlinks/junctions) — a cyclic junction no longer multiplies the directory count / duplicates tracks. | `MediaLibrary.cs` | — |
| m9 | minor | `NullOutput.Open` is now a **no-op** (raising `TrackFailed` per attempt walked the whole playlist flashing one error per track). `MainWindow` surfaces the missing-device condition **once** at startup via a new `Strings.MsgNoAudioDevice`. | `NullOutput.cs`, `MainWindow.cs`, `Strings.cs` | — |
| m10 | minor | `VisualizerPanel.Tick` idles while the window is minimised (analysis, GPU render and blit skipped; resumes on restore) instead of rendering ~40 fps into an invisible surface. The test seam has no top-level, so the gate never applies there. | `VisualizerPanel.cs` | — |
| p1 | polish | Corrected the error contract (doc): `IAudioOutput.Open` signals failure via `TrackFailed` and does not throw; `Play`'s catch is annotated as a defensive backstop. The catch is **kept** — `OpenFailureShowsErrorAndStops` exercises it via `ThrowOnOpen` (it is unreachable for the real `WasapiOutput`, which swallows internally). | `PlaybackController.cs` | — |
| p2 | polish | Removed `M0SpectrumControl` (160 lines, zero production references; an M0 platform-probe control that wrote an app-data log every 60 frames). | `M0SpectrumControl.cs` (deleted) | — |
| p3 | polish | Removed the dead private `RetroButton.AnimateGlow` (`EnsureAnimator` is still used by the press/release paths). | `RetroButton.cs` | — |
| p4 | polish | Corrected the stale `PlaylistStore.Settings` comment (claimed "no MilkDrop, modes 0/1/2"; the registry has 9 modes). It now points at `Strings.VisModes` + the append-last persistence rule. | `PlaylistStore.cs` | — |
| p5 | polish | The `WasapiOutput` constructor disposes the acquired enumerator/device if a later step throws. | `WasapiOutput.cs` | — |
| p6 | polish | `MilkDropEngine.AllocateBuffers` publishes `_frontW`/`_frontH` under `_publishGate` together with `_front`, so the UI side can never observe a new size paired with the old buffer (one stale frame during resize). | `MilkDropEngine.cs` | — |
| p10 | polish | `M3u.Write` sanitises `Location` (C0 control chars → spaces), so a newline/control character in a path can no longer corrupt a playlist line. | `M3u.cs` | — |
| p11 | polish | TagReader caps MP4 `covr` artwork by `MaxArtBytes` (20 MB) like the ID3/FLAC paths — a `covr` payload could previously reach 40 MB and be decoded as a one-shot `byte[]` on the UI thread. | `TagReader.cs` | — |
| p14 | polish | `PlaylistStore.AtomicWrite` flushes to disk before the rename (crash-consistent); `SavePlaylist`/`SaveSettings` catches widened to include `UnauthorizedAccessException` (a locked-down profile cannot crash the exit path). | `PlaylistStore.cs` | — |
| p16 | polish | Hoisted `queueById.ToList()` out the `PlaylistView.DrawRows` row loop (materialise once per frame, not per row). | `PlaylistView.cs` | — |
| p17 | polish | Documented the `IAudioOutput` UI-thread contract exception: `AddPaths`/`AddFolder` trigger `Open` on a thread-pool thread (empirically safe; marshal to the UI thread if NAudio's thread-safety assumptions ever change). | `PlaybackController.cs` | — |
| p19 | polish | `ResolveFiles` audio branch adds an existence check (defensive layer; all current callers pre-filter with `File.Exists`). | `MediaLibrary.cs` | — |

---

## 3. Deferred findings (8) — left in code, with reason

| ID | Sev | Reason deferred |
|---|---|---|
| m11 | minor | MilkDrop pre-init ~0.5 s UI stall. MilkDrop/projectM is **parked** (owner decision 2026-12-26) and mode 4 latches to Iris on this GPU, so the stall is pure loss only on first switch to a dead mode. Revisit if MilkDrop is revived. |
| p7 | polish | Crystal Nexus per-frame allocation. Deliberately kept **byte-identical** (validated Android-faithful path); do not refactor. |
| p8 | polish | MediaKeysInterceptor consumes every `WM_APPCOMMAND`. Benign on typical keyboards; chaining unhandled commands is **not a zero-risk change** (could affect the owner-verified media-key flow) and is a politeness improvement, not a clear defect. *Not on the brief's explicit defer list — deferred per the judgement rule; owner may override.* |
| p9 | polish | MilkDropEngine.Shutdown abandon-then-restart edge. MilkDrop is parked; requires a stuck GL call + mode-switch-back (very low probability). Revisit if MilkDrop is revived. |
| p12 | polish | Shared GPU-visual base class. A refactor **proposal** (M effort), not an error fix; separate WP decision. Crystal Nexus stays byte-identical regardless. |
| p13 | polish | Fire-and-forget `Task.Run` hardening. Low value this round (callees are internally defensive); revisit if the paths are touched. |
| p15 | polish | Diag retention. An **owner preference** (audit §7 Q5); left unbounded for now. |
| p18 | polish | MilkDrop PCM feed uses the oldest frames of the tap window. MilkDrop is parked; dead path on this machine (mode 4 latches to Iris). Real on a compatible driver; revisit if MilkDrop is revived. |

---

## 4. Tests added (5)

| Test | Finding | File |
|---|---|---|
| `UnplayableTrackMidPlaylistSkipsToNextPlayable` | M1 (scenario a) | `PlaybackControllerTest.cs` |
| `NaturalEndAutoAdvancesToNextTrack` | M1 (scenario b, unknown duration) | `PlaybackControllerTest.cs` |
| `SingleTrackWithRepeatLoopsInsteadOfStopping` | M1 (scenario c, repeat loop) | `PlaybackControllerTest.cs` |
| `MediaOpenedPicksUpDurationReportedByTheOutput` | m5 | `PlaybackControllerTest.cs` |
| `ImportM3uResolvesRelativeEntriesAgainstPlaylistDirectory` | m6 | `MediaLibraryTest.cs` |

The 3 M1 tests are **engine-level** (FakeOutput, no real audio): they pin the engine-side contract M1 restored — when the output reports a natural end (`State == Ended` + `TrackEnded`), playback advances / skips / loops instead of parking in `Stopped`. The WasapiOutput `_ended` latch that makes `State` report `Ended` is device-level code; a device-level natural-end test would require audio playback (out of scope per the brief), so it is covered by the existing PipelineTest gapless tests + build + code inspection.

---

## 5. Verification

- **Build:** `dotnet build RetroAmp.sln -c Debug` → **0 Warning(s), 0 Error(s)**.
- **Tests:** `dotnet test RetroAmp.sln` → **194/194 passed** (RetroAmp.Core.Tests 182, RetroAmp.Audio.Tests 12), **0 failed, 0 skipped**.
- **Owner state:** no app launched, no audio played, `%LOCALAPPDATA%\RetroAmp` not touched. `LICENSE` + `README.md` preserved untracked.
- **No remote operations:** all 7 commits local on `master`.

### Perf/sync regression reasoning (acceptance criterion 4)

The `retroamp-perf` loopback harness is **not present** in the worker profile cache, so no live spot-check was run; the reasoning is documented instead, per the brief:

- **M1** changes event/ordering logic at track end (WasapiOutput `State`/`TrackEnded`) and the predictor's open-failure path (TrackChain `PredictionFailed`). It does **not** touch the hot PCM read path (`TrackChain.Read` buffer fill), the 205 ms `OutputLatencyCompensationUs` constant, the PcmTap anchor pairing (`OutputLatencyUs`), or the frame-loop timing.
- **m2** narrows the lock scope around the gapless predictor's *open*; the hot read path and the 205 ms constant are unchanged. It removes a UI-thread stall at track boundaries — it does not affect audio→vis sync.
- **m4 / m5 / m9 / m10 / p*** are UI, library or store changes outside the audio hot path.
- The existing gapless/seek/pipeline tests (Audio.Tests, 12) and the perf round's PcmTap sync tests remain green and unchanged.

---

## 6. Commits (local, `master`)

```
dad54f9 test(core): m6 M3U relative-entry resolution against playlist directory
12d6204 test(playback): M1 natural-end regression tests (skip/advance/repeat-loop)
7343861 chore: dead code + polish; p2/p3/p6/p11/p16/p17
0763ba8 fix(ui): m9 no-audio-device condition + m10 minimise gate
8baa1db fix(engine): volume-scrub persistence + media-opened wiring + error contract; m4/m5/p1
c4a1c55 fix(core): library scan + playlist/store hygiene; m6/m8/p19/p10/p4/p14
404109a fix(audio): M1 natural-end advance + predictor-failure signal; m1/m2/m3/p5
```

Baseline: `dee45d1 docs(audit): full codebase audit`. No push / PR / merge / fetch / rebase.

---

## 7. Repository state at hand-back

- Branch `master`, 7 local commits ahead of the baseline `dee45d1`.
- `git status -s`: clean except untracked `LICENSE` + `README.md` (preserved untouched, per brief).
- Build 0W/0E; tests 194/194 re-verified after the final commit.
- No app launched, no audio played, no `%LOCALAPPDATA%\RetroAmp` access.

---

## 8. Notes / deviations

- **p8** was not on the brief's explicit in-scope or defer list. Deferred per the judgement rule (benign, not a clear defect, chaining is not zero-risk). Flagged so the owner can override.
- **p1** — chose "correct the error contract" (document) over "remove the catch": the catch is unreachable for the real `WasapiOutput` (which swallows internally and signals via `TrackFailed`) but is exercised by `OpenFailureShowsErrorAndStops` (`FakeOutput.ThrowOnOpen`). Removing it would break that test, so the contract is documented and the catch annotated as a defensive backstop.
- **m9** — implemented the audit's option 2 (`NullOutput.Open` no-op + surface the condition once at startup).
- **Audit §7 open questions** resolved with the clear correct default per the brief, each overridable by the owner: m3 → default render endpoint; m6 → resolve relative M3U paths; m10 → gate the frame loop on minimise. p15 (Diag retention) deferred as an owner preference. M1 follow-up priority (Q1): M1 is fixed + regression-tested this round; folding it into WP K is a separate decision.
- The M1 fix and m2 touch the gapless state machine and the render-thread lock (the most safety-critical code); changes were kept surgical, preserving gapless promotion, seek, pause/resume and the `RETROAMP_PERF=1` instrumentation behaviour-identity.