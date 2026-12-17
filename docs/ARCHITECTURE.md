# Architecture and behavior

## Design boundaries

`KoraIsland.Core` has no WPF, COM, WinRT, browser or network dependency. It owns settings normalization, local record storage, alert selection, mode precedence, file-reference data and physical-pixel placement calculations.

`KoraIsland.App` owns the UI and Windows adapters. Windows integration code is separated from the visual templates. The controller coordinates service snapshots, user actions, local persistence and state. Views handle platform UI gestures; the view model exposes display properties rather than invoking private application APIs.

`KoraIsland.Core.Tests` runs under .NET 10 without a Windows UI. `KoraIsland.Drop.Tests` uses loopback receivers. `KoraIsland.App.Tests` loads the real WPF resources and exercises the app with synthetic records and a temporary profile. Each suite runs with `dotnet run --project tests/<suite> -c Release`.

## Island state

Precedence is hidden/suppressed, explicit expanded interaction, hover preview, temporary compact alert, compact activity, idle. An active alert supplies the preview text while hovered. The full implementation is `IslandState.Mode`; check it before changing interactions. Opening a module clears passive preview. A new alert does not replace an expanded module.

Alerts are keyed, bounded and expire on a clock. A repeated volume event replaces the earlier volume alert rather than flooding a queue. Higher priorities interrupt lower ones; unexpired lower-priority alerts may reappear afterward. Action errors have priority 90, low battery 80, power changes 50 and volume 40. Pausing alerts hides and clears the queue and discards new alerts while paused.

The collapsed display chooses a current alert, otherwise media/activity. There is no continuous decorative spectrum or fabricated live data.

## Window and rendering

The overlay is one small transparent WPF window with a visible rounded surface. Width and height follow current state; a native rounded window region excludes corners outside that surface from the window region. Size transitions last approximately 210 milliseconds when motion is enabled. There is no screen-sized transparent interaction window.

Passive mode uses nonactivating native styles. Explicit clicks/shortcuts can activate controls. The tray and registered global shortcut provide recovery independently of hover. `SetWindowPos` places the actual HWND in the selected monitor's physical work area with converted offsets. Window/display/DPI messages trigger repositioning. Actual cross-application focus and click-through are release gates, not proven properties of the source.

Fullscreen suppression is a foreground-window geometry heuristic. It is not guaranteed to recognize every exclusive game, custom compositor, shell overlay or secure desktop. Explicit reveal has a short override to allow recovery.

## Integration scheduling

Core Audio supplies endpoint and volume callbacks. Media transport supplies session/playback/metadata/timeline events. Battery has a low-frequency fallback and power-message refresh. Foreground-window changes are coalesced before fullscreen evaluation.

The controller uses a one-second pulse for visible countdowns, playback position or synced lyrics, alerts, temporary hides and live translations. Other views use a 30-second fallback. The clock and meters schedule their own updates. The translation and transcription indicators animate only while visible with motion enabled.

Awaited media updates use lifecycle/version checks before committing results. Native callbacks are kept short and post to the WPF dispatcher. File inspection and JSON writes use worker tasks. Independent modules catch integration failures and expose unavailable states instead of fabricating content.

## Persistence

Settings, notes and shelf references are separate small JSON records under the per-user data directory. Writes use a unique temporary file, flush and replacement. The controller serializes snapshots and writes independent files separately. The notes debounce writes only the notes file. Reads limit file size and quarantine malformed, null or oversized records where possible. A failed read or failed quarantine protects the original file from writes until a successful reload. The same protection applies to unreadable encrypted pins. Restart Kora once the file is accessible again.

The shelf stores full paths, labels and refreshed availability in memory; persisted state contains paths only. It has a 64-reference limit, de-duplicates by Windows-style case-insensitive path comparison, keeps missing references explicit and permits reference removal without deleting the underlying file.

Set `KORA_ISLAND_DATA_DIR` to an absolute test directory for separate Island records and a separate instance. The voice engine still shares its normal data, so disable dictation for isolated UI tests.

## Kora Voice

Dictation runs in Kora Voice (`voice\KoraVoice.exe`, source in `engine/`), a separate headless process so a native speech-engine crash can never take the island down. `DictationService` starts it with `--kora-pipe <name>`; a running engine receives the same arguments through its single-instance handler. Kora creates two current-user-only named pipes with a random name: the engine writes state, mic levels, live words, final text, productivity totals, replies and forwarded events to `<name>`, and reads Kora's requests from `<name>-cmd`. Two one-way pipes, because Windows serializes all I/O on a synchronous handle.

Requests are `{"id":n,"m":method,"p":{…}}` with the engine's own snake_case names; `VoiceChannel` matches replies by id, times out after 10 seconds unless the work reports through events (downloads, meeting transcription), and fails pending requests when the engine disconnects. The engine only accepts methods on the allow-list in `engine/src-tauri/src/kora_bridge/dispatch.rs`. Neither side logs request or reply values: they can hold transcripts and custom words.

The Settings window's Voice pages read the engine's settings when shown and send each change at once; the engine validates and saves it in `%LOCALAPPDATA%\Kora\Voice`. The island's Voice tab pages through the engine's history and records meetings through the same channel. Shortcuts are recorded by the engine's own key listener, so side mouse buttons and modifier-only chords work.

