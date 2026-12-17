//! Tauri global-shortcut implementation
//!
//! This module provides shortcut functionality using Tauri's built-in
//! global-shortcut plugin.

use log::{debug, error, warn};
use std::collections::HashMap;
use std::sync::{Mutex, MutexGuard, OnceLock};
use tauri::AppHandle;
use tauri_plugin_global_shortcut::{GlobalShortcutExt, Shortcut, ShortcutState};

#[cfg(not(target_os = "linux"))]
use crate::settings::get_settings;
use crate::settings::{self, ShortcutBinding};

use super::handler::handle_shortcut_event;

static REGISTERED_BINDINGS: OnceLock<Mutex<HashMap<String, Shortcut>>> = OnceLock::new();

fn registered_bindings() -> MutexGuard<'static, HashMap<String, Shortcut>> {
    REGISTERED_BINDINGS
        .get_or_init(|| Mutex::new(HashMap::new()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

/// Initialize shortcuts using Tauri's global-shortcut plugin
pub fn init_shortcuts(app: &AppHandle) -> Result<(), String> {
    let default_bindings = settings::get_default_settings().bindings;
    let user_settings = settings::load_or_create_app_settings(app);

    // Register all default shortcuts, applying user customizations
    let mut registered = Vec::new();
    for (id, default_binding) in default_bindings {
        if id == "cancel" {
            continue; // Skip cancel shortcut, it will be registered dynamically
        }
        let binding = user_settings
            .bindings
            .get(&id)
            .cloned()
            .unwrap_or(default_binding);

        // initialize_shortcuts is an IPC command and may be invoked twice
        // before its marker state is installed. Preserve registrations made by
        // the first call instead of treating the second as a duplicate failure.
        if registration_status(app, &binding)? {
            continue;
        }

        if let Err(error) = register_shortcut(app, binding.clone()) {
            for prior in registered.into_iter().rev() {
                if let Err(rollback_error) = unregister_shortcut(app, prior) {
                    error!("Failed to roll back shortcut initialization: {rollback_error}");
                }
            }
            return Err(format!(
                "Failed to register shortcut '{id}' during initialization: {error}"
            ));
        }
        registered.push(binding);
    }
    Ok(())
}

/// Validate a shortcut string for the Tauri global-shortcut implementation.
/// Tauri requires at least one non-modifier key and doesn't support the fn key.
pub fn validate_shortcut(raw: &str) -> Result<(), String> {
    if raw.trim().is_empty() {
        return Err("Shortcut cannot be empty".into());
    }

    let modifiers = [
        "ctrl", "control", "shift", "alt", "option", "meta", "command", "cmd", "super", "win",
        "windows",
    ];

    // Check for fn key which Tauri doesn't support
    let parts: Vec<String> = raw.split('+').map(|p| p.trim().to_lowercase()).collect();
    for part in &parts {
        if part == "fn" || part == "function" {
            return Err("The 'fn' key is not supported by Tauri global shortcuts".into());
        }
    }

    // Check for at least one non-modifier key
    let has_non_modifier = parts.iter().any(|part| !modifiers.contains(&part.as_str()));

    if !has_non_modifier {
        return Err("Tauri shortcuts must include a main key (letter, number, F-key, etc.) in addition to modifiers".into());
    }

    raw.parse::<Shortcut>()
        .map(|_| ())
        .map_err(|error| format!("Invalid Tauri shortcut '{raw}': {error}"))
}

/// Register a shortcut using Tauri's global-shortcut plugin
pub fn register_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    // Validate for Tauri requirements
    if let Err(e) = validate_shortcut(&binding.current_binding) {
        warn!(
            "register_tauri_shortcut validation error for binding '{}': {}",
            binding.current_binding, e
        );
        return Err(e);
    }

    // Parse shortcut and return error if it fails
    let shortcut = match binding.current_binding.parse::<Shortcut>() {
        Ok(s) => s,
        Err(e) => {
            let error_msg = format!(
                "Failed to parse shortcut '{}': {}",
                binding.current_binding, e
            );
            error!("register_tauri_shortcut parse error: {}", error_msg);
            return Err(error_msg);
        }
    };

    let mut registered = registered_bindings();
    if let Some(existing) = registered.get(&binding.id) {
        return Err(if existing == &shortcut {
            format!(
                "Binding '{}' is already registered with shortcut '{}'",
                binding.id, binding.current_binding
            )
        } else {
            format!(
                "Binding '{}' is still registered with a different shortcut",
                binding.id
            )
        });
    }

    // Prevent duplicate registrations that would silently shadow one another.
    // The plugin-level check also catches shortcuts registered outside this
    // module, which are never safe to claim as this binding's own callback.
    if app.global_shortcut().is_registered(shortcut) {
        let error_msg = format!("Shortcut '{}' is already in use", binding.current_binding);
        warn!("register_tauri_shortcut duplicate error: {}", error_msg);
        return Err(error_msg);
    }

    // Clone binding.id for use in the closure
    let binding_id_for_closure = binding.id.clone();

    app.global_shortcut()
        .on_shortcut(shortcut, move |app_handle, scut, event| {
            if scut == &shortcut {
                let shortcut_string = scut.into_string();
                let is_pressed = event.state == ShortcutState::Pressed;
                // Mirrors the Kora keys event log line; the distinct prefix
                // makes it possible to tell which backend fired a shortcut
                // (e.g. when diagnosing the Secure Input fallback)
                debug!(
                    "tauri global-shortcut event: binding={}, shortcut={}, state={:?}",
                    binding_id_for_closure, shortcut_string, event.state
                );
                handle_shortcut_event(
                    app_handle,
                    &binding_id_for_closure,
                    &shortcut_string,
                    is_pressed,
                );
            }
        })
        .map_err(|e| {
            let error_msg = format!(
                "Couldn't register shortcut '{}': {}",
                binding.current_binding, e
            );
            error!("register_tauri_shortcut registration error: {}", error_msg);
            error_msg
        })?;

    registered.insert(binding.id, shortcut);
    Ok(())
}

pub fn registration_status(app: &AppHandle, binding: &ShortcutBinding) -> Result<bool, String> {
    let shortcut = binding
        .current_binding
        .parse::<Shortcut>()
        .map_err(|error| {
            format!(
                "Failed to parse shortcut '{}' while checking registration: {error}",
                binding.current_binding
            )
        })?;
    let native_registered = app.global_shortcut().is_registered(shortcut);
    let registered = registered_bindings();
    match registered.get(&binding.id) {
        None if !native_registered => Ok(false),
        None => Err(format!(
            "Shortcut '{}' is registered without ownership metadata",
            binding.current_binding
        )),
        Some(existing) if existing != &shortcut => Err(format!(
            "Binding '{}' is tracked with a different shortcut",
            binding.id
        )),
        Some(_) if !native_registered => Err(format!(
            "Binding '{}' is tracked but no longer registered natively",
            binding.id
        )),
        Some(_) => Ok(true),
    }
}

pub fn shortcuts_equivalent(left: &str, right: &str) -> bool {
    match (left.parse::<Shortcut>(), right.parse::<Shortcut>()) {
        (Ok(left), Ok(right)) => left == right,
        _ => left.trim().eq_ignore_ascii_case(right.trim()),
    }
}

/// Unregister a shortcut from Tauri's global-shortcut plugin
pub fn unregister_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    let shortcut = match binding.current_binding.parse::<Shortcut>() {
        Ok(s) => s,
        Err(e) => {
            let error_msg = format!(
                "Failed to parse shortcut '{}' for unregistration: {}",
                binding.current_binding, e
            );
            error!("unregister_tauri_shortcut parse error: {}", error_msg);
            return Err(error_msg);
        }
    };

    let mut registered = registered_bindings();
    match registered.get(&binding.id) {
        None if !app.global_shortcut().is_registered(shortcut) => return Ok(()),
        None => {
            return Err(format!(
                "Refusing to unregister unowned shortcut '{}'",
                binding.current_binding
            ));
        }
        Some(existing) if existing != &shortcut => {
            return Err(format!(
                "Binding '{}' is registered with a different shortcut",
                binding.id
            ));
        }
        Some(_) => {}
    }

    app.global_shortcut().unregister(shortcut).map_err(|e| {
        let error_msg = format!(
            "Failed to unregister shortcut '{}': {}",
            binding.current_binding, e
        );
        error!("unregister_tauri_shortcut error: {}", error_msg);
        error_msg
    })?;

    registered.remove(&binding.id);
    Ok(())
}

/// Register the cancel shortcut (called when recording starts)
pub fn register_cancel_shortcut(app: &AppHandle) {
    // Cancel shortcut is disabled on Linux due to instability with dynamic shortcut registration
    #[cfg(target_os = "linux")]
    {
        let _ = app;
        return;
    }

    #[cfg(not(target_os = "linux"))]
    {
        if let Some(cancel_binding) = get_settings(app).bindings.get("cancel").cloned() {
            if let Err(e) = register_shortcut(app, cancel_binding) {
                error!("Failed to register cancel shortcut: {}", e);
            }
        }
    }
}

/// Unregister the cancel shortcut (called when recording stops)
pub fn unregister_cancel_shortcut(app: &AppHandle) {
    // Cancel shortcut is disabled on Linux due to instability with dynamic shortcut registration
    #[cfg(target_os = "linux")]
    {
        let _ = app;
        return;
    }

    #[cfg(not(target_os = "linux"))]
    {
        if let Some(cancel_binding) = get_settings(app).bindings.get("cancel").cloned() {
            // It may already be absent after an interrupted recording.
            if registration_status(app, &cancel_binding).unwrap_or(false) {
                let _ = unregister_shortcut(app, cancel_binding);
            }
        }
    }
}
