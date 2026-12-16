# RetroAmp Windows — Session State (M1 Recovery)

**Updated:** 2026-12-16 ~10:35 (local) · **Session:** M1 recovery, stabilization, functional acceptance
**Git HEAD:** 3fc925e (master) + uncommitted M1-recovery fixes (commit pending)
**Last known good commit:** 4c698ac (M1 step 6)

## Current objective

Fix the user-reported functional failures (buttons dead, drag-and-drop dead, cannot add/play
music), verify on the real desktop, and deliver a working `publish/RetroAmp/RetroAmp.exe`.
**M2 is explicitly out of scope.**

## Owner is actively using the app (real-world acceptance in progress)

The owner (André) has the app open right now (PID 20836, started 09:59:59, running from
`publish/RetroAmp`). At 10:29:05 he used the file picker to add his own track and it plays:

```
[10:28:33.905] OpenFiles requested (button/key)        <- + FIL click opened the picker
[10:29:05.295] OpenFiles: 1 selected: C:\MP3\div\Bad Meets Evil - Fast Lane ... .mp3
[10:29:05.303] Open track 4 'Bad Meets Evil - ...'
[10:29:05.324] TrackChain opened '...mp3': 44100 Hz, 2 ch, 32 bit, 249208 ms   <- MP3 decode OK
[10:29:05.327] Open ok; player state=Playing                                   <- MP3 playback OK
```

**This is owner-verified end-to-end proof of the critical path:** + FIL → picker → select real
MP3 → added to playlist → decoded → playing. The running build (publish, 09:59:59) already
contains all M1-recovery fixes. **Do not fire synthetic input at the app or republish while the
owner is using it** (the running exe is locked; phantom input would disrupt him).

## Confirmed root causes (evidence-backed) and fix status

1. **Button clicks dead (all RetroButton controls) — FIXED + VERIFIED.**
   `RetroButton.OnPointerReleased` compared the pointer's LOCAL position against `Bounds`
   (PARENT coords) → `Bounds.Contains` always false → `Clicked` never fired. Fixed with a
   local hit surface + pointer capture + `InitialPressMouseButton`. Same pattern fixed in
   `LcdDisplay`, `VisualizerPanel`, and `DeckView.ContextMenuOverlay` (menu-local rows /
   playlist→deck coord conversion). Verified: + FIL / + MAPPE / transport clicks fire.

2. **Folder-picker selections silently dropped — FIXED.**
   `OpenFolderAsync` gated on `folder.Path is { IsFile: false }`, but `Uri.IsFile` is a *scheme*
   check (true for every `file://` URI, folders included) → every folder was discarded. Fixed to
   accept the path and project `IsFile ? LocalPath : ToString()`. Same correction in
   `OpenFilesAsync`. Folder-import logic (`ScanTree`) is unit-tested
   (`MediaLibraryTest.ScanTreeSortsLikeAddFolder`). End-to-end folder selection still needs an
   owner run (he has not imported a folder yet; `Folders: []`).

3. **Drag-and-drop dead — FIXED.**
   Avalonia's `DragDropDevice` only raises drag events when the first `Interactive` ancestor has
   `DragDrop.AllowDrop=true` (inherited flag). RetroAmp never set it → no drag events reached
   `OnDrop`. Fixed: `DragDrop.SetAllowDrop(window, true)` + window-level DragOver/Drop handlers;
   `OnDrop` sets `e.Handled`. End-to-end real drop still needs an owner run.

4. **Duplicate DragOver/Drop handler registration — CLEANED UP (this session).**
   A leftover window-level handler block duplicated the AllowDrop block's registrations. Harmless
   (Avalonia `EventRoute` skips a handler once `e.Handled` is set and `handledEventsToo=false` —
   verified in Avalonia 12.2.1 `EventRoute.cs`), but removed for hygiene. Build verified.

## Verification summary

- **Unit tests: 52/52 passing** (Core 48 + Audio 4), run with the pinned SDK. No regressions.
  Added regression test `ProjectStoragePathAcceptsFileAndFolderUris` covering the folder-picker
  path-extraction defect (Uri.IsFile is a scheme check, not a path-type gate).
- **Synthetic desktop verification (earlier in session, before owner took over):**
  transport buttons (play/stop/prev/next), keyboard shortcuts (Enter, X, C, Space, V, L, Shift+L,
  +/-), volume slider (0.8→0.22→0.82), seek (timing-confirmed position jump), pause/resume
  (`PlayState: Paused` / `Playing (resumed)` logs), persistence (restart restores playlist +
  settings), clean close (`classic desktop lifetime exited`).
- **Owner-verified:** + FIL → real MP3 → added → playing (see above).
- **Norwegian dialog titles confirmed live:** "Legg til lydfiler" (add files),
  "Velg mappe med musikk" (choose folder).

## Outstanding / needs owner confirmation

1. **Folder import (+ MAPPE) end-to-end** with a real folder selection (code fixed + unit-tested;
   picker opens; owner has not imported a folder yet).
2. **Drag-and-drop end-to-end** with a real Explorer drop (AllowDrop fixed; code path sound; not
   yet exercised by the owner).
3. **Context menu** (right-click row → Spill/Kø/Fjern…): code reviewed and sound; the synthetic
   test was inconclusive because the owner was interacting concurrently.
4. **Wheel volume** over the LCD: same code path as the verified +/- keys; synthetic wheel
   injection was blocked by a PowerShell harness binding quirk, not an app defect.
5. **Republish** `publish/RetroAmp` requires the owner to close the app (exe locked). The current
   publish is functionally current (all critical fixes); only the post-publish handler-cleanup
   differs (behavior-identical).

## Known minor limitation (documented, not changed this session)

- **`PlaylistView.HitIndex` / `InsertIndex` 3px offset.** Rows are drawn at
  `listTop = inner.Y + HeaderHeight = 3 + 18 = 21`, but hit-testing uses offset `HeaderHeight`
  (18), omitting the `inner.Y = 3` bezel inset. Effect: a 3px band at each row edge hit-tests the
  neighbouring row; row-centre clicks are correct (owner usage and earlier tests confirm).
  **Recommended fix (future session, with verification + republish):** use the same list-top
  offset in `HitIndex`/`InsertIndex` as `Render` (e.g. a shared `ListTop => 3 + HeaderHeight`).
  Not changed now: minor, cannot be interactively verified or republished while the owner is using
  the app, and a blind hit-test change to a core control is riskier than documenting it.

## Next concrete actions

1. ~~Commit the M1-recovery fixes locally~~ — done: `e43a9a1` (fixes), `642b406` (docs),
   `d087477` (regression test). No push/tag/PR.
2. ~~Update `docs/PROGRESS.md`~~ — done.
3. Final report to owner with honest verdict; list the minimum owner acceptance steps
   (import a folder, try a drag-and-drop, confirm the context menu).
4. When the owner closes the app: republish `publish/RetroAmp` and verify the published exe.
5. Final cleanup pass: remove the `InputProbe` diagnostic block from `MainWindow` (keep error
   reporting); optionally apply the HitIndex offset fix with verification.

## Notes

- Do NOT modify the owner's music files; test audio lives in `%TEMP%\retroamp-test-audio`.
- Android reference `C:\dev\RetroAmp` is read-only.
- Diagnostic log: `%LOCALAPPDATA%\RetroAmp\m0-diag.log`.