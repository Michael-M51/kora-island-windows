//! Kora keys: the default shortcut implementation
//!
//! This module provides an alternative to Tauri's global-shortcut plugin
//! using the Kora keys library for more control over keyboard events.
//!
//! ## Architecture
//!
//! The implementation uses a dedicated manager thread that owns the `HotkeyManager`:
//!
//! ```text
//! ┌─────────────────┐     commands      ┌──────────────────────┐
//! │   Main Thread   │ ───────────────▶ │   Manager Thread     │
//! │                 │   (via channel)   │                      │
//! │ - register()    │                   │ - owns HotkeyManager │
//! │ - unregister()  │                   │ - polls for events   │
//! └─────────────────┘                   │ - dispatches actions │
//!                                       └──────────────────────┘
//! ```
//!
//! This design ensures thread-safety since `HotkeyManager` is only accessed
//! from a single thread. Commands (register/unregister) are sent via an mpsc
//! channel and responses are synchronously awaited.
//!
//! ## Recording Mode
//!
//! For UI key capture, a separate `KeyboardListener` is created on-demand and
//! polled from a dedicated recording thread. Events are emitted to the frontend
//! via Tauri's event system.

use kora_keys::{Hotkey, HotkeyId, HotkeyManager, HotkeyState, KeyboardListener};
use log::{debug, error, info};
use serde::Serialize;
use specta::Type;
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use tauri::{AppHandle, Emitter, Manager};

use crate::settings::{self, get_settings, ShortcutBinding};

use super::handler::handle_shortcut_event;

/// Commands that can be sent to the hotkey manager thread
enum ManagerCommand {
    Register {
        binding_id: String,
        hotkey_string: String,
        response: Sender<Result<(), String>>,
    },
    Unregister {
        binding_id: String,
        response: Sender<Result<(), String>>,
    },
    IsRegistered {
        binding_id: String,
        hotkey_string: String,
        response: Sender<Result<bool, String>>,
    },
    Shutdown,
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct HotkeyDispatchEvent {
    binding_id: String,
    hotkey_string: String,
    is_pressed: bool,
}

/// Run shortcut actions away from the thread that owns `HotkeyManager`.
///
/// Actions such as Cancel synchronously unregister their own shortcut. If they
/// run on the manager thread, that round trip waits for a command which only
/// the blocked manager can service. A single FIFO worker avoids that
/// self-deadlock while preserving the native event order.
fn spawn_event_dispatcher<F>(mut dispatch: F) -> (Sender<HotkeyDispatchEvent>, JoinHandle<()>)
where
    F: FnMut(HotkeyDispatchEvent) + Send + 'static,
{
    let (event_tx, event_rx) = mpsc::channel();
    let handle = thread::spawn(move || {
        while let Ok(event) = event_rx.recv() {
            dispatch(event);
        }
    });
    (event_tx, handle)
}

/// State for the Kora keys shortcut manager
pub struct KeysState {
    /// Channel to send commands to the manager thread (wrapped in Mutex for Sync)
    command_sender: Mutex<Sender<ManagerCommand>>,
    /// Handle to the manager thread (wrapped in Mutex for Sync, allows proper join on drop)
    thread_handle: Mutex<Option<JoinHandle<()>>>,
    /// Recording listener for UI key capture (only active during recording)
    recording_listener: Mutex<Option<KeyboardListener>>,
    /// Flag indicating if we're in recording mode
    is_recording: AtomicBool,
    /// The binding ID being recorded (if any)
    recording_binding_id: Mutex<Option<String>>,
    /// Serializes recorder lifecycle changes independently of registry changes.
    recording_operation: Mutex<()>,
    /// Monotonic recorder session. Every loop owns one generation, so a rapid
    /// stop/start cannot revive an older thread and let it drain the new
    /// listener concurrently.
    recording_generation: Arc<AtomicU64>,
}

/// Key event sent to frontend during recording mode
#[derive(Debug, Clone, Serialize, Type)]
pub struct FrontendKeyEvent {
    /// Currently pressed modifier keys
    pub modifiers: Vec<String>,
    /// The key that was pressed (if any)
    pub key: Option<String>,
    /// Whether this is a key down event
    pub is_key_down: bool,
    /// The full hotkey string (e.g., "option+space")
    pub hotkey_string: String,
}

impl KeysState {
    /// Create a new KeysState
    pub fn new(app: AppHandle) -> Result<Self, String> {
        let (cmd_tx, cmd_rx) = mpsc::channel::<ManagerCommand>();

        // Start the manager thread
        let app_clone = app.clone();
        let thread_handle = thread::spawn(move || {
            Self::manager_thread(cmd_rx, app_clone);
        });

        Ok(Self {
            command_sender: Mutex::new(cmd_tx),
            thread_handle: Mutex::new(Some(thread_handle)),
            recording_listener: Mutex::new(None),
            is_recording: AtomicBool::new(false),
            recording_binding_id: Mutex::new(None),
            recording_operation: Mutex::new(()),
            recording_generation: Arc::new(AtomicU64::new(0)),
        })
    }

