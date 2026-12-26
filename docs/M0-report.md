# RetroAmp Windows ARM64 — M0 Platform Validation Report

**Date:** 2026-12-15 (Europe/Oslo) · **Author:** Master of Code (@developer) · **Status:** COMPLETE (headless-verifiable scope)

## 1. Objective

Validate the target platform before committing to the M1 build: native ARM64 execution, self-contained
distribution independent of the dev environment, Skia custom-drawing rendering path, WASAPI audio output,
and the media-framework decode surface. Per the Director's v1.0 plan, the five M0 criteria are the gate.

## 2. Environment (verified)

| Item | Value |
|---|---|
| OS | Windows 11 ARM64, build 28000 |
| CPU/GPU | NVIDIA RTX Spark N1X (20-core ARM + Blackwell RTX + NPU), driver 32.0.16.2147 |
| .NET SDK | 10.0.405 win-arm64 (per-user, `C:\Users\User\AppData\Local\dotnet-sdk-10`) |
| System `dotnet` on PATH | `C:\Program Files\dotnet` — **.NET 8 runtime only, no SDK** (builds must pin the per-user SDK) |
| Pinned deps | Avalonia **12.2.1**, NAudio **3.3.0**, xunit 2.9.3 (evidence-pinned; Avalonia 11.3.23 is the fallback line) |

## 3. Criteria results

### Criterion 1 — Standalone self-contained ARM64 launch: **PASS**

- `dotnet publish -r win-arm64 --self-contained` succeeds (224 files, ~213 MB incl. full CLR + ANGLE + Skia).
- Published `RetroAmp.exe` **PE machine = ARM64 (0xAA64)**; runtime `ProcessArchitecture = Arm64`.
- Copied to a clean folder and run with `DOTNET_ROOT` stripped and the SDK removed from `PATH`:
  the process **starts, initializes the full managed stack, and runs** (no crash, empty stderr).
- Loaded modules confirm the stack: `coreclr`, `clrjit`, `hostfxr`, `hostpolicy`, `RetroAmp.dll`,
  `Avalonia.*`, `SkiaSharp`/`libSkiaSharp`, `av_libGLESv2` (ANGLE), `d3d11`.
- **Window creation + render loop confirmed** under software rendering: `MainWindowHandle != 0`,
  title set, first `Render()` executed (see diagnostic log below).

### Criterion 2 — 60 fps Skia custom-drawing: **PARTIAL (path validated; perf needs GPU desktop)**

- The custom-draw render loop **runs and draws** (LCD strip + 64-band spectrum) — verified headlessly
  under software rendering.
- Headless software-render frame stats: p50 ≈ 30.6 ms (~36 fps). This is a **CPU-raster + headless
  composition cap, not a draw-code limit** — the draw workload (64 rects + peaks) is trivial.
- **The ANGLE/GPU path blocks in the headless agent context** (window never created; ANGLE/D3D11 init
  stalls without an interactive GPU/desktop). On André's interactive desktop with the RTX Spark GPU,
  ANGLE→D3D11 is expected to initialize normally and deliver ≥60 fps.
- **Action:** true 60 fps must be confirmed on the target desktop (visual/perf acceptance by André).

### Criterion 3 — Touch + PerMonitorV2 DPI + resize: **CODE IN PLACE; needs interactive desktop**

- PerMonitorV2 configured both via `app.manifest` (`dpiAwareness=PerMonitorV2`) and
  `Win32PlatformOptions.DpiAwareness = PerMonitorDpiAware`.
- Touch hardware is present on this machine (`HID-kompatibel berøringsskjerm` + pen; `SM_DIGITIZER=15`),
  but the primary display is an external BenQ RD320U; touch-panel mapping + real touch/DPI behavior
  require the interactive desktop. **Deferred to on-desktop acceptance.**

### Criterion 4 — MF decode + format matrix: **PARTIAL (output pipeline PASS; format matrix deferred to M1)**

