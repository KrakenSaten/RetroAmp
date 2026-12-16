# RetroAmp Windows — Session State (M1 Recovery)

**Updated:** 2026-12-16 ~11:50 (local) · **Session:** M1 recovery — owner acceptance round 2 (drag-and-drop)
**Git HEAD:** 66ab90b (master) — working tree clean
**Last known good commit:** 4c698ac (M1 step 6)

## Owner acceptance round 2 (2026-12-16)

Owner re-tested the running app. Results:
- **PASS:** adding individual MP3 files (button/picker), adding a whole folder (+ MAPPE), actual MP3 playback.
- **FAIL:** drag and drop of individual MP3 files from Explorer, and of entire folders. Neither works.

So the earlier "AllowDrop fixed drag-and-drop" conclusion was incomplete: the AllowDrop fix IS in
the build the owner tested (verified: the 09:59 publish DLL contains `SetAllowDrop`), yet Explorer
drops still do nothing. File/folder add and playback are confirmed working — do not regress them.

## Drag-and-drop investigation (this round)

Avalonia 12.2.1 source traced end to end (sparse clone at %TEMP%\avalonia-src):
- The Win32 backend registers the window as an OLE drop target only when `OleContext.Current` is
  non-null → requires the UI thread to be **STA** (`OleContext.IsValidOleThread`).
- `DragDropDevice.GetTarget` only raises drag events when the hit element's first `Interactive`
  ancestor has `DragDrop.AllowDrop=true` (an **inherited** attached property).
- Explorer file/folder drops arrive as CF_HDROP / shell virtual files → wrapped as `IStorageItem`.

**Runtime diagnostic (built + launched this round) proves all documented conditions are met:**

    DnD diag: thread=2 apartment=STA uiThread=True allowDrop(window)=True allowDrop(deck)=True

The UI thread is STA, on the UI thread, AllowDrop set on the window and inherited by the deck. So
the cause is **not** STA and **not** AllowDrop/inheritance. Remaining candidates (only observable
during a real drag): `RegisterDragDrop` failing, OLE events not delivered (UIPI/ARM64), the
`GetTarget` hit-test returning null at the drop point, or empty/odd drop data.

**Diagnostic build published** (`publish/RetroAmp`, 11:45) and verified to contain the diagnostic
strings. It logs every drag event that arrives:
`DnD: DragEnter arrived (items=N)`, `DragOver (first)`, `DragLeave`, `Drop: N item(s)` + paths.
A real Explorer drag localizes the break:
- No DragEnter/DragOver during the drag → events not delivered (RegisterDragDrop / OLE / UIPI).
- DragEnter/Drop fire with items=0 → drop data empty/odd (CF_HDROP parsing).
- Drop with items>0 but no tracks added → path projection (`CollectPaths`).

A verification instance is currently running (launched from the agent shell). For a clean test the
owner should launch `publish\RetroAmp\RetroAmp.exe` from Explorer (normal integrity) and drag onto it.

## Fixes this round

- **PlaylistView 3px hit-test offset — FIXED.** Rows draw at `listTop = BezelInset + HeaderHeight`
  (21) but `HitIndex`/`InsertIndex` used only `HeaderHeight` (18) → the bottom 3px of each row
  hit-tested as the next row. Both now use a shared `ListTop`; the `BezelInset` constant is also
  used by Render so the two cannot drift. (66ab90b)
- **Obsolete InputProbe removed** from MainWindow (its add-path bug is fixed + owner-verified);
  operational error logging kept. (66ab90b)
- **DnD diagnostics added** (temporary; remove once DnD is confirmed fixed). (66ab90b)

## Verification

- Unit tests: **52/52** (Core 48 + Audio 4), pinned SDK, win-arm64. No regressions.
- win-arm64 Release build + self-contained publish succeed (0 warnings).
- Published exe launched and logged the DnD diagnostic (above) — the build runs.

## Next concrete actions

1. **Owner drag test** with the diagnostic build → read `%LOCALAPPDATA%\RetroAmp\m0-diag.log`
   (`DnD:` lines) → localize the break (delivery vs data vs projection) → implement the fix.
2. Once DnD is confirmed fixed: remove the temporary DnD diagnostics, republish the clean build.
3. Keep the file/folder picker + playback untouched (owner-confirmed working).

## Notes

- Do NOT modify the owner's music files; test audio lives in `%TEMP%\retroamp-test-audio`.
- Android reference `C:\dev\RetroAmp` is read-only.
- Diagnostic log: `%LOCALAPPDATA%\RetroAmp\m0-diag.log`.
- Do not terminate the owner's app without asking; a verification instance is running (agent-launched).