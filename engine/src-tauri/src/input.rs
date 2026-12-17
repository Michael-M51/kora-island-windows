use enigo::{Direction, Enigo, Key, Keyboard, Settings};
use std::sync::Mutex;

/// Wrapper for Enigo to store in Tauri's managed state.
/// Enigo is wrapped in a Mutex since it requires mutable access.
pub struct EnigoState(pub Mutex<Enigo>);

impl EnigoState {
    pub fn new() -> Result<Self, String> {
        let enigo = Enigo::new(&Settings::default())
            .map_err(|e| format!("Failed to initialize Enigo: {}", e))?;
        Ok(Self(Mutex::new(enigo)))
    }
}

/// Small adapter around Enigo's keyboard API. Keeping the chord state machine
/// generic makes it possible to fault-inject every press/release boundary in
/// unit tests without sending real key events.
trait KeyEmitter {
    fn emit_key(&mut self, key: Key, direction: Direction) -> Result<(), String>;
}

impl KeyEmitter for Enigo {
    fn emit_key(&mut self, key: Key, direction: Direction) -> Result<(), String> {
        self.key(key, direction).map_err(|error| format!("{error}"))
    }
}

/// Sends a key chord and then releases every key that might have been pressed.
///
/// A failed input call is ambiguous: the OS may have accepted the event before
/// the backend reported an error. For that reason we release the main key and
/// every attempted modifier (in reverse order), including the event whose press
/// failed. Cleanup never short-circuits, so one failed release cannot leave a
/// second modifier stuck.
fn send_key_chord_with<E: KeyEmitter>(
    emitter: &mut E,
    modifiers: &[Key],
    key: Key,
    hold_ms: u64,
) -> Result<(), String> {
    let mut errors = Vec::new();
    let mut attempted_modifiers = Vec::with_capacity(modifiers.len());

    for modifier in modifiers {
        attempted_modifiers.push(*modifier);
        if let Err(error) = emitter.emit_key(*modifier, Direction::Press) {
            errors.push(format!("failed to press {modifier:?}: {error}"));
            break;
        }
    }

    if errors.is_empty() {
        let press_result = emitter.emit_key(key, Direction::Press);
        if let Err(error) = &press_result {
            errors.push(format!("failed to press {key:?}: {error}"));
        }

        // Always release after an attempted press. Even an Err may mean the
        // platform accepted the key-down event before reporting a later fault.
        if let Err(error) = emitter.emit_key(key, Direction::Release) {
            errors.push(format!("failed to release {key:?}: {error}"));
        }

        if press_result.is_ok() && hold_ms > 0 {
            std::thread::sleep(std::time::Duration::from_millis(hold_ms));
        }
    }

    for modifier in attempted_modifiers.into_iter().rev() {
        if let Err(error) = emitter.emit_key(modifier, Direction::Release) {
            errors.push(format!("failed to release {modifier:?}: {error}"));
        }
    }

    if errors.is_empty() {
        Ok(())
    } else {
        Err(errors.join("; "))
    }
}

/// Sends one key with optional modifiers while guaranteeing best-effort release
/// of every synthetic key on every ordinary error path.
pub(crate) fn send_key_chord(
    enigo: &mut Enigo,
    modifiers: &[Key],
    key: Key,
    hold_ms: u64,
) -> Result<(), String> {
    send_key_chord_with(enigo, modifiers, key, hold_ms)
}

/// Sends a Ctrl+V or Cmd+V paste command using platform-specific virtual key codes.
/// This ensures the paste works regardless of keyboard layout (e.g., Russian, AZERTY, DVORAK).
/// Note: On Wayland, this may not work - callers should check for Wayland and use alternative methods.
///
/// `hold_ms` is how long the modifier stays held after the V click before being
/// released. Most applications read the modifier from the V event's flags and
/// need no hold at all, but applications that poll global keyboard state when
/// handling the key need the modifier to still be down — the hold insures
/// against those. Callers that can detect a failed chord (e.g. the
/// receipt-sequenced paste path) may use a much shorter hold.
pub fn send_paste_ctrl_v(enigo: &mut Enigo, hold_ms: u64) -> Result<(), String> {
    // Platform-specific key definitions
    #[cfg(target_os = "macos")]
    let (modifier_key, v_key_code) = (Key::Meta, Key::Other(9));
    #[cfg(target_os = "windows")]
    let (modifier_key, v_key_code) = (Key::Control, Key::Other(0x56)); // VK_V
    #[cfg(target_os = "linux")]
    let (modifier_key, v_key_code) = (Key::Control, Key::Unicode('v'));

    send_key_chord(enigo, &[modifier_key], v_key_code, hold_ms)
}