    /// The main manager thread - owns the HotkeyManager and processes commands
    fn manager_thread(cmd_rx: Receiver<ManagerCommand>, app: AppHandle) {
        info!("Kora keys manager thread started");

        // Create the HotkeyManager in this thread
        let manager = match HotkeyManager::new_with_blocking() {
            Ok(m) => m,
            Err(e) => {
                error!("Failed to create HotkeyManager: {}", e);
                return;
            }
        };

        // Maps binding IDs to HotkeyIds and hotkey strings
        let mut binding_to_hotkey: HashMap<String, HotkeyId> = HashMap::new();
        let mut hotkey_to_binding: HashMap<HotkeyId, (String, String)> = HashMap::new(); // (binding_id, hotkey_string)

        let dispatch_app = app.clone();
        let (event_tx, event_thread) = spawn_event_dispatcher(move |event| {
            handle_shortcut_event(
                &dispatch_app,
                &event.binding_id,
                &event.hotkey_string,
                event.is_pressed,
            );
        });

        'manager: loop {
            // Check for hotkey events (non-blocking)
            while let Some(event) = manager.try_recv() {
                if let Some((binding_id, hotkey_string)) = hotkey_to_binding.get(&event.id) {
                    debug!(
                        "Kora keys event: binding={}, hotkey={}, state={:?}",
                        binding_id, hotkey_string, event.state
                    );
                    let is_pressed = event.state == HotkeyState::Pressed;
                    if event_tx
                        .send(HotkeyDispatchEvent {
                            binding_id: binding_id.clone(),
                            hotkey_string: hotkey_string.clone(),
                            is_pressed,
                        })
                        .is_err()
                    {
                        error!("Kora keys event dispatcher stopped unexpectedly");
                        break 'manager;
                    }
                }
            }

            // Check for commands (non-blocking with timeout)
            match cmd_rx.recv_timeout(std::time::Duration::from_millis(10)) {
                Ok(cmd) => match cmd {
                    ManagerCommand::Register {
                        binding_id,
                        hotkey_string,
                        response,
                    } => {
                        let result = Self::do_register(
                            &manager,
                            &mut binding_to_hotkey,
                            &mut hotkey_to_binding,
                            &binding_id,
                            &hotkey_string,
                        );
                        let _ = response.send(result);
                    }
                    ManagerCommand::Unregister {
                        binding_id,
                        response,
                    } => {
                        let result = Self::do_unregister(
                            &manager,
                            &mut binding_to_hotkey,
                            &mut hotkey_to_binding,
                            &binding_id,
                        );
                        let _ = response.send(result);
                    }
                    ManagerCommand::IsRegistered {
                        binding_id,
                        hotkey_string,
                        response,
                    } => {
                        let result = Self::do_is_registered(
                            &binding_to_hotkey,
                            &hotkey_to_binding,
                            &binding_id,
                            &hotkey_string,
                        );
                        let _ = response.send(result);
                    }
                    ManagerCommand::Shutdown => {
                        info!("Kora keys manager thread shutting down");
                        break;
                    }
                },
                Err(mpsc::RecvTimeoutError::Timeout) => {
                    // No command, continue
                }
                Err(mpsc::RecvTimeoutError::Disconnected) => {
                    info!("Command channel disconnected, shutting down");
                    break;
                }
            }
        }

