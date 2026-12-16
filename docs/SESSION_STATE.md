# RetroAmp Windows — Session State (M1 Recovery)

**Updated:** 2026-12-16 ~12:25 (local) · **Session:** M1 recovery — drag-and-drop root cause found + fixed
**Git HEAD:** 229f666 (master) — working tree clean
**Last known good commit:** 4c698ac (M1 step 6)

## Status: DnD defect root-caused and fixed (awaiting republish + owner acceptance)

The owner's diagnostic-build drag test produced the decisive evidence in
`%LOCALAPPDATA%\RetroAmp\m0-diag.log`:

    DnD: DragEnter arrived (items=2)
    DnD: DragOver arrived (first of a drag)
    Drop: 2 item(s), 0 path(s):
    Drop: no usable paths in the drop data
    Drop: 8 item(s), 0 path(s):     ← multi-file drag

So OLE delivery **works** (DragEnter/DragOver/Drop fire; STA, AllowDrop, UIPI all ruled out) and
the DataTransfer **contains** the files/folders — but `CollectPaths` extracted **zero** paths.

### Root cause

`DataTransfer.Items` enumerates `DataTransferItem` **wrappers** (not the raw values). The old
`CollectPaths` type-switched on the wrapper itself (`case IStorageItem`, `case string`) — a wrapper
is never an `IStorageItem` nor a `string`, so every item fell through and no path was ever
collected. (A single-file drag shows `items=2`: one `IStorageItem` + one wrapper for the non-file
formats.)

### Fix (commit 229f666)

- `CollectPaths` now reads paths via Avalonia's typed accessor `DataTransfer.TryGetFiles()`
  (`TryGetValues(DataFormat.File)` → unwraps each item to its `IStorageItem`, collects **all** of
  them, skips the non-file wrapper), then projects with the same `MediaLibrary.ProjectStoragePath`
  the pickers use. A `TryGetText()` fallback covers sources putting `file://` URIs on the text
  format.
- `OnDrop` keeps folder→`AddFolder` / file→`AddPaths` classification (the engine already skips
  unsupported files gracefully and scans folders audio-only) and now logs failures
  (`Drop failed: …`) instead of swallowing them.
- Temporary DnD diagnostics removed (startup apartment/AllowDrop probe, per-event
  DragEnter/DragOver/DragLeave logging, `_dragOverLogged`). Operational drop logging kept.

### Verification so far

- win-arm64 Release build: 0 errors, 0 warnings.
- Existing suite: **52/52** (Core 48 + Audio 4). No regressions.
- Data flow source-verified: `TryGetFiles` → `TryGetValues` → `TryGetValue` → `TryGetRaw as
  IStorageItem` → `ProjectStoragePath(item.Path)` → `LocalPath`.
- **Not yet verified:** a real Explorer drag (the owner's final acceptance test) and the republish.

## Blocked on / next actions

1. **Republish** `publish/RetroAmp` (self-contained win-arm64). BLOCKED: two instances are running
   from that folder and lock `RetroAmp.dll` — PID 8732 (owner's test instance, started 12:07:52)
   and PID 10368 (agent verification instance, started 11:47:49). Do NOT terminate without the
   owner's permission. Once closed: `dotnet publish src/RetroAmp.App -c Release -r win-arm64
   --self-contained true -o publish/RetroAmp`, then verify the published DLL contains the fix.
2. **Owner final acceptance test:** launch the published exe from Explorer and drag (a) one MP3,
   (b) several MP3s, (c) a folder, (d) mixed — confirm playlist insertion + playback. Read the
   `Drop:` log lines to confirm paths are extracted.

## Notes

- Do NOT modify the owner's music files; test audio lives in `%TEMP%\retroamp-test-audio`.
- Android reference `C:\dev\RetroAmp` is read-only.
- Diagnostic log: `%LOCALAPPDATA%\RetroAmp\m0-diag.log`.
- Do not begin M2. Do not push/tag/PR. File/folder pickers + playback are owner-confirmed working —
  keep them untouched.