Built-in voice transcripts are processed on this PC. Voice has no provider configuration, provider API key, or provider prompt. Custom words, word replacements, the Whisper prompt, filler removal and Chinese conversion are the local text tools. This applies to built-in voice processing; weather, lyrics, Drop, model downloads and the separate translator have their own behavior.

## Privacy and permissions

Kora has no account, hosted backend, telemetry or auto-update service. Dictation and meeting transcription run locally in Kora Voice. Translation uses a loopback connection to a local process. The app downloads speech models and the translation runtime and model on request. Weather and synced lyrics are enabled by default and can be disabled in Settings. See [network requests](../README.md#what-uses-the-network) and the Drop section below.

Local JSON is unencrypted. Shelf paths, notes, voice history and recordings are stored on this PC. Text passed to other apps or the Windows clipboard is subject to their own sync and storage settings.

Normal operation is `asInvoker`. Kora's own global keyboard integration is registered configurable shortcuts, not a key logger; Kora Voice listens for its configured dictation shortcuts, and for any key only while you record a new shortcut. Media and volume reads use Windows APIs. Default-device switching uses the undocumented interface described below. Startup is opt-in and reversible. The optional package requires a legitimate Windows signing/deployment path and does not change certificate trust automatically.

## Extensibility

Add another adapter only after identifying its actual capability and permission requirements. Make its disabled/unavailable state explicit. Keep module-specific failures local. Favor focused classes and tests rather than a plugin marketplace, cloud architecture or universal event framework. Preserve the portable core when working on packaged-only integrations.


## Timers, clipboard and controls

`TimerBoard` owns UTC deadlines and focus phases against an injectable `TimeProvider`. One dispatcher timer targets the next deadline. The preview and expanded Timers panel use the display pulse. The compact countdown schedules its own updates at the next change of second. It stays visible while a timer runs even when the island frame is hidden. Completion uses alert priority 85 and a tray notification when fullscreen suppression hides the island. Timer snapshots are saved serially in `timers.json` and drained before exit. A manual Windows clock change shifts running timers.

`ClipStore` separates recent entries from pins and bounds count and bytes. `ClipboardReader` keeps the Kora Voice owner guard and privacy markers before reading text, PNG/DIB or file lists. Image conversion runs on a worker and stale captures are discarded. `ClipboardHistory` still serves dictation transcripts. Clipboard replay sets a private marker, restores the previous foreground window and checks focus, modifier keys and elevation before injecting paste. Failed paste leaves a copy ready for manual paste. `ClipPinsStore` uses Windows account DPAPI encryption for optional pins, with serialized save/delete operations.

Translation runs on the PC through a second download. `TranslatorPackage` fetches the llama.cpp CPU server and the Index Translate 2B Q4_K_M GGUF from their publishers at pinned versions, resumes partial files and accepts only exact SHA-256 matches. `TranslatorServer` starts `llama-server.exe` on demand on 127.0.0.1 with a random port and per-start key, inside a kill-on-close job object, uses a 16,384-token context, disables GPU use and reasoning, streams completions and exits after ten idle minutes. Requests have a five-minute deadline and a 60-second stream-stall limit. The model uses its training-aligned Chinese translation prompt for all supported targets. The translate shortcut (`AppController.Selection`) reads the selection through UI Automation, or through Ctrl+C with the clipboard restored and the capture ignored, and shows a `LiveTranslation` card in the island's Preview mode the way dictation shows its pill. Clipboard history translates clips through a `TranslationBook`, newest first, one at a time. `TranslationGate` keeps links, paths, code, numbers and password-like text out; `LanguageDetector` names the language with fastText's lid.176.

Controls hosts sound, displays and accessories. The mixer reads Core Audio sessions only while Controls is visible and updates meters without replacing controls. DDC/CI work runs on a dedicated background thread. Writes coalesce by monitor and are followed by readback. WMI handles laptop panels. Unsupported displays expose an explanation. Bluetooth property and connection watchers join readings by container ID; Xbox reports use Gaming.Input. Missing battery data remains unknown, never zero. Low-battery latches persist separately from settings.

## Drop

`KoraIsland.Drop` is a headless ASP.NET Core library with loopback integration tests. The WPF service supplies eligible interface addresses, local storage and dispatcher callbacks for consent and received items. No listener starts while Drop is disabled. Network category changes are checked while enabled. The browser path uses a single-use QR pairing code and a persistent HttpOnly cookie; only token hashes are saved. Browser HTTP is unencrypted outside an encrypted network transport such as Tailscale.

LocalSend uses a persistent self-signed certificate and certificate fingerprints. A trusted sender must prove its advertised fingerprint before automatic consent. New senders prompt in the island. Streams have admission limits, deadlines and size checks, write temporary files, and move to unique safe destinations only after validation. Received files have Mark-of-the-Web. Offers belong to one paired phone and expire or revoke when their source changes. The app persists hashes and trusted fingerprints in `drop.json`, and DPAPI protects `drop-cert.bin`.

## Undocumented Windows interfaces

Default audio-device switching uses `IPolicyConfig`, which Windows does not document as a supported application API. Bluetooth battery readings use device property `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`, which is best-effort and device-dependent. Failures stay local to the feature. Neither interface implies that every device is supported.
