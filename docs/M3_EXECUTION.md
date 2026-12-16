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
| B | Visualization architecture (3 families, modular) | P1 | PENDING |
| C | Real-time audio analysis (PCM → visualizations) | P1 | PENDING |
| D | MilkDrop Heritage (engine evaluation + presets) | P1 | PENDING |
| E | RetroAmp Originals rendering architecture | P2 | PENDING |
| F | Crystal Nexus (flagship original visualization) | P2 | PENDING |
| G | Additional originals (Liquid Chromium, Event Horizon, Infinite Architecture) | P3 | PENDING |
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

## Completed commits (this session)

- `175eb9b` fix(m2.1): transport button pauses/resumes instead of restarting
  the track (+ resume-resync, 3 regression tests).
- `046cd4e` fix(m2.1): correct seeking — async discard-read MP3 seek,
  state-preserving SeekTo, absolute post-seek position (6 new tests).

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

1. Read the full mission text (pasted sections 5–18, elided in chat) to fix
   the M3 work-package definitions before starting WP B.
2. WP B: visualization architecture (3 families, modular) — inspect the
   existing vis stubs in the repo first.
3. Keep this file updated per work package; morning report in Norwegian
   Bokmål at mission end, ending with Europe/Oslo date/time.