        // Closing the FIFO lets the dispatcher finish every event already
        // accepted by the manager before the backend shuts down. Close the
        // command receiver first: if an in-flight action tries a final registry
        // round trip after Shutdown, it must fail promptly instead of waiting
        // on a manager which has already left its command loop.
        drop(event_tx);
        drop(cmd_rx);
        if event_thread.join().is_err() {
            error!("Kora keys event dispatcher panicked");
        }

        info!("Kora keys manager thread stopped");
    }

    /// Register a hotkey
    fn do_register(
        manager: &HotkeyManager,
        binding_to_hotkey: &mut HashMap<String, HotkeyId>,
        hotkey_to_binding: &mut HashMap<HotkeyId, (String, String)>,
        binding_id: &str,
        hotkey_string: &str,
    ) -> Result<(), String> {
        let hotkey: Hotkey = hotkey_string
            .parse()
            .map_err(|e| format!("Failed to parse hotkey '{}': {}", hotkey_string, e))?;

        if let Some(existing_id) = binding_to_hotkey.get(binding_id) {
            let existing_shortcut = hotkey_to_binding
                .get(existing_id)
                .map(|(_, shortcut)| shortcut.as_str());
            if existing_shortcut.is_some_and(|existing| {
                existing
                    .parse::<Hotkey>()
                    .is_ok_and(|registered| registered == hotkey)
            }) {
                debug!("Kora keys shortcut is already registered: {binding_id}");
                return Ok(());
            }
            return Err(format!(
                "Binding '{binding_id}' is still registered with a different shortcut"
            ));
        }

        let id = manager
            .register(hotkey)
            .map_err(|e| format!("Failed to register hotkey: {}", e))?;

        binding_to_hotkey.insert(binding_id.to_string(), id);
        hotkey_to_binding.insert(id, (binding_id.to_string(), hotkey_string.to_string()));

        debug!(
            "Registered Kora keys shortcut: {} -> {:?}",
            binding_id, hotkey
        );
        Ok(())
    }

    fn do_is_registered(
        binding_to_hotkey: &HashMap<String, HotkeyId>,
        hotkey_to_binding: &HashMap<HotkeyId, (String, String)>,
        binding_id: &str,
        hotkey_string: &str,
    ) -> Result<bool, String> {
        let requested: Hotkey = hotkey_string
            .parse()
            .map_err(|error| format!("Failed to parse hotkey '{hotkey_string}': {error}"))?;
        let Some(hotkey_id) = binding_to_hotkey.get(binding_id) else {
            return Ok(false);
        };
        let Some((registered_binding, registered_shortcut)) = hotkey_to_binding.get(hotkey_id)
        else {
            return Err(format!(
                "Kora keys registry is inconsistent for binding '{binding_id}'"
            ));
        };
        if registered_binding != binding_id {
            return Err(format!(
                "Kora keys registry maps binding '{binding_id}' to '{registered_binding}'"
            ));
        }
        let registered: Hotkey = registered_shortcut.parse().map_err(|error| {
            format!("Registered Kora keys shortcut '{registered_shortcut}' is invalid: {error}")
        })?;
        if registered == requested {
            Ok(true)
        } else {
            Err(format!(
                "Binding '{binding_id}' is registered with a different shortcut"
            ))
        }
    }

