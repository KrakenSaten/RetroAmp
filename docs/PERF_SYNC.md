# PERF_SYNC — RetroAmp Windows: Performance + Sync Round (completion record)

**Task:** Kanban `t_b0d71d2d` — perf/sync round (visualization lag, slow startup, laggy UI).
**Baseline:** `master` @ `1efc584` (WP G completion record) — verified at task start.
**Round commits:** `777d0cc` (M0 instrumentation), `03a285b` (M1 sync fix), plus the M2/M4 commit carrying this record.
**Date:** 2026-12-28, Europe/Oslo. **Author:** Master of Code (@developer), per the Director's brief v1.0.
**Related:** WP K (performance campaign) in `docs/M3_EXECUTION.md` — this round is a scoped performance/sync sub-round serving the owner-reported symptom cluster; WP K itself remains open.

## 1. Owner-reported symptoms → outcome

| Symptom | Root cause (measured) | Outcome |
|---|---|---|
| 1. Visualization lags behind the music | The analysis window ended at the **handoff** side of the output pipeline: the heard-position estimate ran ~205 ms ahead of the true heard position, so beats were detected ~183 ms **before** the onset was heard (the system led; see §5 on perception) | **Fixed (M1):** the window now ends at the true heard position; beat detected 18 ms after heard; \|median\| ≤ 50 ms target met; no drift |
| 2. The app is slow to open | (a) Cold-start floor: self-contained host bootstrap + Avalonia/ANGLE cold init (~3.7 s to window cold, ~0.85 s warm); (b) after window show, GPU visual init blocks the UI thread 1.1–1.8 s (Liquid Chromium HLSL compile 2.1–2.3 s) — visualizer dead and UI frozen | **Measured floor documented (M3)** with per-stage evidence; follow-up recommendations (shader disk cache; ReadyToRun) — owner decision. Window-opened itself unchanged (~0.6–0.85 s warm) |
| 3. The app feels laggy | UI-thread saturation hypothesis **rejected by measurement**: handler p95 ≤ 4.2 ms (4× headroom inside the 16.7 ms budget), overruns 0–0.1%, timer on schedule. GPU-mode period p50 ≈ 25 ms (40 fps) with a ~8 ms non-handler gap that is not bitmap-size dependent; rare 130–230 ms period spikes are non-GC, mode-independent, environmental | **Characterized (M2), no frame-loop changes** (measurement does not justify the contract risk); evidence and follow-up candidates documented |

## 2. M0 — measurement infrastructure (commit `777d0cc`)

- `PerfProbe` (`src/RetroAmp.App/Ui/PerfProbe.cs`), gated by `RETROAMP_PERF=1`: UI-thread tick-period percentiles (p50/p95/max), per-stage cost (analyzer, GPU render, readback+blit copy, CPU draw, panel render), per-tick handler total, overrun counter, and spike attribution (`PERFSPIKE`: GC generation counts + working set when the period exceeds 100 ms).
- Handoff timeline (`PERFSYNC` / `PERFBEAT`): the output thread logs every PCM block handoff (wall time, presentation position, block size); each detected beat logs a recent-handoff snapshot, so the audio→visualization offset is reconstructable offline.
- `Diag.Stage` startup markers (always on; a few log lines): main-entry, framework-initialized, mainwindow-ctor-start, services-ready, window-opened, frame-loop-started, first-visual-ready, first-panel-render, first-frame-tick.
- `PERFLAT` / `PERFDEVICE` (WasapiOutput): player latency properties + device mix format.
- When disabled, the cost at every call site is a single bool read. No behavior change.
- Test harness (worker scratch, not in the repo): `gen_calib.py` (92 s calibration WAV — 7-tone bass bursts 45–135 Hz at 120 BPM, 120 ms on, 44.1 kHz 16-bit stereo + manifest), `measure.py` (startup/modes/sync runner with owner-profile backup/restore + SHA256 verification), a loopback recorder (`WasapiLoopbackCapture` of the default render device → WAV + wall-clock sidecar), `correlate.py` (joins loopback onsets + app beats + manifest → f, perceived offset, drift), `analyze.py` (log analyser).

## 3. M0 — baseline numbers (before any fix)

### 3.1 Startup (self-contained win-arm64, owner's device)

