# Using Kora Island

## The island and the tray

Hover over the top edge of the screen to bring down the island. Click to see the tabs for enabled modules. Press **Esc** to collapse it. The default delay after your pointer leaves an open island is five seconds. Set the delay to zero in **Settings → Behavior** to keep it open.

Use **Ctrl+Alt+I** to hide or show the island. In Settings you can record shortcuts for opening panels, changing brightness, muting the microphone and controlling playback. The tray menu lets you hide the island for 15 minutes, pause alerts, open settings, restart or exit. Closing the window hides it. Use **Exit** to quit.

## Music and files

Any player that publishes a Windows media session can appear here. Unavailable actions stay disabled. Swipe sideways or hold **Shift** while scrolling over the island to skip tracks. Scroll without Shift to adjust volume. Turning the volume up also unmutes it.

Drop files or folders onto the island to keep up to 64 references on the shelf. Drag them out to copy them, reveal them in Explorer or copy their paths. Refresh after moving or deleting an original.

## Timers and appearance

Start a countdown in **Timers**. A plain number means minutes. You can also type `90s`, `1h30m`, `4:30` or `1:00:00`. Use **All timers** to see your other countdowns during focus sessions. Only one focus or break session can be active at once. Running timers use the system clock, so changing it can change when they finish.

Choose Daylight, Moonlight, Follow local time or Off in **Settings → Appearance**. Automatic daylight runs from 6 AM to 6 PM. Liquid Glass samples the screen behind the island to draw its surface. Captures stay in memory. The island may disappear from screenshots and screen sharing while this effect is active.

## Weather and translation

Enable weather in **Settings → Modules**, then select up to eight places and your temperature unit in **Settings → Island → Weather**. The first place supplies the temperature beside the clock.

Under **Settings → Modules → Translation**, download the translator and enable it. Select text in another application and press **Ctrl+Alt+T**. Choose the target language, then **Copy** or **Replace**. Changing languages translates the original selection again. Clipboard history also offers translation on demand and an optional automatic mode. Review the result before replacing the original, especially for short phrases.

## Voice and file transfers

A build with Kora Voice offers dictation, searchable recordings and meeting capture. Choose a model in **Settings → Voice → Models**. Meeting capture can include both microphone input and PC audio. Review the recording retention settings under **Voice → Output and text**.

Enable **Drop** only on a trusted network. Browser pairing uses HTTP. LocalSend uses TLS, and Tailscale is optional. If Windows prompts for firewall access, limit it to private networks. Received files go to `Downloads\Kora` by default. Use **Stop Drop** in the tray to close the listeners.

Phone transfers, monitor brightness and accessory battery alerts depend on your network and hardware. See the [manual checklist](MANUAL_TESTS.md) for device tests.

## Companions

Companions is off by default. Enable it in **Settings > Modules**, then save changes. The **Pets** tab and **Companions** tray submenu appear only while it is enabled. Disabling it closes companion views and stops their activity while preserving the collection. Adopt a cat, dog, turtle or fish in **Adopt**. Each has three colors and can be named immediately. **Home** selects the companion and habitat, with naming and home assignment under **Name and home**. The same saved pet appears in its habitat, below the collapsed island, or as the single desktop visitor.

**Decorate** lets you select, place, move and remove objects in Cozy nook, Garden, Aquarium or Pond garden. Each home has starter decorations. Open the larger decorating view for more room, or pin the compact habitat to the desktop. Objects belong on compatible land or water. fish stay in water. Cats choose boxes and cushions, dogs investigate objects and fetch balls, turtles find leaves and basking rocks, and fish explore plants and arches. These discoveries appear once in **Moments** and unlock a few cosmetic decorations.

Choose **Visit** for a desktop outing. **Follow mouse** invites the selected land pet out and keeps it following slowly until disabled or returned home. Fish follow inside water. Pets pause before moving, stop beside the pointer, and stay in the configured area near the island. **Play for 30 sec** enables an optional species-specific activity and desktop petting or dragging. Exit Play with its button, Escape or **Return home**. Passive visitors and pinned habitats are designed to let clicks reach the application underneath.

**Options** provides Quiet, Balanced and Playful activity, Small/Medium/Large size, the allowed desktop area, automatic visits and separate sounds. The complete feature switch lives in Kora Settings. Automatic visits and sounds default off. **Hide for now** hides companion presentations until invited or shown again. The tray provides return-home and hide recovery actions. Reduced motion keeps a resting companion and disables roaming, following and Play movement. Dictation, recording, file dragging and fullscreen suppression take priority.

Bond grows through positive attention and never decreases while you are away. Feeding is a pleasant snack animation, with no hunger, illness, death, missed-day penalties or currency. Closing Kora does not punish a pet, and discovery/bond rewards are bounded rather than accumulating overnight.

The pets, scenery, decorations and journal cards are original pixel artwork. Sprites use a stable 32×32 cell and nearest-neighbor rendering. Physical destination pixels are snapped, with integer zoom where practical. The source recipe is `scripts/generate-companion-art.py`, which needs Python and Pillow only when regenerating the art. PNGs and the two short original WAV sounds are embedded into the published app. Runtime use needs neither Python nor an online service.

## Storage and removal

| Location | Contents |
| --- | --- |
| `%LOCALAPPDATA%\Kora\Island\` | Settings, file references, notes, timers, accessory reminders, companions and rotating logs. Treat these as readable files. |
| `clips.bin` and `drop-cert.bin` in the Island folder | Windows account encrypted pins and the Drop certificate. Device fingerprints and pairing token hashes are stored separately in `drop.json`. |
| `translator\` in the Island folder | The optional translation model and server. Remove them from Translation settings. |
| `%LOCALAPPDATA%\Kora\Voice\` | Voice settings, history, recordings and logs. Speech models use the shared Hugging Face cache. |

Recent unpinned clips and translations stay in memory. Companion saves keep a previous copy in `companions.json.backup`. An unsupported newer collection opens read-only.

For a portable build, turn off startup in Settings, exit from the tray and remove the application folder. For an installed build, use Windows **Settings → Apps**. Back up any notes, recordings or other data you want to keep before removing local data folders. Other applications may share the speech model cache.
