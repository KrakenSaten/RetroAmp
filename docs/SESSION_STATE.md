# RetroAmp Windows — Session State (M2)

**Updated:** 2026-12-16 ~13:55 (local) · **Session:** M1 closeout + M2 development
**Git HEAD:** 79ffd94 (master) — working tree clean at session start
**Accepted M1 baseline:** source `79ffd94` (fix `229f666`) · published `publish/RetroAmp` (12:41 build)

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

### M2 work items
1. `TagReader` (Core): ID3v1/ID3v2 (MP3), MP4 `ilst`, FLAC vorbis+PICTURE, OGG vorbis comments;
   unit tests with synthetic containers; verified against a real owner MP3 (read-only).
2. Wire `TagReader` into `NaudioMetadataReader.ReadInfo` → `NowPlaying(Art, Artist, Album)`.
3. Album-art rendering in `LcdDisplay` (full + slim variants), rounded frame + crop + crossfade
   (ArtView parity), decode via SkiaSharp (transitive dependency), background-decode + cache.
4. Window/exe icon: generate a retro-disc/.ico + PNG; set `ApplicationIcon` + `Window.Icon`.
5. Media keys: `WM_APPCOMMAND` / `VK_MEDIA_*` → play/pause, next, previous, stop.
6. System tray (unconditional per plan): icon, tooltip, menu, click-to-restore.
7. Context-menu compact-strip positioning fix.

### Out of M2 scope (documented)
- FLAC/Opus *decode* via native toolchain (owner decision 4; tag parsing is included, decode is MF's job).
- SMTC taskbar flyout + lock screen (conditional; M0 probe never run — media keys + tray are the fallback).
- MilkDrop/projectM (M3, native toolchain).
- Device-change-while-playing handling (edge case; revisit if the owner hits it).

## Notes
- Do NOT modify the owner's music files; test audio lives in `%TEMP%\retroamp-test-audio`.
- Android reference `C:\dev\RetroAmp` is read-only.
- Diagnostic log: `%LOCALAPPDATA%\RetroAmp\m0-diag.log`.
- Do not push/tag/PR. Preserve native win-arm64 + self-contained deployment.
- Build: per-user SDK pinned (`DOTNET_ROOT=%LOCALAPPDATA%\dotnet-sdk-10`, `global.json` 10.0.405).
