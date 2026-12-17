//! Keyboard shortcut management module
//!
//! This module provides a unified interface for keyboard shortcuts with
//! multiple backend implementations:
//!
//! - `tauri`: Uses Tauri's built-in global-shortcut plugin
//! - `keys`: Kora keys, a global key and mouse-button listener with more control
//!
//! The active implementation is determined by the `keyboard_implementation`
//! setting and can be changed at runtime.

mod dual_role;
mod handler;
pub mod keys;
pub mod tauri_impl;

use log::{error, info, warn};
use serde::Serialize;
use specta::Type;
use std::sync::{Mutex, MutexGuard, OnceLock};
use tauri::{AppHandle, Emitter, Manager};

use crate::settings::{
    self, get_settings, AppSettings, AutoSubmitKey, ClipboardHandling, KeyboardImplementation,
    PasteMethod, ShortcutBinding, SoundTheme, TypingTool, WordReplacement,
};
use crate::TranscriptionCoordinator;

// Note: Commands are accessed via shortcut::kora_keys:: in lib.rs

#[derive(Default)]
struct ShortcutCaptureState {
    owner: Option<String>,
}

impl ShortcutCaptureState {
    fn claim(&mut self, owner: &str) -> Result<(), String> {
        match self.owner.as_deref() {
            None => {
                self.owner = Some(owner.to_string());
                Ok(())
            }
            Some(current) => Err(format!(
                "Another shortcut ('{current}') is already being recorded"
            )),
        }
    }

    fn verify(&self, owner: &str) -> Result<bool, String> {
        match self.owner.as_deref() {
            None => Ok(false),
            Some(current) if current == owner => Ok(true),
            Some(current) => Err(format!(
                "Shortcut capture belongs to '{current}', not '{owner}'"
            )),
        }
    }

    fn release(&mut self, owner: &str) -> bool {
        if self.owner.as_deref() == Some(owner) {
            self.owner = None;
            true
        } else {
            false
        }
    }
}

static SHORTCUT_CAPTURE_STATE: OnceLock<Mutex<ShortcutCaptureState>> = OnceLock::new();
static SHORTCUT_REGISTRY_OPERATION: OnceLock<Mutex<()>> = OnceLock::new();

fn capture_state() -> &'static Mutex<ShortcutCaptureState> {
    SHORTCUT_CAPTURE_STATE.get_or_init(|| Mutex::new(ShortcutCaptureState::default()))
}

fn lock_capture_state() -> MutexGuard<'static, ShortcutCaptureState> {
    capture_state()
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

pub(crate) fn lock_shortcut_registry() -> MutexGuard<'static, ()> {
    SHORTCUT_REGISTRY_OPERATION
        .get_or_init(|| Mutex::new(()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

pub(crate) fn claim_shortcut_capture(owner: &str) -> Result<(), String> {
    lock_capture_state().claim(owner)
}

pub(crate) fn verify_shortcut_capture(owner: &str) -> Result<bool, String> {
    lock_capture_state().verify(owner)
}

pub(crate) fn release_shortcut_capture(owner: &str) -> bool {
    lock_capture_state().release(owner)
}

fn ensure_shortcut_capture_idle(operation: &str) -> Result<(), String> {
    if let Some(owner) = lock_capture_state().owner.clone() {
        return Err(format!(
            "Cannot {operation} while shortcut '{owner}' is being recorded"
        ));
    }
    Ok(())
}

fn ensure_binding_change_allowed(id: &str) -> Result<(), String> {
    if let Some(owner) = lock_capture_state().owner.clone() {
        if owner != id {
            return Err(format!(
                "Cannot change shortcut '{id}' while shortcut '{owner}' is being recorded"
            ));
        }
    }
    Ok(())
}

pub(crate) fn ensure_no_active_recording(operation: &str, app: &AppHandle) -> Result<(), String> {
    let is_recording = app
        .try_state::<std::sync::Arc<crate::managers::audio::AudioRecordingManager>>()
        .is_some_and(|manager| manager.is_recording());
    if is_recording {
        return Err(format!(
            "Cannot {operation} while an audio recording is active"
        ));
    }
    Ok(())
}

/// Establish a FIFO barrier with the transcription worker before a native
/// shortcut transaction. The returned lease must be declared before the
/// registry lock so it resumes input only after that lock has been released.
pub(crate) fn quiesce_transcription_inputs(
    app: &AppHandle,
    operation: &str,
) -> Result<Option<crate::transcription_coordinator::TranscriptionInputQuiesce>, String> {
    app.try_state::<TranscriptionCoordinator>()
        .map(|coordinator| coordinator.quiesce_shortcut_inputs(operation))
        .transpose()
}

/// Initialize shortcuts using the configured implementation
pub fn init_shortcuts(app: &AppHandle) -> Result<(), String> {
    let _operation = lock_shortcut_registry();
    let user_settings = settings::load_or_create_app_settings(app);

    // Check which implementation to use
    match user_settings.keyboard_implementation {
        KeyboardImplementation::Tauri => tauri_impl::init_shortcuts(app),
        KeyboardImplementation::KoraKeys => keys::init_shortcuts(app),
    }
}

/// Register the cancel shortcut (called when recording starts)
pub fn register_cancel_shortcut(app: &AppHandle) {
    // Track recording lifecycle independently of the current implementation so
    // switching implementations mid-recording cannot leave stale fallback state.
    crate::secure_input::register_cancel_fallback(app);

    let _operation = lock_shortcut_registry();
    let settings = get_settings(app);
    match settings.keyboard_implementation {
        KeyboardImplementation::Tauri => tauri_impl::register_cancel_shortcut(app),
        KeyboardImplementation::KoraKeys => keys::register_cancel_shortcut(app),
    }
}

/// Unregister the cancel shortcut (called when recording stops)
pub fn unregister_cancel_shortcut(app: &AppHandle) {
    crate::secure_input::unregister_cancel_fallback(app);

    let _operation = lock_shortcut_registry();
    let settings = get_settings(app);
    match settings.keyboard_implementation {
        KeyboardImplementation::Tauri => tauri_impl::unregister_cancel_shortcut(app),
        KeyboardImplementation::KoraKeys => keys::unregister_cancel_shortcut(app),
    }
}

/// Register a shortcut using the appropriate implementation
pub fn register_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    let settings = get_settings(app);
    register_with_implementation(app, settings.keyboard_implementation, &binding)
}

/// Unregister a shortcut using the appropriate implementation
pub fn unregister_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    let settings = get_settings(app);
    unregister_with_implementation(app, settings.keyboard_implementation, &binding)
}

