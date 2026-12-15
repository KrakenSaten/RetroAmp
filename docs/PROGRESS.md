# RetroAmp Windows — M1 progress log

Keep this file current after each step: **done / next / known problems**.

## Step 1 — Commit the finished core port — DONE (2026-12-15)

**Done**

- `RetroAmp.Core` port committed: `Track`/`TrackInfo`/`AudioFormats`, `M3u` (parse/write/stream detect),
  `PathIndex`, `PlaylistOps` (Next/Previous/Move), `IAudioTap` contract.
- `RetroAmp.Core.Tests` (port of the Android `CoreLogicTest.kt`, 10 tests) — **10/10 passed**.
- `RetroAmp.sln` added (Core, App, Tests).
- Verified: `dotnet build` (App + Core + Tests, Release) clean; `dotnet test` 10/10.

**Next**

- Step 2: Analyzer port (FFT 2048, 64 log bands, waveform + trails, VU, beat) with tests.

**Known problems**

- None new. M0 caveats still apply: GPU/ANGLE + touch/DPI need André's interactive desktop.
