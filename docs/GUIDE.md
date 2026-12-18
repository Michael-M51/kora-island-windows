# Using Kora Island

## The island and the tray

Hold the left mouse button on a module icon, slide to another icon and release to open it. Release outside the row to cancel. Drag the hourly forecast sideways, or drag vertically through Weather, Clipboard, Drop and Controls. A quick flick keeps moving briefly. Click to stop it or turn on reduced motion for direct dragging without momentum.

Hover over the top edge of the screen to bring down the island. Click to see the tabs for enabled modules. Press **Esc** to collapse it. The default delay after your pointer leaves an open island is five seconds. Set the delay to zero in **Settings → Behavior** to keep it open.

Use **Ctrl+Alt+I** to hide or show the island. In Settings you can record shortcuts for opening panels, changing brightness, muting the microphone and controlling playback. The tray menu lets you hide the island for 15 minutes, pause alerts, open settings, restart or exit. Closing the window hides it. Use **Exit** to quit.

## Music and files

Click a song title or its highlighted card to open your preferred player. **Settings → Modules → Music player** defaults to the app that owns the selected Windows media session. You can pick Spotify, Windows Media Player, Apple Music on the web or YouTube Music on the web, or use **Browse** to choose a local application. Select **Save changes**. Opening another player leaves playback on the original source.

Click the header outside the title to open Kora’s controls. The source picker determines which session the playback controls operate.

Any player that publishes a Windows media session can appear here. Unavailable actions stay disabled. Swipe sideways or hold **Shift** while scrolling over the island to skip tracks. Scroll without Shift to adjust volume. Turning the volume up also unmutes it.

Drop files or folders onto the island to keep up to 64 references on the shelf. Drag them out to copy them, reveal them in Explorer or copy their paths. Refresh after moving or deleting an original.

## Clipboard history

Scroll over a clip or its buttons to move between pinned and recent items. From the search box, press **Down** for the first result or **Up** for the last. Use **Page Down** and **Page Up** for longer lists. On a selected clip, **Enter** pastes, **Ctrl+C** copies and **Ctrl+P** pins or unpins.

## Timers and appearance

In **Settings → Modules → Module options**, select **Preview chime** to hear the two notes. Switch off **Chime when a timer ends** to keep visual alerts without the chime. Timers that finish together play one chime.

Start a countdown in **Timers**. A plain number means minutes. You can also type `90s`, `1h30m`, `4:30` or `1:00:00`. Use **All timers** to see your other countdowns during focus sessions. Only one focus or break session can be active at once. Running timers use the system clock, so changing it can change when they finish.

For a plain island, go to **Settings → Appearance**, switch off **Show landscape artwork** and select **Save changes**. This hides the tree and lake, including in the hover preview, music player, forecast and focus timer. Your focus session keeps running. [See the switch](appearance.png).

With artwork on, choose **Daylight**, **Moonlight** or **Follow local time** under **Lighting**. Automatic daylight runs from 6 AM to 6 PM.

Liquid Glass samples the screen behind the island to draw its surface. Captures stay in memory. The island may disappear from screenshots and screen sharing while this effect is active.

## Weather and translation

Enable weather in **Settings → Modules**, then select up to eight places and your temperature unit in **Settings → Island → Weather**. The first place supplies the temperature beside the clock. Windows location is optional and appears after your saved cities.

Under **Settings → Modules → Translation**, download the translator and enable it. Select text in another application and press **Ctrl+Alt+T**. Choose the target language, then **Copy** or **Replace**. Changing languages translates the original selection again. Clipboard history also offers translation on demand and an optional automatic mode. Review the result before replacing the original, especially for short phrases.

## Voice and file transfers

A build with Kora Voice offers dictation, searchable recordings and meeting capture. Choose a model in **Settings → Voice → Models**. After the download, speech recognition runs offline on your PC. Meeting capture can include both microphone input and PC audio. Review the recording retention settings under **Voice → Output and text**. See [privacy and offline use](../README.md#privacy-and-offline-use) for network settings.

In **Settings → Voice → General → Writing style**, choose a dictation profile. **Standard** follows the model. **Formal** adds sentence punctuation without adding exclamations for louder speech. **Business casual** allows that emphasis. **Informal** drops the final period, and **Casual** uses lowercase with minimal punctuation. These profiles format the words you say. The separate Whisper style prompt stays in place when you switch.

**To dictate a symbol**, say its English name on its own. Try “plus or minus” for `±`, “square root” for `√` or “squared” for `²`. You can also say “x squared” for `x²` or “square root of nine” for `√9`. In a sentence, say “Alt code” before the name, as in “Use Alt code pi here” for “Use π here”. No number pad is needed.

In **Voice → Output and text → Custom words**, enter a name or phrase and press **Enter**. Paste multiple entries separated by commas or line breaks to add them together. Click a saved spelling to edit it or **×** to remove it. Under **Replacements**, leave the second box blank to omit a phrase from dictation.

The history setting **Keep indefinitely** retains unstarred dictations and their recordings. Choose **Use dictation limit** to keep only a specified count, or select a time period. Cleanup runs on startup or when saving a recording. Starred items are kept.

Enable **Drop** only on a trusted network. Browser pairing uses HTTP. LocalSend uses TLS, and Tailscale is optional. If Windows prompts for firewall access, limit it to private networks. Received files go to `Downloads\Kora` by default. Use **Stop Drop** in the tray to close the listeners.

Phone transfers, monitor brightness and accessory battery alerts depend on your network and hardware. See the [manual checklist](MANUAL_TESTS.md) for device tests.

## Storage and removal

| Location | Contents |
| --- | --- |
| `%LOCALAPPDATA%\Kora\Island\` | Settings, file references, notes, timers, accessory reminders and rotating logs. Treat these as readable files. |
| `clips.bin` and `drop-cert.bin` in the Island folder | Windows account encrypted pins and the Drop certificate. Device fingerprints and pairing token hashes are stored separately in `drop.json`. |
| `translator\` in the Island folder | The optional translation model and server. Remove them from Translation settings. |
| `%LOCALAPPDATA%\Kora\Voice\` | Voice settings, history, recordings and logs. Speech models use the shared Hugging Face cache. |

Recent unpinned clips and translations stay in memory.

For a portable build, turn off startup in Settings, exit from the tray and remove the application folder. For an installed build, use Windows **Settings → Apps**. Back up any notes, recordings or other data you want to keep before removing local data folders. Other applications may share the speech model cache.