// ============================================================================
// Binding Management Commands
// ============================================================================

#[derive(Serialize, Type)]
pub struct BindingResponse {
    success: bool,
    binding: Option<ShortcutBinding>,
    error: Option<String>,
}

#[tauri::command]
#[specta::specta]
pub fn change_binding(
    app: AppHandle,
    id: String,
    binding: String,
) -> Result<BindingResponse, String> {
    let _quiesce = quiesce_transcription_inputs(&app, "change a shortcut")?;
    let _operation = lock_shortcut_registry();
    ensure_binding_change_allowed(&id)?;
    if id != "cancel" {
        ensure_no_active_recording("change a shortcut", &app)?;
    }
    change_binding_locked(&app, id, binding)
}

fn change_binding_locked(
    app: &AppHandle,
    id: String,
    binding: String,
) -> Result<BindingResponse, String> {
    // Reject empty bindings — every shortcut should have a value
    if binding.trim().is_empty() {
        return Err("Binding cannot be empty".to_string());
    }

    let mut settings = settings::get_settings(app);

    // Get the binding to modify, or create it from defaults if it doesn't exist
    let binding_to_modify = match settings.bindings.get(&id) {
        Some(binding) => binding.clone(),
        None => {
            // Try to get the default binding for this id
            let default_settings = settings::get_default_settings();
            match default_settings.bindings.get(&id) {
                Some(default_binding) => {
                    warn!(
                        "Binding '{}' not found in settings, creating from defaults",
                        id
                    );
                    default_binding.clone()
                }
                None => {
                    let error_msg = format!("Binding with id '{}' not found in defaults", id);
                    warn!("change_binding error: {}", error_msg);
                    return Ok(BindingResponse {
                        success: false,
                        binding: None,
                        error: Some(error_msg),
                    });
                }
            }
        }
    };

    // Validate before disturbing the working registration. Also reject exact
    // duplicates in settings so one binding cannot silently reuse another's
    // callback when an implementation reports "already registered".
    validate_shortcut_for_implementation(&binding, settings.keyboard_implementation)?;
    if let Some((conflicting_id, _)) = settings.bindings.iter().find(|(other_id, existing)| {
        *other_id != &id
            && shortcuts_equivalent(
                &existing.current_binding,
                &binding,
                settings.keyboard_implementation,
            )
    }) {
        return Err(format!(
            "Shortcut is already assigned to binding '{conflicting_id}'"
        ));
    }

    // Cancel is normally managed dynamically, but changing it during an active
    // dictation must migrate the live registration. Otherwise stop would read
    // the new setting, fail to remove the old native key, and leak it globally.
    if id == "cancel" {
        let implementation = settings.keyboard_implementation;
        let was_registered =
            is_registered_with_implementation(app, implementation, &binding_to_modify)?;
        let mut updated = binding_to_modify.clone();
        updated.current_binding = binding;

        if was_registered {
            unregister_with_implementation(app, implementation, &binding_to_modify)?;
            if let Err(register_error) = register_with_implementation(app, implementation, &updated)
            {
                let restore_error =
                    register_with_implementation(app, implementation, &binding_to_modify).err();
                return Err(format!(
                    "Failed to register the new cancel shortcut: {register_error}{}",
                    restore_error
                        .map(|error| format!(
                            "; restoring the previous cancel shortcut also failed: {error}"
                        ))
                        .unwrap_or_default()
                ));
            }
        }

        settings.bindings.insert(id, updated.clone());
        settings::write_settings(app, settings);
        crate::secure_input::reconcile_fallback(app);
        return Ok(BindingResponse {
            success: true,
            binding: Some(updated),
            error: None,
        });
    }

    // Tauri capture suspends bindings before this command, so an absent native
    // registration there is expected. Kora keys unregister is itself
    // idempotent, while a real native removal failure must still abort to avoid
    // persisting a shortcut whose old callback remains active.
    let needs_unregister = match settings.keyboard_implementation {
        KeyboardImplementation::Tauri => tauri_impl::registration_status(app, &binding_to_modify)?,
        KeyboardImplementation::KoraKeys => true,
    };
    if needs_unregister {
        if let Err(e) = unregister_shortcut(app, binding_to_modify.clone()) {
            let error_msg = format!("Failed to unregister shortcut: {}", e);
            error!("change_binding error: {}", error_msg);
            return Err(error_msg);
        }
    }

    // Create an updated binding
    let mut updated_binding = binding_to_modify.clone();
    updated_binding.current_binding = binding;

    // Register the new binding
    if let Err(e) = register_shortcut(app, updated_binding.clone()) {
        let error_msg = format!("Failed to register shortcut: {}", e);
        error!("change_binding error: {}", error_msg);
        if let Err(restore_error) = restore_registration(app, &binding_to_modify) {
            return Err(format!(
                "{error_msg}; additionally failed to restore the previous shortcut: {restore_error}"
            ));
        }
        return Ok(BindingResponse {
            success: false,
            binding: None,
            error: Some(error_msg),
        });
    }

    // Update the binding in the settings
    settings.bindings.insert(id, updated_binding.clone());

    // Save the settings and synchronize any active Secure Input shadows.
    settings::write_settings(app, settings);
    crate::secure_input::reconcile_fallback(app);

    // Return the updated binding
    Ok(BindingResponse {
        success: true,
        binding: Some(updated_binding),
        error: None,
    })
}

