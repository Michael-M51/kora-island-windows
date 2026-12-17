<h1 align="center">Kora Island</h1>

<p align="center"><img src="docs/bare.png" width="224" alt="Just the island with a mint dot, Kora Island and the clock"></p>

<p align="center">Music, timers, notes and clipboard history at the top of your Windows desktop.</p>

<p align="center">
  <a href="https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml"><img src="https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml/badge.svg?branch=main" alt="Windows build and regression tests"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-396852" alt="MIT license"></a>
</p>

Hover to check a timer or see what's playing. Click to open a panel, then press **Esc** to tuck it away.

**Dictation, meeting transcription and translation run on your PC.** Kora has no accounts or telemetry. The optional voice and translation engines work offline once you have their models. [See what uses the network](#privacy-and-offline-use).

**Windows 11 x64 · Experimental · Unsigned** &nbsp; [Try it](#try-it) · [Visual tour](#visual-tour) · [Build from source](#build-from-source)

## Just the island, or a view of the lake

For the plain island, open **Settings → Appearance**, turn off **Show landscape artwork** and select **Save changes**. The tree, lake and boat disappear across the app. Your colors and controls stay the same.

| Just the island | With landscape artwork |
| :---: | :---: |
| ![Plain island opening a focus countdown, weather and quick notes](docs/plain.gif) | ![Island with a moonlit focus timer, daylight forecast and quick notes](docs/landscape.gif) |
| [Watch the plain demo · 12s MP4](docs/plain.mp4) | [Watch the landscape demo · 12s MP4](docs/landscape.mp4) |

Both demos use the Windows app's interface with scripted transitions and sample data.

<details>
<summary>See the appearance switch and lighting options</summary>

<p align="center"><img src="docs/appearance.png" width="780" alt="Appearance settings with Show landscape artwork switched off"></p>

Turn artwork on to choose **Daylight**, **Moonlight** or **Follow local time**. A sailboat crosses the lake as your focus session progresses.

<p align="center"><img src="docs/day-bar.png" width="224" alt="Compact island with a small daylight landscape beside the name"></p>
<p align="center">
  <img src="docs/focus-day.png" width="48%" alt="Daylight focus timer with 8 minutes and 15 seconds left">
  <img src="docs/focus-night.png" width="48%" alt="The same focus timer in moonlight">
</p>

</details>

## Try it

[Download the Windows installer with Kora Voice](https://github.com/Michael-M51/kora-island-windows/releases/latest). Run the setup file to install or update Kora Island.

For a portable build without Voice, follow these steps.

1. Open [Windows builds](https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml) while signed in to GitHub. Choose a successful run on `main`.
2. Download **Kora-Island-win-x64** under **Artifacts** and extract the entire ZIP.
3. Run `KoraIsland.exe`. Keep the other files alongside it. The portable build includes the .NET runtime.

Press **Ctrl+Alt+I** to show or hide the island. Hold the left mouse button on a tab, slide across the icons and release to open a panel. Right-click the tray icon for **Settings** or **Exit**. Choose which panels appear under **Settings → Modules**.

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
      <p>Click the <strong>song title or card</strong> to open your preferred player. Choose it under <strong>Settings → Modules → Music player</strong>.</p>
      <p>Click the rest of the header for Kora’s playback controls, source picker and timeline.</p>
      <img src="docs/music.png" width="100%" alt="Expanded player with a timeline, playback controls and synced lyrics">
    </td>
  </tr>
</table>

### Start a focus session

Start a 25-minute session in **Timers**. Both layouts show your progress, the next break and how many sessions you've completed. You can pause, add a minute or restart.

<p align="center">
  <img src="docs/plain-focus.png" width="48%" alt="Plain focus timer with large digits, a progress bar and a five-minute break next">
  <img src="docs/timers.png" width="48%" alt="The same focus controls with a boat on a moonlit lake">
</p>

For a quick countdown, type `1h30m` or `4:30`. You can run up to three timers at once. Preview the completion chime under **Settings → Modules → Module options**.

<p align="center">
  <img src="docs/countdown.png" width="224" alt="Compact island with a progress ring and 08:15 countdown below it">
</p>

The countdown follows the timer that finishes first. Hide the island and a running countdown stays on screen by itself. Click it to reopen **Timers**.

### Check the forecast

In **Weather**, drag sideways through the next 24 hours or vertically through the week. Flick to coast, then click to stop. The first of your saved places supplies the temperature beside the clock.

<p align="center">
  <img src="docs/plain-weather.png" width="48%" alt="Plain weather panel with Kyoto's current temperature and hourly forecast">
  <img src="docs/weather.png" width="48%" alt="Daylight weather panel showing Kyoto's hourly temperatures, rain chances and seven-day forecast">
</p>

### Save a clip or jot down a note

Pin a room number in **Clipboard** so you can paste it again after copying something else. Scroll through pins and recent clips together, or use the arrow keys from search. Use **Notes** for a longer list. Kora saves it on this PC as you type.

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
- **Voice** lets you dictate into another app or record a meeting with a local transcript when the optional engine is installed. Choose a punctuation profile in **Voice → General** or add custom words in **Voice → Output and text**.

See the [user guide](docs/GUIDE.md) for shortcuts, optional features, storage locations and removal instructions.

## Privacy and offline use

**Your voice stays on your PC.** Kora Voice transcribes microphone and meeting audio locally. Kora doesn't upload recordings or transcripts to a speech service. Translation also runs locally on the CPU. Kora has no hosted backend, analytics or account requirement.

Recordings and transcript history are stored on this PC. Notes are plain text. Clipboard history stays in memory unless you choose to save pins, which use Windows account encryption. Once you dictate into another app or copy text to the Windows clipboard, that app's settings and your Windows sync settings apply.

### What uses the network

| Feature | What Kora sends or downloads |
| --- | --- |
| Weather · on by default | Open-Meteo receives place searches and coordinates for forecasts. |
| Synced lyrics · on by default | LRCLIB receives the song title, artist and track length when available. |
| Voice and translation setup | Kora downloads the speech model you select and, if requested, the **1.33 GB** translation package. |
| Drop · off by default | Devices exchange files directly. Browser pairing uses unencrypted HTTP, so use it only on a trusted network. **Stop Drop** in the tray closes the listeners. |

**For offline use**, download the models you want first. Under **Settings → Modules**, turn off **Weather** and **Synced lyrics** and leave **Drop** off. Timers, notes, local media controls, clipboard history and installed voice and translation models work without an internet connection.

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
