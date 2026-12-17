<h1 align="center">Kora Island</h1>

<p align="center">Music, timers, notes and clipboard history at the top of your Windows desktop.</p>

<p align="center">
  <a href="https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml"><img src="https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml/badge.svg?branch=main" alt="Windows build and regression tests"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-396852" alt="MIT license"></a>
</p>

<p align="center">
  <img src="docs/focus-day.png" width="48%" alt="Daylight focus timer with 8 minutes and 15 seconds left">
  <img src="docs/focus-night.png" width="48%" alt="The same focus timer in moonlight">
</p>

Hover over the island to see what's playing or how long you have left on a timer. Click to open a panel, then press **Esc** to tuck it away. During a focus session, a little sailboat crosses the lake as the minutes pass.

**Windows 11 x64 · Experimental · Unsigned** &nbsp; [Take the visual tour](#visual-tour) · [Build from source](#build-from-source)

## Try it

1. Open [Windows builds](https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml) while signed in to GitHub. Choose a successful run on `main`.
2. Download **Kora-Island-win-x64** under **Artifacts** and extract the entire ZIP.
3. Run `KoraIsland.exe`. Keep the other files alongside it. The portable build includes the .NET runtime.

Press **Ctrl+Alt+I** to show or hide the island. Right-click its tray icon for **Settings** or **Exit**. Choose which panels appear under **Settings → Modules**.

The portable CI build leaves out Kora Voice. Translation is a separate download available in Settings.

## Visual tour

These examples use Kora's Windows interface with sample music, clips, devices and forecasts.

### From a song title to the full player

<table>
  <tr>
    <td width="50%" valign="middle">
      <p><strong>At rest</strong> the island shows the track title. Scroll over it to adjust the volume.</p>
      <p align="center"><img src="docs/compact.png" width="62%" alt="Compact island showing Moonwake and a small album cover"></p>
      <p><strong>Hover</strong> to see the artist, cover art and current lyric without leaving your work.</p>
      <img src="docs/hover.png" width="100%" alt="Music preview with the current lyric highlighted in mint">
    </td>
    <td width="50%" valign="middle">
      <p><strong>Click</strong> to switch players, skip tracks or jump to a different part of the song.</p>
      <img src="docs/music.png" width="100%" alt="Expanded player with a timeline, playback controls and synced lyrics">
    </td>
  </tr>
</table>

### Start a focus session or check the forecast

Start a 25-minute session in **Timers** and take a break when the boat reaches shore. For a quick countdown, type `1h30m` or `4:30`. You can run up to three timers at once.

<p align="center">
  <img src="docs/countdown.png" width="224" alt="Compact island with a progress ring and 08:15 countdown below it">
</p>

The countdown below the island follows the timer that finishes first. Click it to reopen **Timers**. If you pause every timer, the badge shows a paused countdown.

In **Weather**, scroll sideways through the next 24 hours or down through the week. The first of your saved places supplies the temperature beside the clock.

<p align="center">
  <img src="docs/timers.png" width="48%" alt="Moonlight focus session with 8 minutes and 15 seconds left, pause and restart controls, and a five-minute break next">
  <img src="docs/weather.png" width="48%" alt="Daylight weather panel showing Kyoto's hourly temperatures, rain chances and seven-day forecast">
</p>

### Save a clip or jot down a note

Pin a room number in **Clipboard** so you can paste it again after copying something else. Use **Notes** for a longer list. Kora saves it on this PC as you type.

<p align="center">
  <img src="docs/clipboard.png" width="48%" alt="Clipboard search with a pinned study room and a recently copied reading assignment">
  <img src="docs/notes.png" width="48%" alt="Quick Notes in the Paper theme with a packing list and weekend errands">
</p>

### Translate a selection

Enable **Translation** in **Settings → Modules** and download the model. Select text in another app, press **Ctrl+Alt+T** and choose one of 20 target languages. **Copy** keeps the original in place. **Replace** puts the translation back into the app.

<p align="center">
  <img src="docs/translation.png" width="360" alt="Spanish to English translation card showing “See you by the lake after class.” with Copy and Replace buttons">
</p>

### Audio, files, transfers and voice

Use **Controls** to switch headphones, mute the microphone or turn down just one app.

<p align="center">
  <img src="docs/controls.png" width="380" alt="Sound controls for headphones, a desk microphone and the Music app">
</p>

- **Files** keeps references to files and folders you drag onto the island. Removing a shelf item leaves the original alone.
- **Drop** pairs a phone by QR code or transfers files with LocalSend on a trusted network.
- **Voice** lets you dictate into another app or record a meeting with a local transcript when the optional engine is installed.

See the [user guide](docs/GUIDE.md) for shortcuts, optional features, storage locations and removal instructions.

## Privacy and downloads

- Clipboard history stays in memory. Saving pinned clips is optional and uses Windows account encryption. Notes are plain text.
- Translation runs on the CPU after a **1.33 GB** download. Kora Voice downloads the speech model you choose and stores recordings and transcripts locally.
- Weather sends place searches and forecast coordinates to Open-Meteo. Synced lyrics send the track title, artist and available duration to LRCLIB. You can turn both off.
- Drop is off by default. Its browser pairing uses **HTTP**, so only enable it on a network you trust. Use **Stop Drop** in the tray to close its listeners.

## Build from source

Install [Git](https://git-scm.com/downloads/win) and the [.NET 10 SDK for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0). In PowerShell, run

```powershell
git clone https://github.com/Michael-M51/kora-island-windows.git
cd kora-island-windows
.\Build.cmd
.\artifacts\win-x64\KoraIsland.exe
```

`Build.cmd` runs the core, loopback transfer and WPF regression suites before publishing. Use `Build-and-run.cmd` to launch automatically after a successful build. For a ZIP, run `./scripts/build.ps1`.

**Optional dictation** requires [Kora Voice](https://github.com/Michael-M51/kora-island-windows/tree/main/engine), Rust and native runtime DLLs that are excluded from Git. Stage the engine before building the desktop app. The standard build works without it.

[Architecture](docs/ARCHITECTURE.md) · [Manual tests](docs/MANUAL_TESTS.md) · [Packaging](docs/PACKAGING.md) · [References](docs/REFERENCES.md)

## AI disclosure

AI tools helped write and revise Kora Island's code, tests and documentation. The software is experimental and may contain mistakes. Please review the code before relying on it for sensitive work.

## License and credits

Kora Island is available under the [MIT license](LICENSE). The [voice engine](https://github.com/Michael-M51/kora-island-windows/blob/main/engine/LICENSE) and other dependencies retain their own copyright notices. See [third-party notices](THIRD_PARTY_NOTICES.md) for details. DynamicLake inspired the floating island concept. This project is independent and unaffiliated.