fn shortcuts_equivalent(left: &str, right: &str, implementation: KeyboardImplementation) -> bool {
    match implementation {
        KeyboardImplementation::Tauri => tauri_impl::shortcuts_equivalent(left, right),
        KeyboardImplementation::KoraKeys => {
            match (
                left.parse::<::kora_keys::Hotkey>(),
                right.parse::<::kora_keys::Hotkey>(),
            ) {
                (Ok(left), Ok(right)) => left == right,
                _ => left.trim().eq_ignore_ascii_case(right.trim()),
            }
        }
    }
}

/// Best-effort re-register of the previous binding after a failed change,
/// so a failure leaves the user's shortcut working exactly as before.
fn restore_registration(app: &AppHandle, binding: &ShortcutBinding) -> Result<(), String> {
    register_shortcut(app, binding.clone()).map_err(|error| {
        error!(
            "Failed to restore previous binding '{}' ({}): {}",
            binding.id, binding.current_binding, error
        );
        error
    })
}

#[tauri::command]
#[specta::specta]
pub fn reset_binding(app: AppHandle, id: String) -> Result<BindingResponse, String> {
    let _quiesce = quiesce_transcription_inputs(&app, "reset a shortcut")?;
    let _operation = lock_shortcut_registry();
    ensure_shortcut_capture_idle("reset a shortcut")?;
    if id != "cancel" {
        ensure_no_active_recording("reset a shortcut", &app)?;
    }
    let default_binding = settings::get_default_settings()
        .bindings
        .get(&id)
        .map(|binding| binding.default_binding.clone())
        .ok_or_else(|| format!("Binding with id '{id}' not found in defaults"))?;
    change_binding_locked(&app, id, default_binding)
}

/// Unregister every binding while the user is recording a new shortcut in
/// the UI, so no existing shortcut can fire — or swallow the keystrokes —
/// mid-capture. The "cancel" binding is untouched: it is managed dynamically
/// by the recording lifecycle.
pub fn suspend_all_shortcuts(app: &AppHandle) -> Result<(), String> {
    let settings = get_settings(app);
    unregister_bindings_transactionally(
        app,
        settings.keyboard_implementation,
        &active_bindings(&settings),
    )
    .map(|_| ())
    .map_err(|error| format!("Could not suspend all shortcuts ({error})"))
}

/// Re-register every binding from settings after shortcut recording ends.
/// Registering an already-registered shortcut fails cleanly in both
/// implementations, so this is idempotent and safe on every exit path.
pub fn resume_all_shortcuts(app: &AppHandle) -> Result<(), String> {
    let settings = get_settings(app);
    let implementation = settings.keyboard_implementation;
    let mut failures = Vec::new();
    for binding in active_bindings(&settings) {
        match is_registered_with_implementation(app, implementation, &binding) {
            Ok(true) => continue,
            Ok(false) => {}
            Err(error) => {
                failures.push(format!(
                    "{}: could not inspect registration: {error}",
                    binding.id
                ));
                continue;
            }
        }
        if let Err(error) = register_with_implementation(app, implementation, &binding) {
            failures.push(format!("{}: {error}", binding.id));
        }
    }

    if failures.is_empty() {
        Ok(())
    } else {
        Err(format!(
            "Could not restore all shortcuts ({})",
            failures.join("; ")
        ))
    }
}