/// Sends a Ctrl+Shift+V paste command.
/// This is commonly used in terminal applications on Linux to paste without formatting.
/// Note: On Wayland, this may not work - callers should check for Wayland and use alternative methods.
pub fn send_paste_ctrl_shift_v(enigo: &mut Enigo, hold_ms: u64) -> Result<(), String> {
    // Platform-specific key definitions
    #[cfg(target_os = "macos")]
    let (modifier_key, v_key_code) = (Key::Meta, Key::Other(9)); // Cmd+Shift+V on macOS
    #[cfg(target_os = "windows")]
    let (modifier_key, v_key_code) = (Key::Control, Key::Other(0x56)); // VK_V
    #[cfg(target_os = "linux")]
    let (modifier_key, v_key_code) = (Key::Control, Key::Unicode('v'));

    send_key_chord(enigo, &[modifier_key, Key::Shift], v_key_code, hold_ms)
}

/// Sends a Shift+Insert paste command (Windows and Linux only).
/// This is more universal for terminal applications and legacy software.
/// Note: On Wayland, this may not work - callers should check for Wayland and use alternative methods.
pub fn send_paste_shift_insert(enigo: &mut Enigo, hold_ms: u64) -> Result<(), String> {
    #[cfg(target_os = "windows")]
    let insert_key_code = Key::Other(0x2D); // VK_INSERT
    #[cfg(not(target_os = "windows"))]
    let insert_key_code = Key::Other(0x76); // XK_Insert (keycode 118 / 0x76, also used as fallback)

    send_key_chord(enigo, &[Key::Shift], insert_key_code, hold_ms)
}

/// Pastes text directly using the enigo text method.
/// This tries to use system input methods if possible, otherwise simulates keystrokes one by one.
pub fn paste_text_direct(enigo: &mut Enigo, text: &str) -> Result<(), String> {
    enigo
        .text(text)
        .map_err(|e| format!("Failed to send text directly: {}", e))?;

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[derive(Default)]
    struct FaultInjectingEmitter {
        events: Vec<(Key, Direction)>,
        fail_at: Vec<usize>,
    }

    impl FaultInjectingEmitter {
        fn failing_at(fail_at: &[usize]) -> Self {
            Self {
                events: Vec::new(),
                fail_at: fail_at.to_vec(),
            }
        }
    }

    impl KeyEmitter for FaultInjectingEmitter {
        fn emit_key(&mut self, key: Key, direction: Direction) -> Result<(), String> {
            let index = self.events.len();
            self.events.push((key, direction));
            if self.fail_at.contains(&index) {
                Err(format!("injected failure at event {index}"))
            } else {
                Ok(())
            }
        }
    }

    #[test]
    fn chord_releases_modifier_when_main_key_press_fails() {
        let mut emitter = FaultInjectingEmitter::failing_at(&[1]);

        let error =
            send_key_chord_with(&mut emitter, &[Key::Control], Key::Unicode('v'), 0).unwrap_err();

        assert!(error.contains("failed to press"));
        assert_eq!(
            emitter.events,
            vec![
                (Key::Control, Direction::Press),
                (Key::Unicode('v'), Direction::Press),
                (Key::Unicode('v'), Direction::Release),
                (Key::Control, Direction::Release),
            ]
        );
    }

    #[test]
    fn chord_releases_failed_modifier_and_all_previously_pressed_modifiers() {
        let mut emitter = FaultInjectingEmitter::failing_at(&[1]);

        let error = send_key_chord_with(
            &mut emitter,
            &[Key::Control, Key::Shift],
            Key::Unicode('v'),
            0,
        )
        .unwrap_err();

        assert!(error.contains("failed to press"));
        assert_eq!(
            emitter.events,
            vec![
                (Key::Control, Direction::Press),
                (Key::Shift, Direction::Press),
                (Key::Shift, Direction::Release),
                (Key::Control, Direction::Release),
            ]
        );
    }

    #[test]
    fn chord_continues_cleanup_after_a_release_failure() {
        let mut emitter = FaultInjectingEmitter::failing_at(&[4]);

        let error = send_key_chord_with(
            &mut emitter,
            &[Key::Control, Key::Shift],
            Key::Unicode('v'),
            0,
        )
        .unwrap_err();

        assert!(error.contains("failed to release Shift"));
        assert_eq!(
            emitter.events.last(),
            Some(&(Key::Control, Direction::Release))
        );
    }

    #[test]
    fn auto_submit_chord_releases_control_when_return_fails() {
        let mut emitter = FaultInjectingEmitter::failing_at(&[1]);

        let error = send_key_chord_with(&mut emitter, &[Key::Control], Key::Return, 0).unwrap_err();

        assert!(error.contains("failed to press Return"));
        assert_eq!(
            emitter.events,
            vec![
                (Key::Control, Direction::Press),
                (Key::Return, Direction::Press),
                (Key::Return, Direction::Release),
                (Key::Control, Direction::Release),
            ]
        );
    }
}
