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

## Current status

**Done:** steps 1–2. **Next:** step 3 — Library (file scan + metadata), settings and persistence with tests.

**Known problems (global)**

- M0 caveats still apply: GPU/ANGLE + touch/DPI need André's interactive desktop.
- No compressed-audio test files or encoders on this machine (M0 finding); MP3/FLAC/Opus/WMA decode will
  be verified against André's real collection. WAV is fully testable locally.