/// Temporarily unregister all bindings while the user is recording a
/// shortcut in the UI. This avoids firing actions while keys are recorded.
#[tauri::command]
#[specta::specta]
pub fn suspend_all_bindings(app: AppHandle, owner: String) -> Result<(), String> {
    let _quiesce = quiesce_transcription_inputs(&app, "record a shortcut")?;
    let _operation = lock_shortcut_registry();
    ensure_no_active_recording("record a shortcut", &app)?;
    claim_shortcut_capture(&owner)?;
    if let Err(error) = suspend_all_shortcuts(&app) {
        release_shortcut_capture(&owner);
        return Err(error);
    }
    Ok(())
}

/// Re-register all bindings after the user has finished recording.
#[tauri::command]
#[specta::specta]
pub fn resume_all_bindings(app: AppHandle, owner: String) -> Result<(), String> {
    let _operation = lock_shortcut_registry();
    let owned = verify_shortcut_capture(&owner)?;

    // A previous restore attempt may have failed after releasing its owner.
    // Keep this command idempotent so a late cleanup/retry can repair any
    // missing registrations without permanently wedging shortcut capture.
    let result = resume_all_shortcuts(&app);
    if owned {
        release_shortcut_capture(&owner);
    }
    result
}

// ============================================================================
// Keyboard Implementation Switching
// ============================================================================

/// Result of changing keyboard implementation
#[derive(Serialize, Type)]
pub struct ImplementationChangeResult {
    pub success: bool,
    /// List of binding IDs that were reset to defaults due to incompatibility
    pub reset_bindings: Vec<String>,
}

/// Change the keyboard implementation with runtime switching.
/// This will unregister all shortcuts from the old implementation,
/// validate shortcuts for the new implementation (resetting invalid ones to defaults),
/// and register them with the new implementation.
#[tauri::command]
#[specta::specta]
pub fn change_keyboard_implementation_setting(
    app: AppHandle,
    implementation: String,
) -> Result<ImplementationChangeResult, String> {
    let _quiesce = quiesce_transcription_inputs(&app, "switch keyboard implementations")?;
    let _operation = lock_shortcut_registry();
    ensure_shortcut_capture_idle("switch keyboard implementations")?;
    ensure_no_active_recording("switch keyboard implementations", &app)?;

    let current_settings = settings::get_settings(&app);
    let current_impl = current_settings.keyboard_implementation;
    let new_impl = parse_keyboard_implementation(&implementation)?;

    // If same implementation, nothing to do
    if current_impl == new_impl {
        return Ok(ImplementationChangeResult {
            success: true,
            reset_bindings: vec![],
        });
    }

    info!(
        "Switching keyboard implementation from {:?} to {:?}",
        current_impl, new_impl
    );

    let (mut target_settings, reset_bindings) =
        prepare_settings_for_implementation(current_settings.clone(), new_impl)?;
    target_settings.keyboard_implementation = new_impl;

    // Create the target manager before disturbing the working backend. The
    // state can safely remain managed (and empty) if a later native transition
    // fails and rolls back.
    if new_impl == KeyboardImplementation::KoraKeys {
        keys::ensure_initialized(&app)?;
    }

    // Cancel is registered only during active dictation. Preserve that dynamic
    // state across a backend switch so stopping the recording removes it from
    // the same backend that now owns it.
    let cancel_was_registered = current_settings
        .bindings
        .get("cancel")
        .map(|binding| is_registered_with_implementation(&app, current_impl, binding))
        .transpose()?
        .unwrap_or(false);

    let mut old_bindings = active_bindings(&current_settings);
    if cancel_was_registered {
        if let Some(cancel) = current_settings.bindings.get("cancel") {
            old_bindings.push(cancel.clone());
        }
    }

    let removed_old = unregister_bindings_transactionally(&app, current_impl, &old_bindings)?;

    let mut target_bindings = active_bindings(&target_settings);
    if cancel_was_registered {
        if let Some(cancel) = target_settings.bindings.get("cancel") {
            target_bindings.push(cancel.clone());
        }
    }

    // Secure Input shadows are registered through Tauri even while Kora keys
    // is active. Publish the provisional target settings so reconciliation can
    // remove or rebuild those shadows before native target registration. Any
    // failure below restores both settings and registrations.
    settings::write_settings(&app, target_settings.clone());
    crate::secure_input::reconcile_fallback(&app);

    if let Err(target_error) = register_bindings_transactionally(&app, new_impl, &target_bindings) {
        settings::write_settings(&app, current_settings.clone());
        crate::secure_input::reconcile_fallback(&app);

        let restore_error = register_bindings_best_effort(&app, current_impl, &removed_old).err();
        return Err(format!(
            "Failed to switch keyboard implementation: {target_error}{}",
            restore_error
                .map(|error| format!(
                    "; restoring the previous implementation also failed: {error}"
                ))
                .unwrap_or_default()
        ));
    }

    // Emit event to notify frontend of the change
    let _ = app.emit(
        "settings-changed",
        serde_json::json!({
            "setting": "keyboard_implementation",
            "value": keyboard_implementation_name(new_impl),
            "reset_bindings": reset_bindings
        }),
    );

    info!("Keyboard implementation switched to {:?}", new_impl);

    Ok(ImplementationChangeResult {
        success: true,
        reset_bindings,
    })
}

