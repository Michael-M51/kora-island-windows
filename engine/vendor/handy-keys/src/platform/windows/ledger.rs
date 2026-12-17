//! Pairs each key or button release with the fate of its press.
//!
//! A hook decides whether to swallow an event from the hotkeys and modifiers
//! at that moment, so a press and its release can be classified differently:
//! a modifier arrives in between, a binding is registered or removed. A
//! swallowed release whose press reached the app leaves that key or button
//! held down in the app, and apps that capture the mouse on a button press
//! never let go of it. The release has to follow its press.

#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum Fate {
    /// No press is outstanding.
    #[default]
    Idle,
    /// The press reached the app.
    Passed,
    /// The hook swallowed the press; the app never saw it.
    Swallowed,
}

/// Outstanding presses by virtual-key code (mouse buttons use VK_LBUTTON and
/// friends). Virtual-key codes fit in a byte, so this never allocates inside
/// a hook callback.
pub(super) struct PressLedger {
    fates: [Fate; 256],
}

impl Default for PressLedger {
    fn default() -> Self {
        Self {
            fates: [Fate::Idle; 256],
        }
    }
}

impl PressLedger {
    /// Decide whether to swallow one press or release of `id`.
    ///
    /// `matches_now` says whether the event alone matches a blocking hotkey.
    /// It decides presses. A release follows its press: swallowed only if the
    /// press was. A release with no recorded press passes, because the hook
    /// may have started while the key was already held.
    pub(super) fn settle(&mut self, id: u16, is_down: bool, matches_now: bool) -> bool {
        let fate = &mut self.fates[usize::from(id & 0xFF)];
        if is_down {
            // Key repeat can swallow a press after an earlier one passed. The
            // app has already seen that key go down, so the release must pass.
            if matches_now && *fate != Fate::Passed {
                *fate = Fate::Swallowed;
            } else if !matches_now {
                *fate = Fate::Passed;
            }
            matches_now
        } else {
            std::mem::take(fate) == Fate::Swallowed
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const X1: u16 = 0x05;
    const F13: u16 = 0x7C;

    #[test]
    fn release_of_a_passed_press_passes() {
        let mut ledger = PressLedger::default();
        assert!(!ledger.settle(X1, true, false));
        // A binding now matches, but the app already saw the press.
        assert!(!ledger.settle(X1, false, true));
    }

    #[test]
    fn release_of_a_swallowed_press_is_swallowed() {
        let mut ledger = PressLedger::default();
        assert!(ledger.settle(X1, true, true));
        // The binding no longer matches, but the app never saw the press.
        assert!(ledger.settle(X1, false, false));
    }

    #[test]
    fn release_without_a_press_passes() {
        let mut ledger = PressLedger::default();
        assert!(!ledger.settle(X1, false, true));
    }

    #[test]
    fn a_release_closes_the_press() {
        let mut ledger = PressLedger::default();
        assert!(ledger.settle(X1, true, true));
        assert!(ledger.settle(X1, false, true));
        // The next release has no press behind it.
        assert!(!ledger.settle(X1, false, true));
    }

    #[test]
    fn repeat_after_a_pass_keeps_the_release_passing() {
        let mut ledger = PressLedger::default();
        assert!(!ledger.settle(F13, true, false));
        // A modifier arrives and the repeat now matches: the repeat is
        // swallowed, but the app still needs the release for the first press.
        assert!(ledger.settle(F13, true, true));
        assert!(!ledger.settle(F13, false, true));
    }

    #[test]
    fn repeat_after_a_swallow_keeps_swallowing() {
        let mut ledger = PressLedger::default();
        assert!(ledger.settle(F13, true, true));
        assert!(ledger.settle(F13, true, true));
        assert!(ledger.settle(F13, false, false));
    }

    #[test]
    fn a_passed_repeat_hands_the_app_its_release() {
        let mut ledger = PressLedger::default();
        assert!(ledger.settle(F13, true, true));
        // The repeat stops matching and reaches the app, so the app is now
        // holding the key and must get the release.
        assert!(!ledger.settle(F13, true, false));
        assert!(!ledger.settle(F13, false, true));
    }

    #[test]
    fn ids_do_not_share_state() {
        let mut ledger = PressLedger::default();
        assert!(ledger.settle(X1, true, true));
        assert!(!ledger.settle(F13, true, false));
        assert!(!ledger.settle(F13, false, true));
        assert!(ledger.settle(X1, false, false));
    }
}