- **WASAPI output pipeline PASSES headlessly on ARM64:** 2 active render endpoints enumerated
  (Cirrus Logic internal + BenQ/NVIDIA HD Audio); a generated 44.1 kHz/16-bit stereo tone was
  auto-resampled/converted to the 48 kHz/32-bit-float mix format and **played to completion**
  (position 25→100%, 870 ms). The decode→PCM→WASAPI-shared architecture is proven.
- **Compressed-format decode (MP3/FLAC/Opus/WMA/AAC) deferred to M1:** this machine has **no compressed
  audio files and no encoders** to synthesize test inputs. The format matrix + real-file decode will be
  verified against André's actual collection in M1 (decision 4 fallback applies if MF lacks a codec).

### Criterion 5 — SMTC publish from unpackaged app: **NOT TESTED (deferred)**

- Research indicates Windows.Media SMTC is available to Win32/desktop apps (not UWP-only), but the
  concrete publish path from an unpackaged Avalonia app is unproven and may need an interactive context.
  Media keys (`WM_APPCOMMAND`/`VK_MEDIA_*`) + tray remain the unconditional fallback. **Deferred to M2.**

## 4. Key finding — headless limitation

The Hermes agent launches processes in a **non-interactive context** (no accessible window station/GPU
session). Consequences: GUI window creation succeeds only under **software rendering**; the **ANGLE/GPU
path stalls** headless; touch/DPI/SMTC and true frame pacing cannot be exercised here. **This is an
environment artifact, not an app defect.** All windowed/GPU/touch/SMTC validation must occur on André's
interactive desktop. The app itself builds, publishes, launches, loads its full stack, creates a window,
runs its render loop, and plays audio — all confirmed headlessly.

## 5. Diagnostic evidence (software-render headless run)

```
[14:14:59.052] Main entry; args=
[14:14:59.194] framework initialized; lifetime=ClassicDesktopStyleApplicationLifetime
[14:15:00.643] M0SpectrumControl constructed; animation timer started
[14:15:00.645] MainWindow assigned to desktop lifetime
[14:15:00.736] first Render() call — render loop is running
```
ANGLE-mode run: only `Main entry` logged, `MainWindowHandle=0` (ANGLE/D3D11 init blocks headless).
Software-mode run: full sequence above, `MainWindowHandle=1773058`, title `RetroAmp - M0 platform probe`.

## 6. Audio probe evidence (headless)

```
ProcessArchitecture: Arm64
Active render endpoints: 2
  - Speakers (Cirrus Logic XU (with APO Extensions))
  - BenQ RD320U (NVIDIA High Definition Audio)
Mix format: 48000 Hz, 2 ch, 32 bit, Extensible
RESULT: PCM->WASAPI pipeline OK. ReachedEnd=True  elapsed=870ms
```

## 7. Gate recommendation

**CONDITIONAL GO to M1.** The essential platform requirements are validated as far as the headless
context allows: native ARM64 ✓, self-contained standalone launch ✓, render loop + draw path ✓,
WASAPI audio output ✓. Remaining validation (GPU 60 fps, touch/DPI, real-format decode, SMTC) is
**inherently desktop-bound** and folds into M1/M2 with André's visual/perf acceptance. No structural
blocker found; WinForms fallback is **not** triggered.

## 8. Notes / follow-ups

- Publish is 213 MB (full self-contained runtime + all Avalonia platform backends). M1/packaging should
  trim unused Avalonia platform packages (X11/FreeDesktop/Metal/Vulkan) and consider single-file publish
  to shrink the portable folder (André's preferred distribution).
- Keep `RenderingMode = [AngleEgl, Software]` for the desktop build (GPU preferred, software fallback).
- Build toolchain: per-user SDK must be pinned (`global.json` + explicit `DOTNET_ROOT`); system `dotnet`
  has no SDK.