/// Get the current keyboard implementation
#[tauri::command]
#[specta::specta]
pub fn get_keyboard_implementation(app: AppHandle) -> String {
    let settings = settings::get_settings(&app);
    match settings.keyboard_implementation {
        KeyboardImplementation::Tauri => "tauri".to_string(),
        KeyboardImplementation::KoraKeys => "kora_keys".to_string(),
    }
}

// ============================================================================
// Validation Helpers
// ============================================================================

/// Validate a shortcut for a specific implementation
fn validate_shortcut_for_implementation(
    raw: &str,
    implementation: KeyboardImplementation,
) -> Result<(), String> {
    match implementation {
        KeyboardImplementation::Tauri => tauri_impl::validate_shortcut(raw),
        KeyboardImplementation::KoraKeys => keys::validate_shortcut(raw),
    }
}

/// Parse a keyboard implementation string without silently changing backends
/// when an IPC caller sends a typo or a value from a newer client.
fn parse_keyboard_implementation(s: &str) -> Result<KeyboardImplementation, String> {
    match s {
        "tauri" => Ok(KeyboardImplementation::Tauri),
        "kora_keys" => Ok(KeyboardImplementation::KoraKeys),
        other => Err(format!("Unknown keyboard implementation '{other}'")),
    }
}

fn keyboard_implementation_name(implementation: KeyboardImplementation) -> &'static str {
    match implementation {
        KeyboardImplementation::Tauri => "tauri",
        KeyboardImplementation::KoraKeys => "kora_keys",
    }
}

fn prepare_settings_for_implementation(
    mut target: AppSettings,
    implementation: KeyboardImplementation,
) -> Result<(AppSettings, Vec<String>), String> {
    let defaults = settings::get_default_settings().bindings;
    for (id, binding) in &defaults {
        target
            .bindings
            .entry(id.clone())
            .or_insert_with(|| binding.clone());
    }

    let mut ids: Vec<String> = target.bindings.keys().cloned().collect();
    ids.sort();
    let mut reset_bindings = Vec::new();

    for id in &ids {
        let current = target
            .bindings
            .get(id)
            .expect("binding ID was collected from this map")
            .current_binding
            .clone();
        if let Err(error) = validate_shortcut_for_implementation(&current, implementation) {
            let default = defaults.get(id).ok_or_else(|| {
                format!(
                    "Shortcut '{id}' is invalid for {implementation:?} ({error}) and has no default"
                )
            })?;
            validate_shortcut_for_implementation(&default.current_binding, implementation)
                .map_err(|default_error| {
                    format!(
                        "Default shortcut '{}' for '{id}' is invalid for {implementation:?}: {default_error}",
                        default.current_binding
                    )
                })?;

            info!(
                "Shortcut '{}' ({}) is invalid for {:?}: {}. Resetting to default.",
                id, current, implementation, error
            );
            target
                .bindings
                .get_mut(id)
                .expect("binding ID was collected from this map")
                .current_binding = default.current_binding.clone();
            reset_bindings.push(id.clone());
        }
    }

    // Validate the complete target set before disturbing the current backend.
    // Dynamic/disabled bindings are included so enabling them later cannot
    // reveal a duplicate that switching silently persisted.
    for (index, left_id) in ids.iter().enumerate() {
        let left = target
            .bindings
            .get(left_id)
            .expect("binding ID was collected from this map");
        for right_id in ids.iter().skip(index + 1) {
            let right = target
                .bindings
                .get(right_id)
                .expect("binding ID was collected from this map");
            if shortcuts_equivalent(
                &left.current_binding,
                &right.current_binding,
                implementation,
            ) {
                return Err(format!(
                    "Shortcut '{}' is assigned to both '{}' and '{}'",
                    left.current_binding, left_id, right_id
                ));
            }
        }
    }

    reset_bindings.sort();
    Ok((target, reset_bindings))
}

fn active_bindings(settings: &AppSettings) -> Vec<ShortcutBinding> {
    let mut bindings: Vec<_> = settings
        .bindings
        .iter()
        .filter(|(id, _)| id.as_str() != "cancel")
        .map(|(_, binding)| binding.clone())
        .collect();
    bindings.sort_by(|left, right| left.id.cmp(&right.id));
    bindings
}

fn register_with_implementation(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    binding: &ShortcutBinding,
) -> Result<(), String> {
    match implementation {
        KeyboardImplementation::Tauri => tauri_impl::register_shortcut(app, binding.clone()),
        KeyboardImplementation::KoraKeys => keys::register_shortcut(app, binding.clone()),
    }
}

fn unregister_with_implementation(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    binding: &ShortcutBinding,
) -> Result<(), String> {
    // A native unregister can prevent the physical X-button release from ever
    // reaching the dual-role state machine. Finish the gesture first so its
    // delayed timer cannot start (or strand) dictation afterward.
    dual_role::finish_binding(app, &binding.id, &binding.current_binding);
    match implementation {
        KeyboardImplementation::Tauri => tauri_impl::unregister_shortcut(app, binding.clone()),
        KeyboardImplementation::KoraKeys => keys::unregister_shortcut(app, binding.clone()),
    }
}

