//! Dual-role side mouse button activation.
//!
//! Kora keys deliberately consumes registered shortcuts. That is desirable for
//! keyboard chords, but binding push-to-talk to `MouseX1` also removes Browser
//! Back everywhere. On Windows we delay the transcription press briefly: a
//! release before the threshold replays Back/Forward to the foreground window;
//! a hold dispatches the normal push-to-talk press and release.

use crate::settings::AppSettings;
use log::{debug, warn};
use once_cell::sync::Lazy;
use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Mutex;
use std::time::Duration;
use tauri::AppHandle;

use super::handler::dispatch_shortcut_event;

const MIN_HOLD_MS: u64 = 100;
const MAX_HOLD_MS: u64 = 1_500;
const FAPPCOMMAND_MOUSE_FLAG: usize = 0x8000;

fn pack_app_command_lparam(command: usize) -> isize {
    // WM_APPCOMMAND stores the originating device and command in the high
    // word; the low word is the generating key-state field.
    ((command | FAPPCOMMAND_MOUSE_FLAG) << 16) as isize
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum SideButton {
    Back,
    Forward,
}

#[derive(Clone, Copy, Debug)]
struct ActivePress {
    generation: u64,
    activated: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum ReleaseAction {
    Navigate(SideButton),
    StopRecording,
    Ignore,
}

#[derive(Default)]
struct PressTracker {
    active: HashMap<String, ActivePress>,
}

impl PressTracker {
    fn contains(&self, binding_id: &str) -> bool {
        self.active.contains_key(binding_id)
    }

    fn press(&mut self, binding_id: &str, generation: u64) -> bool {
        if self.active.contains_key(binding_id) {
            return false;
        }
        self.active.insert(
            binding_id.to_string(),
            ActivePress {
                generation,
                activated: false,
            },
        );
        true
    }

    fn activate(&mut self, binding_id: &str, generation: u64) -> bool {
        let Some(active) = self.active.get_mut(binding_id) else {
            return false;
        };
        if active.generation != generation || active.activated {
            return false;
        }
        active.activated = true;
        true
    }

    fn release(&mut self, binding_id: &str, button: SideButton) -> ReleaseAction {
        match self.active.remove(binding_id) {
            Some(active) if active.activated => ReleaseAction::StopRecording,
            Some(_) => ReleaseAction::Navigate(button),
            None => ReleaseAction::Ignore,
        }
    }
}

static NEXT_GENERATION: AtomicU64 = AtomicU64::new(1);
static PRESSES: Lazy<Mutex<PressTracker>> = Lazy::new(|| Mutex::new(PressTracker::default()));

fn bare_side_button(hotkey: &str) -> Option<SideButton> {
    match hotkey.trim().to_ascii_lowercase().as_str() {
        "mousex1" | "mouse4" | "back" | "xbutton1" => Some(SideButton::Back),
        "mousex2" | "mouse5" | "forward" | "xbutton2" => Some(SideButton::Forward),
        _ => None,
    }
}

/// Returns true when the event belongs to the smart-mouse state machine.
pub(super) fn maybe_handle(
    app: &AppHandle,
    binding_id: &str,
    hotkey_string: &str,
    is_pressed: bool,
    settings: &AppSettings,
) -> bool {
    #[cfg(not(target_os = "windows"))]
    let _ = (app, binding_id, hotkey_string, is_pressed, settings);

    #[cfg(not(target_os = "windows"))]
    return false;

    #[cfg(target_os = "windows")]
    {
        let Some(button) = bare_side_button(hotkey_string) else {
            return false;
        };

        let configured =
            settings.smart_mouse_button && settings.push_to_talk && binding_id == "transcribe";
        let already_tracked = PRESSES
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .contains(binding_id);
        // A setting can change while the physical button is down. Always
        // finish a gesture that this state machine started so its release can
        // neither leak through nor leave recording active.
        if !configured && (is_pressed || !already_tracked) {
            return false;
        }

        if is_pressed {
            let generation = NEXT_GENERATION.fetch_add(1, Ordering::Relaxed);
            if !PRESSES
                .lock()
                .unwrap_or_else(|poisoned| poisoned.into_inner())
                .press(binding_id, generation)
            {
                return true;
            }

            let app = app.clone();
            let binding_id = binding_id.to_string();
            let hotkey_string = hotkey_string.to_string();
            let hold_ms = settings
                .smart_mouse_button_hold_ms
                .clamp(MIN_HOLD_MS, MAX_HOLD_MS);
            std::thread::spawn(move || {
                std::thread::sleep(Duration::from_millis(hold_ms));
                let mut settings = crate::settings::get_settings(&app);
                // Gesture semantics are fixed at press time even if the PTT
                // preference changes while the button is held.
                settings.push_to_talk = true;
                let mut presses = PRESSES
                    .lock()
                    .unwrap_or_else(|poisoned| poisoned.into_inner());
                if presses.activate(&binding_id, generation) {
                    debug!("Smart mouse hold activated after {hold_ms}ms for '{binding_id}'");
                    // Keep the tracker locked until the press is queued. This
                    // guarantees a threshold-edge release cannot queue Stop
                    // before Start and strand dictation active.
                    dispatch_shortcut_event(&app, &binding_id, &hotkey_string, true, &settings);
                }
            });
        } else {
            let action = PRESSES
                .lock()
                .unwrap_or_else(|poisoned| poisoned.into_inner())
                .release(binding_id, button);
            match action {
                ReleaseAction::Navigate(button) => {
                    if let Err(error) = replay_navigation(button) {
                        warn!("Could not replay side mouse navigation: {error}");
                    }
                }
                ReleaseAction::StopRecording => {
                    let mut settings = crate::settings::get_settings(app);
                    settings.push_to_talk = true;
                    dispatch_shortcut_event(app, binding_id, hotkey_string, false, &settings);
                }
                ReleaseAction::Ignore => {
                    debug!("Smart mouse release for '{binding_id}' had no tracked press");
                }
            }
        }

        true
    }
}

/// Finish an in-flight smart-mouse gesture before its native registration is
/// removed. Without this drain, the hold timer could start dictation after the
/// release callback has disappeared, or an already-started hold could remain
/// recording forever.
pub(super) fn finish_binding(app: &AppHandle, binding_id: &str, hotkey_string: &str) {
    #[cfg(not(target_os = "windows"))]
    let _ = (app, binding_id, hotkey_string);

    #[cfg(target_os = "windows")]
    {
        let Some(button) = bare_side_button(hotkey_string) else {
            return;
        };
        let action = PRESSES
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .release(binding_id, button);
        match action {
            ReleaseAction::Navigate(button) => {
                if let Err(error) = replay_navigation(button) {
                    warn!("Could not replay side mouse navigation while draining gesture: {error}");
                }
            }
            ReleaseAction::StopRecording => {
                let mut settings = crate::settings::get_settings(app);
                settings.push_to_talk = true;
                dispatch_shortcut_event(app, binding_id, hotkey_string, false, &settings);
            }
            ReleaseAction::Ignore => {}
        }
    }
}

#[cfg(target_os = "windows")]
fn replay_navigation(button: SideButton) -> Result<(), String> {
    use windows::Win32::Foundation::{LPARAM, WPARAM};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetForegroundWindow, PostMessageW, WM_APPCOMMAND,
    };

    // WinUser.h APPCOMMAND IDs. The windows crate exposes these through the
    // much broader SystemServices feature, so keep the two stable values local.
    const BROWSER_BACKWARD: usize = 1;
    const BROWSER_FORWARD: usize = 2;

    let window = unsafe { GetForegroundWindow() };
    if window.0.is_null() {
        return Err("there is no foreground window".to_string());
    }

    let command = match button {
        SideButton::Back => BROWSER_BACKWARD,
        SideButton::Forward => BROWSER_FORWARD,
    };
    let lparam = pack_app_command_lparam(command);

    unsafe {
        PostMessageW(
            Some(window),
            WM_APPCOMMAND,
            WPARAM(window.0 as usize),
            LPARAM(lparam),
        )
        .map_err(|error| error.to_string())?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_bare_side_buttons_are_dual_role() {
        assert_eq!(bare_side_button("mousex1"), Some(SideButton::Back));
        assert_eq!(bare_side_button("BACK"), Some(SideButton::Back));
        assert_eq!(bare_side_button("xbutton2"), Some(SideButton::Forward));
        assert_eq!(bare_side_button("ctrl+mousex1"), None);
        assert_eq!(bare_side_button("mousemiddle"), None);
    }

    #[test]
    fn quick_release_navigates() {
        let mut tracker = PressTracker::default();
        assert!(tracker.press("transcribe", 1));
        assert_eq!(
            tracker.release("transcribe", SideButton::Back),
            ReleaseAction::Navigate(SideButton::Back)
        );
    }

    #[test]
    fn activated_hold_stops_on_release() {
        let mut tracker = PressTracker::default();
        assert!(tracker.press("transcribe", 7));
        assert!(tracker.activate("transcribe", 7));
        assert_eq!(
            tracker.release("transcribe", SideButton::Back),
            ReleaseAction::StopRecording
        );
    }

    #[test]
    fn stale_timer_cannot_activate_a_new_press() {
        let mut tracker = PressTracker::default();
        assert!(tracker.press("transcribe", 10));
        assert_eq!(
            tracker.release("transcribe", SideButton::Back),
            ReleaseAction::Navigate(SideButton::Back)
        );
        assert!(tracker.press("transcribe", 11));
        assert!(!tracker.activate("transcribe", 10));
        assert!(tracker.activate("transcribe", 11));
    }

    #[test]
    fn duplicate_press_is_ignored_until_release() {
        let mut tracker = PressTracker::default();
        assert!(tracker.press("transcribe", 1));
        assert!(!tracker.press("transcribe", 2));
        assert_eq!(
            tracker.release("transcribe", SideButton::Back),
            ReleaseAction::Navigate(SideButton::Back)
        );
        assert!(tracker.press("transcribe", 3));
    }

    #[test]
    fn app_command_packs_mouse_device_bits_in_the_high_word() {
        let packed = pack_app_command_lparam(1) as usize;
        assert_eq!(packed & 0xffff, 0);
        assert_eq!((packed >> 16) & 0xffff, FAPPCOMMAND_MOUSE_FLAG | 1);
    }
}
