# Windows manual validation checklist

Things only a real Windows desktop can show. Tick an item after you've seen it work in the running app, and write down failures with steps to reproduce.

## Run record

- Date / tester:
- Commit or source archive hash:
- Windows edition / build:
- CPU architecture / SDK / runtime:
- Portable or packaged:
- Displays, resolutions, coordinates and scale factors:
- Audio devices / media applications:
- Battery present:
- Companion test profile / save copies:
- Capture method and result, if tested:

## Isolated companion review

Companion review can run beside the normal instance with a separate Island profile. `KORA_ISLAND_DATA_DIR` must be an absolute path; it redirects Island settings, notes, shelf, logs and companion records, and gives that profile a separate single-instance identity. It does not isolate Kora Voice, so disable dictation in the test profile before launch. Do not exercise Voice history, model downloads or dictation against this companion-only fixture.

From the repository root, create a disposable profile and launch the published application:

```powershell
$companionReviewPath = Join-Path $env:TEMP ('Kora-Companions-Review-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $companionReviewPath | Out-Null
@{
    DictationEnabled = $false
    CompanionsEnabled = $true
    WeatherEnabled = $false
    MediaEnabled = $false
    AudioEnabled = $false
    ClipboardEnabled = $false
    StartWithWindows = $false
    AlwaysPeek = $false
    ExpandedCloseSeconds = 0
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $companionReviewPath 'settings.json') -Encoding utf8
$env:KORA_ISLAND_DATA_DIR = $companionReviewPath
Start-Process -FilePath (Resolve-Path '.\artifacts\win-x64\KoraIsland.exe') -ArgumentList '--companions'
Remove-Item Env:\KORA_ISLAND_DATA_DIR
```

Keep the fixture path for restart tests. Close its instance through its tray before relaunching with the same environment value. Back up the fixture's `companions.json` and `.backup` before deliberately corrupting them. Use a separate profile for each unsupported-version or migration test. Keep test results in a local report and record which Windows version and display settings you used.

## Build and first launch

- [ ] Core regression runner exits zero; preserve its full output.
- [ ] Release WPF build and Windows x64 publish exit zero with reviewed warnings.
- [ ] Launch the published EXE with the entire output directory present.
- [ ] Launch as a standard user, not administrator.
- [ ] No startup registration is requested on first launch.
- [ ] Empty media states do not display fictional data.
- [ ] Tray icon appears; opening settings works.
- [ ] Launch a second copy; the existing instance is shown without a second island/process remaining.
- [ ] No network access is required for local media controls, volume or shelf behavior.

## Overlay, input and focus

