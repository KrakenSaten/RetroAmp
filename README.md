# RetroAmp

**A Winamp-inspired local music player for Windows.**

RetroAmp brings the feel of the classic desktop-music-player era — a retro
hi-fi amplifier faceplate, a green LCD readout and a playlist-driven workflow —
to native Windows. It is built with [Avalonia](https://avaloniaui.net/) and
[.NET 10](https://dotnet.microsoft.com/).

## Features

- **Playlist** — load M3U playlists, add individual files or whole folders
  (recursively), remove or clear entries; drag-and-drop supported.
- **Transport** — previous, play, pause, stop, next.
- **Seek & volume** — seek bar with position/total time, volume control.
- **Shuffle & repeat** playback toggles.
- **Retro LCD display** — green-on-black status readout with track info and clock.
- **Six visualization modes** — Spectrum, Oscilloscope, Iris, Aurora,
  MilkDrop (projectM presets) and Crystal Nexus (an original D3D11 shader
  visualizer). Cycle with **MODUS**, or use the keyboard shortcuts.
- **Norwegian interface** — menu and button labels are in Norwegian.
- **Keyboard shortcuts** for everyday playback control.

## Visual identity

A dark amplifier faceplate, a phosphor-green LCD readout, amber accents and a
segmented digital clock — inspired by late-90s hi-fi gear.

## Building and running

Requires the **.NET 10 SDK**.

```bash
# Build
dotnet build -c Release

# Run (development)
dotnet run --project src/RetroAmp.App

# Self-contained Windows ARM64 build
dotnet publish src/RetroAmp.App -c Release -r win-arm64 --self-contained true -o publish/RetroAmp
```

## Third-party components

The MilkDrop visualization is powered by
[projectM](https://github.com/projectM-visualizer/projectM) (LGPL), bundled as
native libraries under `native/win-arm64/`. License texts are included in
`native/LICENSES/`:

- projectM — LGPL
- GLEW — see `native/LICENSES/glew-LICENSE.txt`
- libc++ — Apache-2.0 with LLVM exception

MilkDrop preset files (`.milk`) live in `src/RetroAmp.App/Assets/milkdrop/`
with attribution in `NOTICE.txt`.

## Screenshots

See `docs/screenshots/` and `docs/design/`.

## License

Released under the MIT License — see [LICENSE](LICENSE).