fn is_registered_with_implementation(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    binding: &ShortcutBinding,
) -> Result<bool, String> {
    match implementation {
        KeyboardImplementation::Tauri => tauri_impl::registration_status(app, binding),
        KeyboardImplementation::KoraKeys => keys::is_shortcut_registered(app, binding),
    }
}

fn register_bindings_transactionally(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    bindings: &[ShortcutBinding],
) -> Result<(), String> {
    let mut registered = Vec::new();
    for binding in bindings {
        if let Err(error) = register_with_implementation(app, implementation, binding) {
            let mut rollback_failures = Vec::new();
            for prior in registered.iter().rev() {
                if let Err(rollback_error) =
                    unregister_with_implementation(app, implementation, prior)
                {
                    rollback_failures.push(format!("{}: {rollback_error}", prior.id));
                }
            }
            return Err(format!(
                "could not register '{}': {error}{}",
                binding.id,
                if rollback_failures.is_empty() {
                    String::new()
                } else {
                    format!(
                        "; target rollback also failed ({})",
                        rollback_failures.join("; ")
                    )
                }
            ));
        }
        registered.push(binding.clone());
    }
    Ok(())
}

fn register_bindings_best_effort(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    bindings: &[ShortcutBinding],
) -> Result<(), String> {
    let mut failures = Vec::new();
    for binding in bindings {
        if let Err(error) = register_with_implementation(app, implementation, binding) {
            failures.push(format!("{}: {error}", binding.id));
        }
    }
    if failures.is_empty() {
        Ok(())
    } else {
        Err(failures.join("; "))
    }
}

fn unregister_bindings_transactionally(
    app: &AppHandle,
    implementation: KeyboardImplementation,
    bindings: &[ShortcutBinding],
) -> Result<Vec<ShortcutBinding>, String> {
    let mut removed = Vec::new();
    for binding in bindings {
        let is_registered = match is_registered_with_implementation(app, implementation, binding) {
            Ok(registered) => registered,
            Err(error) => {
                let rollback_error =
                    register_bindings_best_effort(app, implementation, &removed).err();
                return Err(format!(
                    "could not inspect shortcut '{}': {error}{}",
                    binding.id,
                    rollback_error
                        .map(|rollback| format!(
                            "; restoring already removed shortcuts also failed ({rollback})"
                        ))
                        .unwrap_or_default()
                ));
            }
        };
        if !is_registered {
            // Still drain a stale smart-mouse gesture even if the native
            // registration has already disappeared.
            dual_role::finish_binding(app, &binding.id, &binding.current_binding);
            continue;
        }

        if let Err(error) = unregister_with_implementation(app, implementation, binding) {
            let rollback_error = register_bindings_best_effort(app, implementation, &removed).err();
            return Err(format!(
                "could not unregister '{}': {error}{}",
                binding.id,
                rollback_error
                    .map(|rollback| format!(
                        "; restoring already removed shortcuts also failed ({rollback})"
                    ))
                    .unwrap_or_default()
            ));
        }
        removed.push(binding.clone());
    }
    Ok(removed)
}

// ============================================================================
// General Settings Commands
// ============================================================================