    /// Unregister a hotkey
    fn do_unregister(
        manager: &HotkeyManager,
        binding_to_hotkey: &mut HashMap<String, HotkeyId>,
        hotkey_to_binding: &mut HashMap<HotkeyId, (String, String)>,
        binding_id: &str,
    ) -> Result<(), String> {
        if let Some(id) = binding_to_hotkey.get(binding_id).copied() {
            manager
                .unregister(id)
                .map_err(|e| format!("Failed to unregister hotkey: {}", e))?;
            binding_to_hotkey.remove(binding_id);
            hotkey_to_binding.remove(&id);
            debug!("Unregistered Kora keys shortcut: {}", binding_id);
        }
        Ok(())
    }

    /// Register a shortcut binding
    pub fn register(&self, binding: &ShortcutBinding) -> Result<(), String> {
        let (tx, rx) = mpsc::channel();
        self.command_sender
            .lock()
            .map_err(|_| "Failed to lock command_sender")?
            .send(ManagerCommand::Register {
                binding_id: binding.id.clone(),
                hotkey_string: binding.current_binding.clone(),
                response: tx,
            })
            .map_err(|_| "Failed to send register command")?;

        rx.recv()
            .map_err(|_| "Failed to receive register response")?
    }

    /// Unregister a shortcut binding
    pub fn unregister(&self, binding: &ShortcutBinding) -> Result<(), String> {
        let (tx, rx) = mpsc::channel();
        self.command_sender
            .lock()
            .map_err(|_| "Failed to lock command_sender")?
            .send(ManagerCommand::Unregister {
                binding_id: binding.id.clone(),
                response: tx,
            })
            .map_err(|_| "Failed to send unregister command")?;

        rx.recv()
            .map_err(|_| "Failed to receive unregister response")?
    }

    pub fn is_registered(&self, binding: &ShortcutBinding) -> Result<bool, String> {
        let (tx, rx) = mpsc::channel();
        self.command_sender
            .lock()
            .map_err(|_| "Failed to lock command_sender")?
            .send(ManagerCommand::IsRegistered {
                binding_id: binding.id.clone(),
                hotkey_string: binding.current_binding.clone(),
                response: tx,
            })
            .map_err(|_| "Failed to send registration query")?;

        rx.recv()
            .map_err(|_| "Failed to receive registration query response")?
    }

    /// Start recording mode for a specific binding
    pub fn start_recording(&self, app: &AppHandle, binding_id: String) -> Result<(), String> {
        let _operation = self
            .recording_operation
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        if self.is_recording.load(Ordering::SeqCst) {
            return Err("Already recording".into());
        }

        // Create a new keyboard listener for recording
        let listener = KeyboardListener::new()
            .map_err(|e| format!("Failed to create keyboard listener: {}", e))?;

        *self
            .recording_listener
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner()) = Some(listener);
        *self
            .recording_binding_id
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner()) = Some(binding_id);

        self.is_recording.store(true, Ordering::SeqCst);
        let session = self
            .recording_generation
            .fetch_add(1, Ordering::SeqCst)
            .wrapping_add(1);

        // Start a thread to emit key events to the frontend
        let app_clone = app.clone();
        let recording_generation = Arc::clone(&self.recording_generation);
        thread::spawn(move || {
            Self::recording_loop(app_clone, recording_generation, session);
        });

        debug!("Started Kora keys recording mode");
        Ok(())
    }

    /// Recording loop - emits key events to frontend during recording
    fn recording_loop(app: AppHandle, generation: Arc<AtomicU64>, session: u64) {
        while generation.load(Ordering::SeqCst) == session {
            let event = {
                let state = match app.try_state::<KeysState>() {
                    Some(s) => s,
                    None => break,
                };
                let listener = state.recording_listener.lock().ok();
                // Stop may have invalidated this loop and a new start may have
                // installed another listener while we waited for the lock.
                // Never let an old loop consume the new session's events.
                if generation.load(Ordering::SeqCst) != session {
                    break;
                }
                listener.as_ref().and_then(|l| l.as_ref()?.try_recv())
            };

            if let Some(key_event) = event {
                // Convert to frontend-friendly format
                let frontend_event = FrontendKeyEvent {
                    modifiers: modifiers_to_strings(key_event.modifiers),
                    key: key_event.key.map(|k| k.to_string().to_lowercase()),
                    is_key_down: key_event.is_key_down,
                    hotkey_string: key_event
                        .as_hotkey()
                        .map(|h| h.to_handy_string())
                        .unwrap_or_default(),
                };

                // Emit to frontend
                if let Err(e) = app.emit("key-capture", &frontend_event) {
                    error!("Failed to emit key event: {}", e);
                }
            } else {
                thread::sleep(std::time::Duration::from_millis(10));
            }
        }

        debug!("Recording loop ended");
    }

    /// Stop recording mode
    pub fn stop_recording(&self) -> Result<(), String> {
        let _operation = self
            .recording_operation
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        self.is_recording.store(false, Ordering::SeqCst);
        self.recording_generation.fetch_add(1, Ordering::SeqCst);

        *self
            .recording_listener
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner()) = None;
        *self
            .recording_binding_id
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner()) = None;

        debug!("Stopped Kora keys recording mode");
        Ok(())
    }
}