- [ ] Type continuously in Notepad while media and volume events arrive. Input stays in Notepad.
- [ ] Hover preview appears after the configured delay and collapses without repeated flickering.
- [ ] Click the pill, each tab, media buttons and sliders; explicit interaction works.
- [ ] Click another application immediately outside every rounded corner; that application receives the click.
- [ ] Click below a collapsed pill where the expanded panel used to be; input reaches the other application.
- [ ] Escape closes the expanded panel when focused and restores usable prior-app focus.
- [ ] The source selector remains usable across its popup boundary and does not trigger collapse mid-selection.
- [ ] The settings window and its dialogs remain open and usable when the pointer leaves the island.
- [ ] Settings: drag by the top strip, snap to a screen edge, resize from every edge, double-click the top strip to maximize and back. Maximized, nothing is cut off at the edges.
- [ ] Settings: minimize with its own button, then reopen from the tray; the window comes back restored.
- [ ] Settings in Liquid Glass with Windows transparency on: frosted glass while active, solid dark when another window is active, and no Windows title bar or caption buttons behind Kora's. With transparency off, and in the other themes, the window is solid. In glass, Win+Down, Win+Up and clicking the taskbar button still minimize and restore it (the window has no system menu there, so Alt+Space does nothing).
- [ ] Settings: clicking a switch row's text flips the switch; Tab reaches every control and skips the rows themselves.
- [ ] Settings: each Advanced row opens its page with the sidebar item still lit; the back link and the mouse's back button return to the parent page. A bad number on an Advanced page, saved from another page, jumps to that page and focuses the box.
- [ ] Appearance: the preview follows the surface, accent, animation and every Advanced color before saving; Cancel leaves the island as it was. Save applies the same look to the island and this window.
- [ ] Each accent animation (Breathing, Heartbeat, Shimmer, Aurora, Chroma, Rainbow) moves on the island, its live bars and this window; Speed and Strength change it; Reduce motion stops it; it pauses over a fullscreen app (Task Manager shows Kora's CPU near idle).
- [ ] Advanced colors: a changed color survives switching surface; untouched ones take the new surface's colors; #AARRGGBB sees through; Reset all colors restores the surface's own colors and keeps the accent.
- [ ] Liquid Glass: Advanced colors shows Glass tint only for this surface. Picking or typing a tint changes the preview; Save recolors the live glass in collapsed, preview and expanded modes. Alpha reduces tint strength. Reopening settings and restarting keep the color; the row's reset and Reset all colors restore the default. With Windows transparency off, Background still controls the solid surface.
- [ ] Tray menus do not disappear unexpectedly or leave the island permanently inactive.
- [ ] The passive island is absent from taskbar/normal Alt+Tab navigation as intended.
- [ ] Hide, 15-minute hide, and Ctrl+Alt+I work; the tray can always recover it.
- [ ] A conflicting shortcut yields an error without silently losing the previous shortcut.
- [ ] Window close hides; tray Exit terminates the app and releases the shortcut/tray icon.
- [ ] Tray Restart saves settings, notes and shelf references, then reopens one island with one tray icon; shortcuts work and Kora Voice reconnects.

## Displays, DPI and fullscreen

- [ ] Test at 100%, 125%, 150% and 200% display scale where available.
- [ ] Move between two differently scaled displays through Settings.
- [ ] Test a monitor to the left of or above the primary display (negative coordinates).
- [ ] Change primary display while running.
- [ ] Disconnect the selected monitor; the island returns to a visible usable display.
- [ ] Change resolution/scale while expanded and collapsed.
- [ ] Large Windows text scaling does not clip essential actions; record required layout changes.
- [ ] Offsets are clamped to the selected work area, including alternate taskbar positions.
- [ ] A maximized nonfullscreen window is not incorrectly treated as fullscreen.
- [ ] Fullscreen video and a borderless fullscreen application hide the island when enabled.
- [ ] An unrelated fullscreen app on another monitor does not unnecessarily hide it.
- [ ] Explicit reveal temporarily overrides suppression; it later returns to automatic behavior.
- [ ] Exclusive fullscreen and protected/secure desktop behavior are reported, not assumed.

## Media

- [ ] A compatible local player supplies title, source and playback state.
- [ ] A compatible browser session works without app-specific credentials.
- [ ] Long song and video titles scroll slowly through their full text in the pill, hover preview and Music tab, with a pause at each end. The header clock stays centered with either clock format, at every island width, as titles, weather, mic dot and controls change. The title stays clipped to its own column beside it.
- [ ] Short titles stay still. A new title or resized island restarts scrolling from the beginning; hidden titles stop animating. Reduce motion, including the Windows animation setting, keeps titles trimmed with an ellipsis and the full title in a tooltip.
- [ ] Play/pause, previous and next change the actual player.
- [ ] Unsupported commands are disabled or report a declined action.
- [ ] Seek works on seekable media and is unavailable when no valid timeline exists.
- [ ] Timeline moves sensibly while playing and does not drift while paused.
- [ ] Two simultaneous sessions can be selected; automatic mode follows Windows' current session.
- [ ] Selected session closing does not leave stale controls or artwork.
- [ ] Rapid track changes with delayed artwork do not apply an old cover to a new track.
- [ ] Missing/corrupt/oversized artwork uses the fallback and does not crash.
- [ ] Disable/re-enable media and reconnect from settings without duplicate subscriptions.
- [ ] Slider thumb drag, track click, keyboard adjustment and release outside the window all commit correctly.

## Sound and battery

- [ ] Keyboard volume keys continue their normal Windows function.
- [ ] External volume and mute changes are reflected without stealing focus.
- [ ] The volume alert names the active default endpoint.
- [ ] Change default output device; the level bars and volume alerts follow it.
- [ ] Disconnect/reconnect an audio endpoint; controls recover without a crash.
- [ ] Repeat device switches and module enable/disable while observing handles/memory.
- [ ] Native Windows volume flyout coexistence is documented accurately.
- [ ] The mute-microphone shortcut mutes and unmutes the default microphones and shows an alert.
- [ ] On a laptop, percentage and charging state match Windows.
- [ ] Power-connection and low-battery alerts respect preferences and do not repeatedly spam.
- [ ] On a desktop without a battery, no fictional battery meter appears.

## Alerts and persistence

- [ ] A low-battery alert outranks a volume alert, and lower-priority activity returns afterward.
- [ ] Expanded interaction is not replaced by an unrelated alert panel.
- [ ] Pause alerts hides current alerts and discards new ones until resumed.
- [ ] Malformed/null/oversized settings records recover to defaults and retain a quarantine copy when possible.
- [ ] Settings survive restart and settings reset does not delete shelf originals or notes.
- [ ] An unwritable data path yields a useful error instead of pretending to save.

## File shelf

- [ ] Drag files, multiple files and folders from Explorer onto the island.
- [ ] Duplicate references are not added twice.
- [ ] 64-reference limit is enforced and excessive input is reported.
- [ ] Select multiple entries and drag to another application; the originals remain intact.
- [ ] Cancel a drag; no accidental move or deletion occurs.
- [ ] Remove one entry and clear all entries; inspect originals to prove they remain.
- [ ] Reveal in Explorer and copy path(s), including spaces, Unicode and long paths.
- [ ] Move/delete originals elsewhere and refresh; missing entries are explicitly marked.
- [ ] Inaccessible/disconnected network locations do not block the WPF UI thread.
- [ ] Remove or clear entries while a refresh is running; removed entries are not resurrected.
- [ ] Turn off shelf persistence and restart; references are not retained.
- [ ] No file is opened/executed merely by dropping it onto the island.

## Kora Voice

- [ ] Fresh profile: on first launch with no model downloaded, Settings opens at Voice > Models.
- [ ] Download a model: the progress bar moves, Cancel stops it, a finished download becomes the model in use.
- [ ] Upgrade over 0.2: settings, history, recordings and custom sounds carry over from the old voice data folder; recordings play; the old folder is unchanged; the install folder no longer has the old engine folder.
- [ ] Record a new dictation shortcut, a modifier-only shortcut (right Alt) and a side mouse button; each triggers dictation; Escape or clicking away cancels recording and keeps the old one.
- [ ] With smart mouse and push to talk enabled, tap the side button for Back or Forward, then hold and release it to dictate. Press it again as the text pastes. Also try holding Ctrl, pressing the side button, releasing Ctrl, then releasing the button. Verify left and right clicks work immediately in another window and the next hold still dictates.
- [ ] Push to talk and toggle both paste into the app that had focus, with and without the island open.
- [ ] Change microphone, channel and gain while idle and between dictations; the next dictation uses them.
- [ ] Words to recognize and replacements apply to the next dictation.
- [ ] History: search, starred filter, play a recording, star, copy, retry and delete; a new dictation appears at the top without reopening the tab.
- [ ] Meeting: start, speak and play audio, see the live transcript, stop and save; the meeting appears in History.
- [ ] Exit Kora while idle and while dictating: the engine keeps no microphone open afterwards and the next Kora start reconnects.
- [ ] Kill the engine in Task Manager: Kora shows it reconnecting and starts it again within about 15 seconds.
- [ ] Task Manager, the install folder and Settings > Apps show only Kora Island and Kora Voice names.

### Voice upgrade from provider processing

Use a disposable test profile with a provider, key, prompt and polish shortcut configured before upgrading.

- [ ] Load the upgraded profile and confirm the saved settings contain no provider data or retired shortcut binding. Confirm custom words, replacements and the selected language remain.
- [ ] Press the retired polish shortcut and confirm it does nothing. Confirm the old CLI flag --toggle-post-process is rejected.
- [ ] Open an old polished history entry and confirm its stored text and recording still open.
- [ ] Retry an old cloud-marked history entry and confirm recognition and text cleanup run locally.

## Companions: collection, homes and artwork

- [ ] With default or older application settings, no Pets tab, companion tray submenu or pet window appears. Launching with `--companions` does not bypass the disabled setting.
- [ ] Enable Companions in Settings > Modules > Module options and save. Pets and the companion tray submenu appear. Canceling settings does not change the saved opt-in.
- [ ] Disable from Settings while a visitor/Play or larger editor is open. Companion views close, rendering and cursor polling stop, input returns to passive, and the island switches to a utility module. Re-enable and restart; pets, layouts, bond and Moments remain.
- [ ] Open Pets from the island and Companions from the tray. Home, Adopt, Decorate, Moments and Options all perform their labeled actions without a forced adoption modal.
- [ ] Adopt each of cat, dog, turtle and fish immediately, choosing each of its three colors. Name and rename pets, select one, and assign it to a compatible habitat.
- [ ] Inspect Cozy nook, Garden, Aquarium and Pond garden at native desktop size. Each has an appealing distinct pixel scene and at least three starter objects.
- [ ] Check every species at Small, Medium and Large, beside the collapsed island, in a home and on the desktop where supported. Silhouettes, faces and pixel edges remain readable; no blur or clipped head/tail appears.
- [ ] Observe idle, notice, walk, short trot/swim, interaction, settling and rest. Feet retain their baseline and settling holds its last pose. Cat loaf/stretch/pounce, dog tilt/carry/hop/rest-circle, turtle peek/neck/bask and fish fin-turn/glide remain restrained.
- [ ] Compare art at 100%, 125%, 150% and 200% where available, recording actual display DPI. Check frame edges while moving slowly and while stationary; no changing sprite bounds or sampling shimmer appears.
- [ ] Several adopted pets share a home. Switching selected pet, expanded/collapsed views, pinning and desktop visits preserves names, colors, bond, favorites and discoveries without duplicate pets.
- [ ] Place, select, move and remove decorations by pointer and keyboard. Arrow keys move selection, Delete removes it and Escape cancels placement; visible outlines/ghosts and feedback match valid or rejected placement.
- [ ] In the larger decorator, coordinate entry and Set position work. Out-of-bounds, overlapping, wrong-habitat and wrong-surface placements are rejected without changing the saved layout.
- [ ] Change tabs, collapse and reopen while decorating. Selection/placement state remains sensible; no duplicate editor subscriptions or missing scene occurs.
- [ ] Verify cats/dogs stay on dry areas, fish remain in water and turtles use supported land/water and basking spots. Try a cat on the Aquarium ledge with fish below.
- [ ] Pin and unpin each habitat. The compact desktop home shares the same objects and pets; moving objects in either decorator updates it.
- [ ] Observe actual object interactions for every species. Record box, fetch, basking-rock and arch discoveries, plus other available moments. Repeating one does not add duplicate journal entries or unlocks.
- [ ] Restart after discoveries. Journal illustrations, dates, unlocked decorations, bond and object layouts remain. No overnight/absence penalty or unexpected pet removal occurs.

## Companions: desktop, play and utility priority

- [ ] With automatic visits off, pets remain at home until Visit or Follow mouse invites one. Inviting another land pet returns the previous visitor; only one visitor exists.
- [ ] Enable Follow mouse on cat, dog and turtle. The pet looks first, reacts after a small delay, accelerates smoothly, trails slowly with clearance and stops without oscillating. A long pointer distance does not cause a high-speed chase or teleport.
- [ ] Follow a stopped pointer, make a large cursor jump, move out of the allowed area and move to another monitor. Pets pause or wait within the configured work-area region, away from taskbars and utility controls.
- [ ] Follow mouse on fish operates inside water in a visible home/pinned habitat. Return home turns following off for every species.
- [ ] Test Quiet, Balanced and Playful. Quiet rests more and prevents spontaneous visits; Balanced/Playful curiosity has noticeable cooldowns and sometimes only looks. Explicit follow stays an independent choice.
- [ ] Enable automatic visits and observe a full cooldown and visit/return cycle. Record timing rather than advancing the system clock. Visits remain short; no return interrupts explicit follow unexpectedly.
- [ ] Open Notepad or another application under the visitor. In passive mode, click directly through the visible pet and pinned habitat, including while following. Verify the underlying application receives each click and retains keyboard focus.
- [ ] Enter Play explicitly. Cat yarn, dog fetch, turtle leaf route and fish bubble activity last at most about 30 seconds and can exit early. Petting and dragging are accepted only during Play; target guidance works in a habitat.
- [ ] Exit Play through its button, Escape, Return home and the tray action. Native click-through returns, mouse capture is released and unrelated application focus remains usable.
- [ ] Return home, Hide for now, feature off/on, Show companions again and tray recovery work. Hiding/disablement stops visible rendering and cursor polling; reopening restores the saved collection.
- [ ] Set the allowed area smaller/larger, switch monitor, rearrange displays, remove a monitor, sleep/resume and restart. A pet never appears on an inaccessible desktop or crosses the permitted region to chase.
- [ ] Enable Reduced motion in Kora, then test the Windows animation preference. Roaming, follow, bouncing, cursor chasing and Play movement stop; a resting pet and useful controls remain, with disabled motion controls explained.
- [ ] In the normal Voice-enabled profile, start dictation/recording and drag files while a pet visits or plays. Utility activity takes priority and companion sounds stop. Check fullscreen video and borderless fullscreen suppression independently.
- [ ] Companion sounds default off independently of application audio. Enable them and check that greeting/discovery sounds are brief, restrained, rate-limited and silent during recording.
- [ ] Test capture exclusion with each available capture method and name the tool/API used. Record success/failure separately for visitor, pinned home and island. A successful display-affinity request alone does not prove exclusion from every sharing tool.
- [ ] Use all companion controls by keyboard and inspect accessible names/focus in Dark, OLED, Stone and Liquid Glass with contrasting/custom accents. Essential actions and status text remain readable at large text scaling.

## Companions: saves, shutdown and resource use

- [ ] Change collection/layout/options repeatedly, then exit and restart. Inspect versioned `companions.json` and recoverable `companions.json.backup`; no half-written JSON or lost final changes occur.
- [ ] In separate fixtures, damage the current save with a valid backup, damage both files, load an unsupported newer version and add unknown species/content IDs. Files are preserved, recovery/read-only messages are accurate, and unknown records are not silently removed.
- [ ] Migrate earlier `pets.json`/`companions-v0.json` fixtures, including older species/color fields. Pet identities, names and colors survive and original legacy files remain untouched.
- [ ] Make the fixture data path unwritable. A useful save error appears; no control reports a successful save that did not reach disk.
- [ ] Repeat pinning, Play, visits, hiding, display changes and restart. No extra HWNDs, timers, orphan processes, stale input capture or tray icons remain after orderly exit.
- [ ] Measure CPU, working set and handles for equal-duration samples with companions disabled, visible resting, following, pinned and hidden. Record hardware, sample length and actual numbers; check growth after repeated sessions.
- [ ] Publish to a clean output directory and launch without Python or network access. All four species/colorways, habitats, decoration sprites, journal cards and optional sounds load from the published resources.

## Packaged build only

- [ ] MakeAppx accepts the manifest without skipping validation.
- [ ] Verify signing identity/trust and install only in an authorized test environment.
- [ ] Confirm the executable actually has the intended package identity/capabilities.

## Startup, shutdown, accessibility and performance

- [ ] Startup is opt-in, uses the correct portable/packaged path, and is reversible.
- [ ] Repeated starts, settings opens and exits leave no orphan process, callback, tray icon or shortcut.
- [ ] Test logoff/shutdown in addition to tray exit; note any persistence differences.
- [ ] Navigate with the keyboard; essential actions expose names to a screen reader.
- [ ] Dark, OLED, Stone and Liquid Glass, with each accent, keep readable labels and focus states.
- [ ] Liquid Glass bends what's behind the island, darkens over a white page, and leaves the island out of a screenshot.
- [ ] Each glow effect animates, and pauses over a fullscreen video and with Reduce motion.
- [ ] Reduced motion removes width/height animations; Windows animation preference is respected.
- [ ] Measure CPU and memory in Task Manager for five minutes each: collapsed, playing media, expanded, and Liquid Glass open over a still and a scrolling page.
- [ ] Check for growth after repeated sessions/device changes and artwork loading.

## Result summary

Executed items / passed items / failed items / not tested:

Reproduction steps for each failure:

Artifacts attached (build logs, profiler output, screenshots, recordings):

Configurations not tested:

## October 2 modules

Use `KORA_ISLAND_DATA_DIR` with an absolute scratch folder. Set `DictationEnabled` false unless testing Voice.

- [ ] At 380 px, enable every module and confirm ten tabs fit through horizontal scrolling, mouse wheel and selected-tab reveal. Disable the selected module and confirm it falls back to Music or Notes.
- [ ] Create three timers using minutes, units and clock formats. Pause, resume, add/remove time, restart and remove. Reject a fourth timer and invalid input. Verify the last-timer shortcut.
- [ ] Turn on Behavior → Keep the bar showing: the island rests as the bar at the top edge, returns to it after closing, and shrinks to the notch (or hides) over a fullscreen app. Assign Shortcuts → Minimize to the notch: pressing it tucks the bar into the notch, hovering still drops it down, pressing again brings the bar back.
- [ ] Turn on Appearance → Equalizer: bars hang from the bottom edge of the resting bar and the notch and move with any sound (music, video, games), fall flat when nothing plays or the output is muted, and hide while the island is hovered open or opened. Play a song quietly, then loudly: quiet moves the bars gently and lower; loud fills them out without every bar sitting at the top. Switch the default output device mid-song and the bars follow within a couple of seconds. Theme follows the accent (and its animation); Album art fades between the cover's two main colors, changes with the song, and falls back to the accent with no cover; Custom fades left to right between the two picked colors, and an invalid color is refused on Save. Clicks on the desktop just under the island, between the bars, still reach the app below.
- [ ] Finish a timer from the resting notch and in a borderless fullscreen app. Check sound on/off and the Windows notification. Sleep across a deadline and restart after expiry; recover once without repeated stale sounds.
- [ ] Complete four focus sessions. Start each next phase explicitly and verify the long break.
- [ ] Copy rich text, a transparent screenshot and Explorer files. Search/filter, use keyboard selection, paste and plain paste, pin/unpin, clear recent and clear all. Private clipboard formats and Kora Voice output must be skipped.
- [ ] Translation: use the separate Index Translate 2B Q4_K_M package (1.33 GB total, CPU-only, reasoning off). In Settings > Modules > Translation press Download, cancel halfway, download again (it resumes) and confirm Ctrl+Alt+T is set. Disconnect the network mid-download for a clear message. With the translator ready, select Spanish text in Edge, Word, Notepad and a terminal and press the shortcut: the card shows the languages and stages, streams the words, then Copy and Replace. Replace pastes over the selection; Copy leaves the translation on the clipboard. In an app without UI Automation the clipboard comes back unchanged and Clipboard history gains nothing. Press with nothing selected, with English selected and with 7,000 characters for the three messages. Confirm the card stays while hovered and leaves 30 s after finishing. Translate a clip with its button; turn on Translate as you copy and copy foreign text, a URL, a password-like string and English (only the foreign text translates). Check Task Manager: one `llama-server.exe` while translating, none ten minutes later, none after Kora is ended from Task Manager. Remove frees the folder; uninstalling deletes it. Use disposable data; leave the keyboard/mouse idle for desktop acceptance.
- [ ] Enable kept pins, restart and verify only pins return. Disable kept pins and confirm `clips.bin` is removed after pending writes finish. An administrator target must fall back to manual paste.
- [ ] Switch output/input devices, calls defaults, favorite cycling, master/input volume and per-app mute/volume. Open a new audio app while Controls is visible; close Controls and confirm meter polling stops.
- [ ] Enable monitor brightness and identify each screen. Change brightness, link displays, use keyboard shortcuts over each monitor, then hotplug and sleep/resume. Unsupported and HDR-blocked controls must explain the limitation.
- [ ] Compare accessory percentages with Windows. Disconnect without showing 0%. Verify one reminder per discharge, restart/reconnect latch persistence, charging rearm, custom names and hidden-device restore. Disable the feature and confirm updates stop.
- [ ] Pair iPhone Safari and Android Chrome by QR. Send text, links, ten photos and a 2 GB file, then compare hashes. Offer files and image clips back to each phone. Cancel a transfer, disconnect and revoke the phone.
- [ ] Use LocalSend on iOS/Android for discovery, consent, send, receive, cancel, busy and timeout. Trusted-device automatic acceptance must require its certificate proof. Confirm HTTP peers are visibly identified before sending.
- [ ] Test private/public network changes, unplugging, VPN on/off, and optional Tailscale. Stop Drop from the tray and confirm listener ports close. Perform firewall repair only through its explicit button.
- [ ] Verify received files carry Mark-of-the-Web without opening an untrusted executable.

Accessory support list: connected battery percentages remain untested. The paired Xbox Wireless Controller was observed while disconnected, with battery unknown. DDC write support and laptop WMI support remain untested until recorded otherwise in the feature report.