Warm (n=3): main-entry +67..+100 ms; framework-initialized +320..+335; mainwindow-ctor-start +390..+424; services-ready +492..+521; **window-opened +596..+629 ms**.
Cold first launch: main-entry +1471; window-opened +3658; first-visual-ready +6303.
After window-opened (mode 6, the owner's default): first-visual-ready +2511..+3283 — GPU visual init blocks the UI thread 1.1–1.8 s; the frame loop starts only after init; first-frame-tick +2.6–3.3 s (the visualizer is dead during startup).

Phase probe (`LiquidChromiumVisual.Initialize`, mode 6): device acquire 0–289 ms (the background warm-up covers most of it); **HLSL compile (VS+PS) 2156–2590 ms — dominant**; pipeline creation 14–18 ms.

### 3.2 Frame loop (40 s playback per mode, owner's window size)

| Mode | Name | Period p50 | Period p95 | Period max | Handler avg | Handler p95 | readback_blit avg | Overruns |
|---|---|---|---|---|---|---|---|---|
| 0 | SPEKTRUM | 17.4 | 30.7 | 215\* | 0.15 | 0.46 | — | 0/2040 |
| 1 | OSCILLOSKOP | 17.8 | 30.1 | 234\* | 0.17 | 0.56 | — | 0/1920 |
| 2 | IRIS | 17.3 | 30.7 | 230\* | 0.11 | 0.36 | — | 0/2400 |
| 3 | AURORA | 25.5 | 34.3 | 151 | 1.77 | 3.56 | 1.41 | 2/1920 |
| 4 | MILKDROP→IRIS | 17.3 | 30.9 | 43 | 0.10 | 0.38 | — | 0/2400 |
| 5 | CRYSTAL NEXUS | 25.0 | 34.0 | 129 | 1.80 | 3.74 | 1.47 | 2/2040 |
| 6 | LIQUID CHROMIUM | 25.1 | 34.2 | 152 | 2.03 | 4.08 | 1.66 | 2/2000 |
| 7 | EVENT HORIZON | 25.2 | 34.0 | 166 | 1.94 | 3.95 | 1.58 | 1/2400 |
| 8 | INFINITE ARCHITECTURE | 25.0 | 34.1 | 148 | 1.71 | 3.61 | 1.41 | 1/2400 |

\* single-outlier spike (see §6.3). Mode 4 latches to IRIS (the pre-existing MilkDrop WGL FB0 defect — out of scope). CPU modes: period ≈ timer schedule (17.3 ≈ 16 + overhead); GPU modes carry a ~8 ms non-handler gap (§6.2).

### 3.3 Audio→visualization sync (95 s calibration runs, loopback ground truth)

Method: play the calibration WAV through the real pipeline; record the default render device via `WasapiLoopbackCapture`; detect burst onsets in the recording (known schedule from the manifest); join with the app `PERFBEAT` lines (handoff-side position + wall time) → f = handoff→heard, perceived = heard − beat, drift = regression slope over beats.

| | Mode 2 (IRIS) | Mode 6 (LIQUID CHROMIUM) |
|---|---|---|
| f (handoff→heard) | 201.3 ms | 205.2 ms (p5–p95 204.5–205.8) |
| **Perceived (heard − beat)** | **+179.0 ms (LEADS)** | **+183.1 ms (LEADS)** |
| Drift | steady-state ≈ 0 (first-beat transient −20.1 ms over the run) | +0.04 ms ≈ 0 |
| Beats matched | 183/183 | 179/183 |

**Baseline verdict:** the analysis window ran ~205 ms ahead of the true heard position (device: 200 ms configured + ~5 ms). Beats were detected ~180 ms **before** the onset was heard — the measured system LED the music; there was no monotonic drift.

## 4. M1 — sync fix (commit `03a285b`)

**Root cause:** `PcmTap.Read` computed the heard position as last-handoff position + clamped wall elapsed — the analysis window therefore ended at the **handoff** side of the output pipeline. NAudio does not expose the live device-buffer fill (`LatencyMilliseconds` / `AverageLatency` are static config values), so the true heard position was not reachable from properties; the Android original derived it from ExoPlayer's AudioSink and the Windows port did not reproduce that compensation.

**Fix:**
1. `PcmTap.OutputLatencyUs` (new): subtracted from the heard-position estimate while playing — the window now ends at the true heard position (Android AudioSink parity). The 120 ms clamp still bounds the wall-clock extrapolation; when the compensation exceeds the data available before the anchor, the existing `first < 0` guard degrades gracefully to "no data" (the visualization decays during the short warm-up).
2. `TrackChain`: the tap anchor is now the block's **first** frame, per the `PcmTap.Write` contract (was: block end — a 10 ms mispairing). The handoff probe keeps logging the block-end position for correlator continuity.
3. `WasapiOutput`: `OutputLatencyUs = 205_000` — the measured handoff→heard latency on the owner's device (M0 loopback calibration: median 205.1 ms, p5–p95 204.4–205.7; configured 200 ms + ~5 ms margin).

**Verification (95 s calibration runs, loopback):**

| | Mode 2 | Mode 6 | Final-build check (60 s) |
|---|---|---|---|
| Perceived (heard − beat) | **−18.1 ms** | **−18.3 ms** | **−17.6 ms** |
| Jitter p5–p95 | −31.1..−12.1 | −29.3..−7.3 | −29.6..−9.6 |
| f (unchanged, physical) | 205.4 | 207.8 | 208.7 |
| Drift | −0.4 ms/95 s | +0.2 ms/95 s | −0.8 ms/60 s |
| Matched | 180/183 | 168/178 | 102/117 |

**Acceptance:** |median| = 18 ms ≤ 50 ms target ✓; no monotonic drift ✓; five new `PcmTap` unit tests pin the computation (fake clock + known latency → exact expected window; pre-fix regression; paused behavior; clamp combination; warm-up guard) — suite **189/189** green (177 Core + 12 Audio), build 0W/0E ✓.

The residual −18 ms is beat-detector latency (window fill + threshold + 25 ms tick quantization) — Android-faithful behavior (the window ends at the true heard position; the beat fires just after). Centering it to ≈0 (compensation 223 ms) is possible but is a tuning decision; the principled value was kept and the owner's feel test is the gate.

## 5. Perception note (owner reported "lag"; measurement shows a lead)

The M0 measurement is unambiguous: the baseline system LED the audio by ~180 ms (loopback ground truth, two modes, 95 s, no drift). Plausible reconciliations with the owner's report: (a) the beat pulse fires early and decays slowly (`exp(-7t)`, ~150–300 ms tail) — the tail after the audible beat can read as "trailing/sluggish"; (b) the 25–34 ms tick period plus rare 130–230 ms spikes read as "laggy"; (c) the ~2 s dead visualizer at startup. All three are addressed or characterized by this round. The owner's live feel test is the final gate — if "lag" persists after the fix, the residual −18 ms (beat just after audible) is the next tuning target (§4).

## 6. M2 — frame-loop findings (no code changes; evidence below)

### 6.1 UI-thread saturation hypothesis: rejected

Handler (UI-thread tick work) p95 ≤ 4.2 ms in every mode — 4× headroom inside the 16.7 ms budget; overruns 0–0.1% (not systematic); CPU-mode period p50 17.3–17.8 ms ≈ 16 ms timer + overhead (the timer is on schedule). Analyzer 0.09–0.12 ms — stays on the UI thread (within budget). Per-frame allocations (per-bar brushes etc.): draw stage 0.32 ms — negligible, no change.

### 6.2 GPU-mode period gap (~8 ms): characterized, not bitmap-size

GPU modes run period p50 ≈ 25 ms (40 fps) vs ~17.3 for CPU modes: a ~8 ms non-handler gap per frame. Half-resolution framebuffer probe (mode 6, 40 s): period p50 25.1 → 23.9 ms (−1.2 ms at ¼ the bitmap size) → the gap is **not** bitmap upload/copy size. Remaining candidates (Avalonia composition internals, render-pass scheduling) would need deeper instrumentation beyond this round; the gap does not breach the handler budget and overruns stay non-systematic.

### 6.3 Period spikes (130–234 ms): rare, non-GC, environmental

`PERFSPIKE` attribution (period > 100 ms): 0 spikes in 40 s (mode 2), 1 in 40 s (mode 6: 170.9 ms at gc0=1/gc1=1/gc2=1, ws=184 MB — generation counts flat → **not GC**). Spikes appear in CPU and GPU modes alike, a few per several minutes → OS/environment level (timer coalescing, disk, driver), not app-internal periodic work, and not fixable in frame-loop code.

### 6.4 Decision: no frame-loop changes

Pipelined staging readback (the brief's option 1) would remove the measured `WaitForIdle` stall (readback_blit avg 1.4–1.7 ms) from the UI thread, but: the handler already has 4× headroom; overruns are not systematic; the period gap is non-handler (pipelining does not move it); the spikes are environmental. Per the brief's "choose based on M0 measurement; record choice + rationale": the measurement does not justify changing the `IGpuVisualization` contract across five visuals plus a one-frame display latency. The 16 ms DispatcherTimer stays (CPU modes on schedule; the GPU gap is not timer-caused). Follow-up candidates if the owner still feels heaviness: a composition-internals investigation (§6.2) or a dedicated visualization thread (larger change; measurement does not currently justify it).

## 7. M3 — startup findings + measured floor

Per-stage evidence (warm): window-opened +596..+629 ms = framework-initialized ~330 (Avalonia/ANGLE init — the floor) + ctor ~70 + services ~120 + show ~100. Cold first launch: +3658 ms (host bootstrap +1471 before Main — self-contained runtime cold init; framework cold +2187). A ≥30% cut of the warm window-opened (≥180 ms) is not achievable without framework surgery; the **measured floor is documented** per the brief's allowance.

The perceptible "opens slowly" part is the post-window-show block: GPU visual init blocks the UI thread — Liquid Chromium HLSL compile 2.1–2.3 s (phase probe), mode-dependent (mode 5: 235 ms, mode 7: 285 ms, mode 3: 29 ms, mode 6: ~2 s). First use per mode pays it once (a mode switch to an uninitialised GPU visual).

**Recommended follow-ups (owner decision, not implemented this round):**
1. **Shader disk cache** (source-hash-keyed DXBC cache under `%LOCALAPPDATA%\RetroAmp\shader-cache\`): compile once on a background thread (pure d3dcompiler — no D3D device involvement, so no thread-affinity risk), load on subsequent runs (~ms). Steady-state startup block → ~50–100 ms; first-use mode-switch jank → cached. Prerequisite: verify that Veldrid 4.9 `ShaderDescription` accepts DXBC bytecode ("raw shader bytes" — whether that means source or bytecode is unverified; needs a probe). The first run after any shader change recompiles once (hash invalidation).
2. **ReadyToRun / tiered-compilation publish settings** for the cold host bootstrap (+1471 ms cold main-entry): larger publish, longer publish time; benefits only the cold first launch; owner decision.

## 8. Verification summary

- Build: 0 errors / 0 warnings (final). Tests: **189/189** (177 Core + 12 Audio; baseline 184 + 5 new `PcmTap` tests).
- Sync: M0 baseline → M1 verification → final-build check (§4 tables) — all loopback-calibrated against the known-schedule fixture.
- Startup / frame loop: stage markers + per-mode 40 s runs (§3) + probes (§6.2, §6.3, §7).
- Owner state: `%LOCALAPPDATA%\RetroAmp` settings.json + playlist.m3u backed up before every run, restored after, SHA256-verified byte-identical (WP G protocol). Calibration runs temporarily set Volume=0.8 (the owner's 0.092 attenuates the fixture below the detection margin; the analyzer taps pre-volume PCM — detection unaffected) — restored afterwards.
- No process left behind; no owner app instance touched (tasklist checked before using any build/run directory).
- Untracked `LICENSE` + `README.md` preserved untouched (publish-phase artifacts).

### Interactive paths not covered (honest enumeration, WP G precedent)

This context is unattended: no desktop interactive input. Not covered: live GUI interaction (resize, slider drag, keyboard shortcuts, media keys, tray, drag & drop, pickers), MilkDrop visual quality (mode 4 latches to IRIS on this GPU — pre-existing FB0 defect, out of scope), mode-switch feel, visual sharpness at other window sizes/DPI. Covered instead: the probe harness + calibration runs + diag log + captured sync measurements. The owner's live feel test is the final gate (separate acceptance).

## 9. Limitations and open items

- f (handoff→heard) ≈ 205 ms is a **measured constant** for the owner's current device/config (NAudio does not expose the live buffer fill). If the owner changes the default render device or Windows audio configuration, the compensation should be re-measured (the §10 harness reproduces it in ~5 minutes).
- Capture-side uncertainty: the loopback first-callback delay (76–113 ms across runs) bounds the absolute f and shifts the absolute perceived offset by the same band; the **delta** introduced by the fix (−201 ms) is capLat-invariant and solid. The acceptance metric (|median| ≤ 50 ms) holds for the measured value with the band noted.
- Mode 6 first run after an update: one-time 2.1–2.3 s shader compile (no cache yet — §7 follow-up 1).
- MilkDrop (mode 4) latches to IRIS on this GPU (pre-existing WGL FB0 defect) — out of scope; its tick stats reflect IRIS.
- WP K (the full performance campaign) remains open; this round covers the owner-reported symptom cluster.

## 10. Reproduction

Harness (worker scratch `%LOCALAPPDATA%\hermes\profiles\developer\cache\scratch\retroamp-perf\`):
- `python gen_calib.py` → calib.wav + manifest (92 s, 120 BPM bursts).
- `python measure.py startup <name> [n] [build]` / `modes <name> <build> <sec> <modes>` / `sync-lb <name> <build> <sec> <modes>` (owner-profile backup/restore built in).
- `python analyze.py runs/<name>` → startup stages + per-mode tick stats.
- `python correlate.py runs/<name>/mode-<m> runs/<name>/mode-<m>/loopback.wav` → f / perceived / drift.
- App instrumentation: set `RETROAMP_PERF=1`. Build: `dotnet publish src/RetroAmp.App -c Release -r win-arm64 --self-contained true -o <alt-dir>` (never into `publish\` / `publish-m0\`).