impl Drop for KeysState {
    fn drop(&mut self) {
        // Signal recording to stop
        self.recording_generation.fetch_add(1, Ordering::SeqCst);
        self.is_recording.store(false, Ordering::SeqCst);

        // Send shutdown command
        if let Ok(sender) = self.command_sender.lock() {
            let _ = sender.send(ManagerCommand::Shutdown);
        }

        // Wait for the manager thread to finish
        if let Ok(mut handle) = self.thread_handle.lock() {
            if let Some(h) = handle.take() {
                let _ = h.join();
            }
        }
    }
}

/// Convert Kora keys Modifiers to a list of strings
fn modifiers_to_strings(modifiers: kora_keys::Modifiers) -> Vec<String> {
    let mut result = Vec::new();

    if modifiers.contains(kora_keys::Modifiers::CTRL) {
        result.push("ctrl".to_string());
    }
    if modifiers.contains(kora_keys::Modifiers::OPT) {
        #[cfg(target_os = "macos")]
        result.push("option".to_string());
        #[cfg(not(target_os = "macos"))]
        result.push("alt".to_string());
    }
    if modifiers.contains(kora_keys::Modifiers::SHIFT) {
        result.push("shift".to_string());
    }
    if modifiers.contains(kora_keys::Modifiers::CMD) {
        #[cfg(target_os = "macos")]
        result.push("command".to_string());
        #[cfg(not(target_os = "macos"))]
        result.push("super".to_string());
    }
    if modifiers.contains(kora_keys::Modifiers::FN) {
        result.push("fn".to_string());
    }

    result
}

/// Validate a shortcut string for the Kora keys implementation.
/// Kora keys is more permissive: allows modifier-only combos and the fn key.
pub fn validate_shortcut(raw: &str) -> Result<(), String> {
    if raw.trim().is_empty() {
        return Err("Shortcut cannot be empty".into());
    }
    // Kora keys accepts modifier-only, key-only, and modifier+key combos
    // Just verify the string is parseable
    raw.parse::<Hotkey>()
        .map(|_| ())
        .map_err(|e| format!("Invalid shortcut for Kora keys: {}", e))
}

/// Initialize Kora keys shortcuts
pub fn init_shortcuts(app: &AppHandle) -> Result<(), String> {
    ensure_initialized(app)?;
    let state = app
        .try_state::<KeysState>()
        .ok_or("KeysState not initialized")?;

    let default_bindings = settings::get_default_settings().bindings;
    let user_settings = settings::load_or_create_app_settings(app);
    let mut newly_registered = Vec::new();

    // Register all bindings except cancel (which is dynamic)
    for (id, default_binding) in default_bindings {
        if id == "cancel" {
            continue;
        }

        let binding = user_settings
            .bindings
            .get(&id)
            .cloned()
            .unwrap_or(default_binding);

        let result = state.is_registered(&binding).and_then(|registered| {
            if registered {
                Ok(false)
            } else {
                state.register(&binding).map(|_| true)
            }
        });
        match result {
            Ok(true) => newly_registered.push(binding),
            Ok(false) => {}
            Err(error) => {
                let mut rollback_failures = Vec::new();
                for prior in newly_registered.iter().rev() {
                    if let Err(rollback_error) = state.unregister(prior) {
                        rollback_failures.push(format!("{}: {rollback_error}", prior.id));
                    }
                }
                return Err(format!(
                    "Failed to register Kora keys shortcut '{id}' during init: {error}{}",
                    if rollback_failures.is_empty() {
                        String::new()
                    } else {
                        format!(
                            "; initialization rollback also failed ({})",
                            rollback_failures.join("; ")
                        )
                    }
                ));
            }
        }
    }

    info!("Kora keys shortcuts initialized");
    Ok(())
}

