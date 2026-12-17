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

**Windows 11 x64 · Experimental · Unsigned**

## Try it

1. Open [Windows builds](https://github.com/Michael-M51/kora-island-windows/actions/workflows/windows-build.yml) while signed in to GitHub. Choose a successful run on `main`.
2. Download **Kora-Island-win-x64** under **Artifacts** and extract the entire ZIP.
3. Run `KoraIsland.exe`. Keep the other files alongside it. The portable build includes the .NET runtime.

Press **Ctrl+Alt+I** to show or hide the island. Right-click its tray icon for **Settings** or **Exit**. Choose which panels appear under **Settings → Modules**.

The portable CI build leaves out Kora Voice. Translation is a separate download available in Settings.

## What you can do

| Panel | Try this |
| --- | --- |
| Music and controls | Change tracks, scroll over the island to adjust volume, or switch audio outputs. |
| Timers | Run up to three countdowns. Type `1h30m` or `4:30`, or start a focus session with breaks. |
| Files and notes | Drop a folder onto the shelf, drag it back out later, or jot down a note. Removing a shelf item leaves the original alone. |
| Clipboard and translation | Search clips and pin favorites. Enable translation, select text and press **Ctrl+Alt+T** to translate into one of 20 languages. |
| Drop | Pair a phone by QR code or transfer files with LocalSend on a trusted network. |
| Voice | With the optional engine installed, dictate into another app or record a meeting with a local transcript. |
| Weather and pets | Check the next 24 hours, switch between daylight and moonlight, or adopt a pixel cat, dog, turtle or fish. |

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