#[tauri::command]
#[specta::specta]
pub fn change_ptt_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let _quiesce = quiesce_transcription_inputs(&app, "change push-to-talk mode")?;
    ensure_no_active_recording("change push-to-talk mode", &app)?;
    let mut settings = settings::get_settings(&app);
    settings.push_to_talk = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_smart_mouse_button_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.smart_mouse_button = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_smart_mouse_button_hold_ms_setting(
    app: AppHandle,
    hold_ms: u64,
) -> Result<(), String> {
    if !(100..=1_500).contains(&hold_ms) {
        return Err("Side-button hold delay must be between 100 and 1500 ms".to_string());
    }
    let mut settings = settings::get_settings(&app);
    settings.smart_mouse_button_hold_ms = hold_ms;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_audio_feedback_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.audio_feedback = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_audio_feedback_volume_setting(app: AppHandle, volume: f32) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.audio_feedback_volume = volume;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_sound_theme_setting(app: AppHandle, theme: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    let parsed = match theme.as_str() {
        "marimba" => SoundTheme::Marimba,
        "pop" => SoundTheme::Pop,
        "custom" => SoundTheme::Custom,
        other => {
            warn!("Invalid sound theme '{}', defaulting to marimba", other);
            SoundTheme::Marimba
        }
    };
    settings.sound_theme = parsed;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_translate_to_english_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.translate_to_english = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_selected_language_setting(app: AppHandle, language: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.selected_language = language;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_debug_mode_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.debug_mode = enabled;
    settings::write_settings(&app, settings);

    // Keep webview log streaming in sync: the live log viewer only exists in
    // debug mode, so logs are forwarded to the frontend only while it is on.
    crate::WEBVIEW_LOG_STREAMING.store(enabled, std::sync::atomic::Ordering::Relaxed);

    // Emit event to notify frontend of debug mode change
    let _ = app.emit(
        "settings-changed",
        serde_json::json!({
            "setting": "debug_mode",
            "value": enabled
        }),
    );

    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn update_custom_words(app: AppHandle, words: Vec<String>) -> Result<(), String> {
    if words.len() > 200 {
        return Err("At most 200 custom words or phrases are allowed".to_string());
    }

    let mut normalized = Vec::with_capacity(words.len());
    let mut seen = std::collections::HashSet::new();
    for word in words {
        let word = word.split_whitespace().collect::<Vec<_>>().join(" ");
        if word.is_empty() || word.chars().count() > 50 {
            return Err("Custom words must be between 1 and 50 characters".to_string());
        }
        if word.chars().any(char::is_control) {
            return Err("A custom word contains an invalid character".to_string());
        }
        if !seen.insert(word.to_lowercase()) {
            return Err(format!("Custom word or phrase '{word}' is duplicated"));
        }
        normalized.push(word);
    }

    let mut settings = settings::get_settings(&app);
    settings.custom_words = normalized;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn update_word_replacements(
    app: AppHandle,
    replacements: Vec<WordReplacement>,
) -> Result<(), String> {
    const MAX_RULES: usize = 100;
    const MAX_FROM_CHARS: usize = 100;
    const MAX_TO_CHARS: usize = 200;

    if replacements.len() > MAX_RULES {
        return Err(format!("At most {MAX_RULES} word replacements are allowed"));
    }

    let mut normalized = Vec::with_capacity(replacements.len());
    let mut seen = std::collections::HashSet::new();
    for replacement in replacements {
        let from = replacement.from.trim().to_string();
        let to = replacement.to.trim().to_string();
        if from.is_empty() {
            return Err("A word replacement cannot have an empty source".to_string());
        }
        if from.chars().count() > MAX_FROM_CHARS || to.chars().count() > MAX_TO_CHARS {
            return Err("A word replacement is too long".to_string());
        }
        if from.contains('\0') || to.contains('\0') {
            return Err("A word replacement contains an invalid character".to_string());
        }
        if !seen.insert(from.to_lowercase()) {
            return Err(format!("A replacement for '{from}' already exists"));
        }
        normalized.push(WordReplacement { from, to });
    }

    let mut settings = settings::get_settings(&app);
    settings.word_replacements = normalized;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_word_correction_threshold_setting(
    app: AppHandle,
    threshold: f64,
) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.word_correction_threshold = threshold;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_extra_recording_buffer_setting(app: AppHandle, ms: u64) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.extra_recording_buffer_ms = ms;
    settings::write_settings(&app, settings);
    Ok(())
}

/// Keep this many milliseconds of audio from before a recording starts.
///
/// Applied to the live recorder as well as persisted, so the change takes
/// effect without reopening the microphone.
#[tauri::command]
#[specta::specta]
pub fn change_pre_roll_setting(app: AppHandle, ms: u64) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.pre_roll_ms = ms;
    settings::write_settings(&app, settings);

    app.state::<std::sync::Arc<crate::managers::audio::AudioRecordingManager>>()
        .update_pre_roll_ms(ms);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_paste_delay_ms_setting(app: AppHandle, ms: u64) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.paste_delay_ms = ms;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_paste_delay_after_ms_setting(app: AppHandle, ms: u64) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.paste_delay_after_ms = ms;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_reliable_paste_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.reliable_paste = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_paste_method_setting(app: AppHandle, method: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    let parsed = match method.as_str() {
        "ctrl_v" => PasteMethod::CtrlV,
        "direct" => PasteMethod::Direct,
        "none" => PasteMethod::None,
        "shift_insert" => PasteMethod::ShiftInsert,
        "ctrl_shift_v" => PasteMethod::CtrlShiftV,
        "external_script" => PasteMethod::ExternalScript,
        other => {
            warn!("Invalid paste method '{}', defaulting to ctrl_v", other);
            PasteMethod::CtrlV
        }
    };
    settings.paste_method = parsed;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn get_available_typing_tools() -> Vec<String> {
    #[cfg(target_os = "linux")]
    {
        crate::clipboard::get_available_typing_tools()
    }
    #[cfg(not(target_os = "linux"))]
    {
        vec!["auto".to_string()]
    }
}

#[tauri::command]
#[specta::specta]
pub fn change_typing_tool_setting(app: AppHandle, tool: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    let parsed = match tool.as_str() {
        "auto" => TypingTool::Auto,
        "wtype" => TypingTool::Wtype,
        "kwtype" => TypingTool::Kwtype,
        "dotool" => TypingTool::Dotool,
        "ydotool" => TypingTool::Ydotool,
        "xdotool" => TypingTool::Xdotool,
        other => {
            warn!("Invalid typing tool '{}', defaulting to auto", other);
            TypingTool::Auto
        }
    };
    settings.typing_tool = parsed;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_external_script_path_setting(
    app: AppHandle,
    path: Option<String>,
) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.external_script_path = path;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_external_script_uses_stdin_setting(
    app: AppHandle,
    enabled: bool,
) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.external_script_uses_stdin = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_clipboard_handling_setting(app: AppHandle, handling: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    let parsed = match handling.as_str() {
        "dont_modify" => ClipboardHandling::DontModify,
        "copy_to_clipboard" => ClipboardHandling::CopyToClipboard,
        other => {
            warn!(
                "Invalid clipboard handling '{}', defaulting to dont_modify",
                other
            );
            ClipboardHandling::DontModify
        }
    };
    settings.clipboard_handling = parsed;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_auto_submit_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.auto_submit = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_auto_submit_key_setting(app: AppHandle, key: String) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    let parsed = match key.as_str() {
        "enter" => AutoSubmitKey::Enter,
        "ctrl_enter" => AutoSubmitKey::CtrlEnter,
        "cmd_enter" => AutoSubmitKey::CmdEnter,
        other => {
            warn!("Invalid auto submit key '{}', defaulting to enter", other);
            AutoSubmitKey::Enter
        }
    };
    settings.auto_submit_key = parsed;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_experimental_enabled_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.experimental_enabled = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_mute_while_recording_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.mute_while_recording = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_append_trailing_space_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.append_trailing_space = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_lazy_stream_close_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.lazy_stream_close = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_vad_enabled_setting(app: AppHandle, enabled: bool) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.vad_enabled = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_filler_word_removal_enabled_setting(
    app: AppHandle,
    enabled: bool,
) -> Result<(), String> {
    let mut settings = settings::get_settings(&app);
    settings.filler_word_removal_enabled = enabled;
    settings::write_settings(&app, settings);
    Ok(())
}

/// Save accelerator settings and make the next model use reload with them.
/// The currently running transcription, if any, keeps its existing engine.
fn save_accelerator_and_reload_next_use(app: &AppHandle, s: settings::AppSettings) {
    settings::write_settings(app, s);

    let tm = app.state::<std::sync::Arc<crate::managers::transcription::TranscriptionManager>>();
    tm.reload_model_on_next_use();
}

#[tauri::command]
#[specta::specta]
pub fn change_transcribe_accelerator_setting(
    app: AppHandle,
    accelerator: settings::TranscribeAcceleratorSetting,
) -> Result<(), String> {
    let mut s = settings::get_settings(&app);
    s.transcribe_accelerator = accelerator;
    save_accelerator_and_reload_next_use(&app, s);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_ort_accelerator_setting(
    app: AppHandle,
    accelerator: settings::OrtAcceleratorSetting,
) -> Result<(), String> {
    let mut s = settings::get_settings(&app);
    s.ort_accelerator = accelerator;
    save_accelerator_and_reload_next_use(&app, s);
    Ok(())
}

#[tauri::command]
#[specta::specta]
pub fn change_transcribe_gpu_device(app: AppHandle, device: i32) -> Result<(), String> {
    let mut s = settings::get_settings(&app);
    s.transcribe_gpu_device = device;
    save_accelerator_and_reload_next_use(&app, s);
    Ok(())
}

/// Return which accelerators and GPU devices are available for this build.
///
/// First-call cost is dominated by enumerating GPU devices through the
/// transcribe.cpp Metal/Vulkan backend, which loads dynamic libraries and
/// probes hardware. Run it on the blocking pool so the webview thread
/// stays responsive — see also the startup pre-warm in `lib.rs`.
#[tauri::command]
#[specta::specta]
pub async fn get_available_accelerators() -> crate::managers::transcription::AvailableAccelerators {
    tauri::async_runtime::spawn_blocking(crate::managers::transcription::get_available_accelerators)
        .await
        .expect("get_available_accelerators panicked")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keyboard_implementation_parser_is_strict() {
        assert_eq!(
            parse_keyboard_implementation("tauri").unwrap(),
            KeyboardImplementation::Tauri
        );
        assert_eq!(
            parse_keyboard_implementation("kora_keys").unwrap(),
            KeyboardImplementation::KoraKeys
        );
        assert!(parse_keyboard_implementation("Tauri").is_err());
        assert!(parse_keyboard_implementation("unknown").is_err());
    }

    #[test]
    fn capture_owner_releases_without_wedging_retries() {
        let mut state = ShortcutCaptureState::default();
        state.claim("transcribe").unwrap();
        assert!(state.claim("cancel").is_err());
        assert!(state.verify("cancel").is_err());
        assert!(!state.release("cancel"));
        assert!(state.release("transcribe"));
        assert!(!state.verify("transcribe").unwrap());
        state.claim("cancel").unwrap();
    }

    #[test]
    fn implementation_plan_resets_invalid_shortcuts_before_transition() {
        let mut target = settings::get_default_settings();
        let expected = target.bindings["transcribe"].default_binding.clone();
        target
            .bindings
            .get_mut("transcribe")
            .unwrap()
            .current_binding = "fn".to_string();

        let (prepared, reset) =
            prepare_settings_for_implementation(target, KeyboardImplementation::Tauri).unwrap();
        assert!(reset.iter().any(|id| id == "transcribe"));
        assert_eq!(prepared.bindings["transcribe"].current_binding, expected);
    }

    #[test]
    fn active_binding_plan_excludes_dynamic_and_disabled_bindings() {
        let settings = settings::get_default_settings();
        let active = active_bindings(&settings);
        assert!(active.iter().all(|binding| binding.id != "cancel"));
    }
}