/// Ensure the manager thread exists without registering any shortcuts. Runtime
/// implementation switching uses this to stage its target before removing the
/// currently working backend.
pub fn ensure_initialized(app: &AppHandle) -> Result<(), String> {
    if app.try_state::<KeysState>().is_some() {
        return Ok(());
    }

    let state = KeysState::new(app.clone())?;
    if app.manage(state) || app.try_state::<KeysState>().is_some() {
        Ok(())
    } else {
        Err("Failed to manage KeysState".to_string())
    }
}

/// Register the cancel shortcut (called when recording starts)
pub fn register_cancel_shortcut(app: &AppHandle) {
    // Disabled on Linux due to instability
    #[cfg(target_os = "linux")]
    {
        let _ = app;
        return;
    }

    #[cfg(not(target_os = "linux"))]
    {
        if let Some(cancel_binding) = get_settings(app).bindings.get("cancel").cloned() {
            if let Some(state) = app.try_state::<KeysState>() {
                if let Err(e) = state.register(&cancel_binding) {
                    error!("Failed to register cancel shortcut: {}", e);
                }
            }
        }
    }
}

/// Unregister the cancel shortcut (called when recording stops)
pub fn unregister_cancel_shortcut(app: &AppHandle) {
    #[cfg(target_os = "linux")]
    {
        let _ = app;
        return;
    }

    #[cfg(not(target_os = "linux"))]
    {
        if let Some(cancel_binding) = get_settings(app).bindings.get("cancel").cloned() {
            if let Some(state) = app.try_state::<KeysState>() {
                if state.is_registered(&cancel_binding).unwrap_or(false) {
                    let _ = state.unregister(&cancel_binding);
                }
            }
        }
    }
}

/// Register a shortcut
pub fn register_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    let state = app
        .try_state::<KeysState>()
        .ok_or("KeysState not initialized")?;
    state.register(&binding)
}

/// Unregister a shortcut
pub fn unregister_shortcut(app: &AppHandle, binding: ShortcutBinding) -> Result<(), String> {
    let state = app
        .try_state::<KeysState>()
        .ok_or("KeysState not initialized")?;
    state.unregister(&binding)
}

pub fn is_shortcut_registered(app: &AppHandle, binding: &ShortcutBinding) -> Result<bool, String> {
    let state = app
        .try_state::<KeysState>()
        .ok_or("KeysState not initialized")?;
    state.is_registered(binding)
}

