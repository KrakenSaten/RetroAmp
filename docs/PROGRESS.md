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

## Current status

**Done:** steps 1–4. **Next:** step 5 — interface true to the Android version (LCD, spectrum,
playlist, transport, volume, keyboard, drag and drop, Norwegian text).

**Known problems (global)**

- M0 caveats still apply: GPU/ANGLE + touch/DPI need André's interactive desktop.
- No compressed-audio test files or encoders on this machine (M0 finding); MP3/FLAC/Opus/WMA decode will
  be verified against André's real collection. WAV is fully testable locally.