/// Start key recording mode
#[tauri::command]
#[specta::specta]
pub fn start_key_recording(app: AppHandle, binding_id: String) -> Result<(), String> {
    let _quiesce = super::quiesce_transcription_inputs(&app, "record a shortcut")?;
    let _operation = super::lock_shortcut_registry();
    super::ensure_no_active_recording("record a shortcut", &app)?;
    let settings = get_settings(&app);
    if settings.keyboard_implementation != settings::KeyboardImplementation::KoraKeys {
        return Err("Kora keys is not the active shortcut engine".into());
    }

    // While Secure Input is active the tap receives no KeyDown/KeyUp, so the
    // recorder would silently capture just the modifier and overwrite the
    // binding with it (issue #1578). Refuse instead; the frontend maps this
    // marker to a localized explanation, and the noted impact makes the
    // warning banner appear with the full story.
    if crate::secure_input::is_enabled_now() {
        crate::secure_input::note_recorder_blocked(&app);
        return Err("secure-input-active".into());
    }

    let state = app
        .try_state::<KeysState>()
        .ok_or("KeysState not initialized")?;

    super::claim_shortcut_capture(&binding_id)?;

    // Suspend every registered shortcut so a combo that overlaps an existing
    // binding can't fire it (or have its keys swallowed) mid-capture.
    if let Err(error) = super::suspend_all_shortcuts(&app) {
        super::release_shortcut_capture(&binding_id);
        return Err(error);
    }

    let result = state.start_recording(&app, binding_id.clone());
    if let Err(start_error) = result {
        let cleanup_error = state.stop_recording().err();
        let resume_error = super::resume_all_shortcuts(&app).err();
        super::release_shortcut_capture(&binding_id);
        return Err(format!(
            "{start_error}{}{}",
            cleanup_error
                .map(|error| format!("; recorder cleanup also failed: {error}"))
                .unwrap_or_default(),
            resume_error
                .map(|error| format!("; restoring shortcuts also failed: {error}"))
                .unwrap_or_default()
        ));
    }
    Ok(())
}

/// Stop key recording mode
#[tauri::command]
#[specta::specta]
pub fn stop_key_recording(app: AppHandle, binding_id: String) -> Result<(), String> {
    let _operation = super::lock_shortcut_registry();

    let owned = super::verify_shortcut_capture(&binding_id)?;

    // Restore shortcuts from settings regardless of how recording ended.
    // A commit has already registered the new binding via change_binding;
    // re-registering it here fails cleanly and is ignored.
    let stop_result = app
        .try_state::<KeysState>()
        .ok_or_else(|| "KeysState not initialized".to_string())
        .and_then(|state| state.stop_recording());
    let resume_result = super::resume_all_shortcuts(&app);
    if owned {
        super::release_shortcut_capture(&binding_id);
    }
    match (stop_result, resume_result) {
        (Err(stop_error), Err(resume_error)) => Err(format!(
            "{stop_error}; additionally failed to restore shortcuts: {resume_error}"
        )),
        (Err(stop_error), Ok(())) => Err(stop_error),
        (Ok(()), Err(resume_error)) => Err(resume_error),
        (Ok(()), Ok(())) => Ok(()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn event_dispatcher_preserves_order_and_allows_manager_round_trips() {
        // Model a shortcut action (Cancel) which synchronously asks the manager
        // to mutate its registry before the action can finish.
        let (command_tx, command_rx) = mpsc::channel::<(String, Sender<()>)>();
        let (completed_tx, completed_rx) = mpsc::channel();
        let (event_tx, event_thread) = spawn_event_dispatcher(move |event| {
            let (response_tx, response_rx) = mpsc::channel();
            command_tx
                .send((event.binding_id.clone(), response_tx))
                .expect("fake manager should still be receiving commands");
            response_rx
                .recv_timeout(Duration::from_secs(3))
                .expect("manager round trip must not deadlock the dispatcher");
            completed_tx
                .send(event.binding_id)
                .expect("test should still be receiving completions");
        });

        for binding_id in ["cancel-1", "cancel-2"] {
            event_tx
                .send(HotkeyDispatchEvent {
                    binding_id: binding_id.to_string(),
                    hotkey_string: "Escape".to_string(),
                    is_pressed: true,
                })
                .unwrap();
        }

        for expected in ["cancel-1", "cancel-2"] {
            let (binding_id, response) = command_rx
                .recv_timeout(Duration::from_secs(3))
                .expect("dispatcher should issue its synchronous manager command");
            assert_eq!(binding_id, expected);
            response.send(()).unwrap();
            assert_eq!(
                completed_rx
                    .recv_timeout(Duration::from_secs(3))
                    .expect("dispatcher should finish after the manager responds"),
                expected
            );
        }

        drop(event_tx);
        event_thread.join().unwrap();
    }
}
