use crate::input::{self, EnigoState};
#[cfg(target_os = "linux")]
use crate::settings::TypingTool;
use crate::settings::{get_settings, AutoSubmitKey, ClipboardHandling, PasteMethod};
use enigo::{Enigo, Key};
use log::info;
use std::io::Write;
#[cfg(target_os = "linux")]
use std::os::unix::process::CommandExt;
use std::process::{Command, Stdio};
use std::sync::mpsc;
#[cfg(target_os = "linux")]
use std::sync::OnceLock;
use std::time::{Duration, Instant};
use tauri::{AppHandle, Manager};
use tauri_plugin_clipboard_manager::ClipboardExt;

#[cfg(target_os = "windows")]
use windows::Win32::System::DataExchange::GetClipboardSequenceNumber;

#[cfg(target_os = "linux")]
use crate::utils::{is_kde_wayland, is_wayland};

fn with_enigo<T>(
    app_handle: &AppHandle,
    f: impl FnOnce(&mut Enigo) -> Result<T, String>,
) -> Result<T, String> {
    let enigo_state = app_handle
        .try_state::<EnigoState>()
        .ok_or("Enigo state not initialized")?;
    let mut enigo = enigo_state
        .0
        .lock()
        .map_err(|e| format!("Failed to lock Enigo: {}", e))?;
    f(&mut enigo)
}

fn write_text_to_clipboard(app_handle: &AppHandle, text: &str) -> Result<(), String> {
    #[cfg(target_os = "linux")]
    if is_wayland() && is_wl_copy_available() {
        info!("Using wl-copy for clipboard write on Wayland");
        return write_clipboard_via_wl_copy(text);
    }

    app_handle
        .clipboard()
        .write_text(text)
        .map_err(|e| format!("Failed to write to clipboard: {}", e))
}

fn finish_clipboard_paste(
    paste_result: Result<(), String>,
    paste_delay_after_ms: u64,
    restore_clipboard: impl FnOnce(),
) -> Result<(), String> {
    std::thread::sleep(Duration::from_millis(paste_delay_after_ms));
    restore_clipboard();
    paste_result
}

#[cfg(target_os = "windows")]
fn current_clipboard_sequence() -> Option<u32> {
    Some(unsafe { GetClipboardSequenceNumber() })
}

#[cfg(not(target_os = "windows"))]
fn current_clipboard_sequence() -> Option<u32> {
    None
}

/// A sequence mismatch means another application (or the user) replaced our
/// temporary transcription after it was written. In that case restoring the old
/// clipboard would destroy the newer copy. Platforms without a sequence API
/// preserve the historical restoration behavior.
fn should_restore_clipboard(owned_sequence: Option<u32>, current_sequence: Option<u32>) -> bool {
    match (owned_sequence, current_sequence) {
        (Some(owned), Some(current)) => owned == current,
        _ => true,
    }
}

/// Pastes text using the clipboard: saves current content, writes text, sends paste keystroke, restores clipboard.
fn paste_via_clipboard(
    text: &str,
    app_handle: &AppHandle,
    paste_method: &PasteMethod,
    paste_delay_ms: u64,
    paste_delay_after_ms: u64,
) -> Result<(), String> {
    let clipboard = app_handle.clipboard();
    let saved_text = clipboard.read_text().ok().filter(|t| !t.is_empty());
    // Only probe for an image when there is no text to restore. Text is by far the
    // common case, and reading an image decodes the full bitmap, so this keeps the
    // text path exactly as cheap as it was before.
    let saved_image = if saved_text.is_none() {
        clipboard.read_image().ok().map(|image| image.to_owned())
    } else {
        None
    };

    // Write text to clipboard first
    write_text_to_clipboard(app_handle, text)?;
    let owned_clipboard_sequence = current_clipboard_sequence();

    std::thread::sleep(Duration::from_millis(paste_delay_ms));

    // Capture key injection errors so the original clipboard is restored before
    // propagating them to the caller.
    let paste_result = (|| -> Result<(), String> {
        // Send paste key combo
        #[cfg(target_os = "linux")]
        let key_combo_sent = try_send_key_combo_linux(paste_method)?;

        #[cfg(not(target_os = "linux"))]
        let key_combo_sent = false;

        // Fall back to enigo if no native tool handled it
        if !key_combo_sent {
            with_enigo(app_handle, |enigo| match paste_method {
                // The legacy path cannot detect a mistimed chord, so it keeps the
                // conservative 100ms modifier hold.
                PasteMethod::CtrlV => input::send_paste_ctrl_v(enigo, 100),
                PasteMethod::CtrlShiftV => input::send_paste_ctrl_shift_v(enigo, 100),
                PasteMethod::ShiftInsert => input::send_paste_shift_insert(enigo, 100),
                _ => Err("Invalid paste method for clipboard paste".into()),
            })?;
        }

        Ok(())
    })();

    finish_clipboard_paste(paste_result, paste_delay_after_ms, || {
        if !should_restore_clipboard(owned_clipboard_sequence, current_clipboard_sequence()) {
            info!("Clipboard changed during paste; preserving the newer clipboard contents");
            return;
        }

        // Restore original clipboard content even when key injection failed.
        // Text takes priority so this path stays identical to the previous behavior;
        // an image is only restored when the clipboard held no text at all, which is
        // the case that used to silently wipe screenshots.
        if let Some(clipboard_content) = saved_text {
            let _ = write_text_to_clipboard(app_handle, &clipboard_content);
        } else if let Some(image) = saved_image {
            info!("Restoring image to clipboard");
            let _ = clipboard.write_image(&image);
        } else {
            // Nothing was there to begin with — don't leave the transcription behind.
            let _ = clipboard.clear();
        }
    })
}

/// Attempts to send a key combination using Linux-native tools.
/// Returns `Ok(true)` if a native tool handled it, `Ok(false)` to fall back to enigo.
#[cfg(target_os = "linux")]
fn try_send_key_combo_linux(paste_method: &PasteMethod) -> Result<bool, String> {
    if is_wayland() {
        // Wayland: prefer wtype (but not on KDE), then dotool, then ydotool
        // Note: wtype doesn't work on KDE (no zwp_virtual_keyboard_manager_v1 support)
        if !is_kde_wayland() && is_wtype_available() {
            info!("Using wtype for key combo");
            send_key_combo_via_wtype(paste_method)?;
            return Ok(true);
        }
        if is_dotool_available() {
            info!("Using dotool for key combo");
            send_key_combo_via_dotool(paste_method)?;
            return Ok(true);
        }
        if is_ydotool_available() {
            info!("Using ydotool for key combo");
            send_key_combo_via_ydotool(paste_method)?;
            return Ok(true);
        }
    } else {
        // X11: prefer xdotool, then ydotool
        if is_xdotool_available() {
            info!("Using xdotool for key combo");
            send_key_combo_via_xdotool(paste_method)?;
            return Ok(true);
        }
        if is_ydotool_available() {
            info!("Using ydotool for key combo");
            send_key_combo_via_ydotool(paste_method)?;
            return Ok(true);
        }
    }

    Ok(false)
}

/// Attempts to type text directly using Linux-native tools.
/// Returns `Ok(true)` if a native tool handled it, `Ok(false)` to fall back to enigo.
#[cfg(target_os = "linux")]
fn try_direct_typing_linux(text: &str, preferred_tool: TypingTool) -> Result<bool, String> {
    // If user specified a tool, try only that one
    if preferred_tool != TypingTool::Auto {
        return match preferred_tool {
            TypingTool::Wtype if is_wtype_available() => {
                info!("Using user-specified wtype");
                type_text_via_wtype(text)?;
                Ok(true)
            }
            TypingTool::Kwtype if is_kwtype_available() => {
                info!("Using user-specified kwtype");
                type_text_via_kwtype(text)?;
                Ok(true)
            }
            TypingTool::Dotool if is_dotool_available() => {
                info!("Using user-specified dotool");
                type_text_via_dotool(text)?;
                Ok(true)
            }
            TypingTool::Ydotool if is_ydotool_available() => {
                info!("Using user-specified ydotool");
                type_text_via_ydotool(text)?;
                Ok(true)
            }
            TypingTool::Xdotool if is_xdotool_available() => {
                info!("Using user-specified xdotool");
                type_text_via_xdotool(text)?;
                Ok(true)
            }
            _ => Err(format!(
                "Typing tool {:?} is not available on this system",
                preferred_tool
            )),
        };
    }

    // Auto mode - existing fallback chain
    if is_wayland() {
        // KDE Wayland: prefer kwtype (uses KDE Fake Input protocol, supports umlauts)
        if is_kde_wayland() && is_kwtype_available() {
            info!("Using kwtype for direct text input on KDE Wayland");
            type_text_via_kwtype(text)?;
            return Ok(true);
        }
        // Wayland: prefer wtype, then dotool, then ydotool
        // Note: wtype doesn't work on KDE (no zwp_virtual_keyboard_manager_v1 support)
        if !is_kde_wayland() && is_wtype_available() {
            info!("Using wtype for direct text input");
            type_text_via_wtype(text)?;
            return Ok(true);
        }
        if is_dotool_available() {
            info!("Using dotool for direct text input");
            type_text_via_dotool(text)?;
            return Ok(true);
        }
        if is_ydotool_available() {
            info!("Using ydotool for direct text input");
            type_text_via_ydotool(text)?;
            return Ok(true);
        }
    } else {
        // X11: prefer xdotool, then ydotool
        if is_xdotool_available() {
            info!("Using xdotool for direct text input");
            type_text_via_xdotool(text)?;
            return Ok(true);
        }
        if is_ydotool_available() {
            info!("Using ydotool for direct text input");
            type_text_via_ydotool(text)?;
            return Ok(true);
        }
    }

    Ok(false)
}

/// Returns the list of available typing tools on this system.
/// Always includes "auto" as the first entry.
#[cfg(target_os = "linux")]
pub fn get_available_typing_tools() -> Vec<String> {
    let mut tools = vec!["auto".to_string()];
    if is_wtype_available() {
        tools.push("wtype".to_string());
    }
    if is_kwtype_available() {
        tools.push("kwtype".to_string());
    }
    if is_dotool_available() {
        tools.push("dotool".to_string());
    }
    if is_ydotool_available() {
        tools.push("ydotool".to_string());
    }
    if is_xdotool_available() {
        tools.push("xdotool".to_string());
    }
    tools
}

/// Check if wtype is available (Wayland text input tool)
#[cfg(target_os = "linux")]
fn is_wtype_available() -> bool {
    Command::new("which")
        .arg("wtype")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

/// Check if dotool is available (another Wayland text input tool)
#[cfg(target_os = "linux")]
fn is_dotool_available() -> bool {
    Command::new("which")
        .arg("dotool")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

#[cfg(target_os = "linux")]
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
enum YdotoolKeySyntax {
    Symbolic,
    RawKeycodes,
}

#[cfg(target_os = "linux")]
const YDOTOOL_UNKNOWN_HELP_FALLBACK: YdotoolKeySyntax = YdotoolKeySyntax::RawKeycodes;

#[cfg(target_os = "linux")]
static YDOTOOL_KEY_SYNTAX: OnceLock<YdotoolKeySyntax> = OnceLock::new();

/// Classifies `ydotool key --help` output without relying on version or distro metadata.
#[cfg(target_os = "linux")]
fn classify_ydotool_key_syntax(help: &str) -> Option<YdotoolKeySyntax> {
    let help = help.to_ascii_lowercase();

    // Check modern markers first in case a future help message mentions the legacy syntax.
    if help.contains("syntax: <keycode>:<pressed>")
        || help.contains("[keycodes]")
        || help.contains("using raw keycodes")
    {
        Some(YdotoolKeySyntax::RawKeycodes)
    } else if help.contains("separated by plus (+)")
        || (help.contains("<key sequence>") && help.contains("alt+r"))
    {
        Some(YdotoolKeySyntax::Symbolic)
    } else {
        None
    }
}

/// Detects and caches a recognized ydotool key syntax. Unknown or failed probes are not cached,
/// allowing a transient daemon or PATH problem to recover on a later paste attempt.
#[cfg(target_os = "linux")]
fn detect_ydotool_key_syntax() -> YdotoolKeySyntax {
    if let Some(syntax) = YDOTOOL_KEY_SYNTAX.get() {
        return *syntax;
    }

    match Command::new("ydotool").args(["key", "--help"]).output() {
        Ok(output) => {
            // ydotool 0.x writes help to stderr and its exit status varies by build.
            let mut help = String::from_utf8_lossy(&output.stdout).into_owned();
            if !help.is_empty() && !output.stderr.is_empty() {
                help.push('\n');
            }
            help.push_str(&String::from_utf8_lossy(&output.stderr));

            if let Some(syntax) = classify_ydotool_key_syntax(&help) {
                *YDOTOOL_KEY_SYNTAX.get_or_init(|| {
                    info!("Detected ydotool key syntax: {:?}", syntax);
                    syntax
                })
            } else {
                // Preserve Kora Voice's existing behavior and compatibility with current ydotool.
                log::warn!(
                    "Could not recognize ydotool key --help output (exit status {:?}); using raw-keycode syntax",
                    output.status.code()
                );
                YDOTOOL_UNKNOWN_HELP_FALLBACK
            }
        }
        Err(error) => {
            log::warn!(
                "Could not query ydotool key syntax: {}; using raw-keycode syntax",
                error
            );
            YDOTOOL_UNKNOWN_HELP_FALLBACK
        }
    }
}

/// Check if ydotool is available (uinput-based, works on both Wayland and X11)
#[cfg(target_os = "linux")]
fn is_ydotool_available() -> bool {
    Command::new("which")
        .arg("ydotool")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

#[cfg(target_os = "linux")]
fn is_xdotool_available() -> bool {
    Command::new("which")
        .arg("xdotool")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

/// Check if kwtype is available (KDE Wayland virtual keyboard input tool)
#[cfg(target_os = "linux")]
fn is_kwtype_available() -> bool {
    Command::new("which")
        .arg("kwtype")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

/// Check if wl-copy is available (Wayland clipboard tool)
#[cfg(target_os = "linux")]
fn is_wl_copy_available() -> bool {
    Command::new("which")
        .arg("wl-copy")
        .output()
        .map(|output| output.status.success())
        .unwrap_or(false)
}

/// Type text directly via wtype on Wayland.
#[cfg(target_os = "linux")]
fn type_text_via_wtype(text: &str) -> Result<(), String> {
    let output = Command::new("wtype")
        .arg("--") // Protect against text starting with -
        .arg(text)
        .output()
        .map_err(|e| format!("Failed to execute wtype: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("wtype failed: {}", stderr));
    }

    Ok(())
}

/// Builds one chained xdotool invocation that neutralizes a physically held
/// Ctrl before `type --clearmodifiers` takes its modifier snapshot.
///
/// xdotool's `--clearmodifiers` normally restores every modifier it observed at
/// command start. If the user releases a physical Ctrl while a long transcript
/// is being typed, that stale snapshot re-presses Ctrl synthetically after the
/// physical key-up has already happened (#1817). Chaining the two Ctrl key-up
/// events first deliberately excludes Ctrl from that restore set. We retain
/// `--clearmodifiers` for lock keys and other established xdotool behavior.
#[cfg(any(target_os = "linux", test))]
fn xdotool_direct_type_args(text: &str) -> Vec<&str> {
    vec![
        "keyup",
        "Control_L",
        "Control_R",
        "type",
        "--clearmodifiers",
        "--",
        text,
    ]
}

/// Type text directly via xdotool on X11.
#[cfg(target_os = "linux")]
fn type_text_via_xdotool(text: &str) -> Result<(), String> {
    let output = Command::new("xdotool")
        .args(xdotool_direct_type_args(text))
        .output()
        .map_err(|e| format!("Failed to execute xdotool: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("xdotool failed: {}", stderr));
    }

    Ok(())
}

/// Type text directly via dotool (works on both Wayland and X11 via uinput).
#[cfg(target_os = "linux")]
fn type_text_via_dotool(text: &str) -> Result<(), String> {
    use std::io::Write;
    use std::process::Stdio;

    let mut child = Command::new("dotool")
        .stdin(Stdio::piped())
        .spawn()
        .map_err(|e| format!("Failed to spawn dotool: {}", e))?;

    if let Some(mut stdin) = child.stdin.take() {
        // dotool uses "type <text>" command
        writeln!(stdin, "type {}", text)
            .map_err(|e| format!("Failed to write to dotool stdin: {}", e))?;
    }

    let output = child
        .wait_with_output()
        .map_err(|e| format!("Failed to wait for dotool: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("dotool failed: {}", stderr));
    }

    Ok(())
}

/// Type text directly via ydotool (uinput-based, requires ydotoold daemon).
#[cfg(target_os = "linux")]
fn type_text_via_ydotool(text: &str) -> Result<(), String> {
    let output = Command::new("ydotool")
        .arg("type")
        .arg("--")
        .arg(text)
        .output()
        .map_err(|e| format!("Failed to execute ydotool: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("ydotool failed: {}", stderr));
    }

    Ok(())
}

/// Type text directly via kwtype (KDE Wayland virtual keyboard, uses KDE Fake Input protocol).
#[cfg(target_os = "linux")]
fn type_text_via_kwtype(text: &str) -> Result<(), String> {
    let output = Command::new("kwtype")
        .arg("--")
        .arg(text)
        .output()
        .map_err(|e| format!("Failed to execute kwtype: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("kwtype failed: {}", stderr));
    }

    Ok(())
}

/// Write text to clipboard via wl-copy (Wayland clipboard tool).
/// Uses Stdio::null() to avoid blocking on repeated calls — wl-copy forks a
/// daemon that inherits piped fds, causing read_to_end to hang indefinitely.
#[cfg(target_os = "linux")]
fn write_clipboard_via_wl_copy(text: &str) -> Result<(), String> {
    use std::process::Stdio;
    let status = Command::new("wl-copy")
        .arg("--")
        .arg(text)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status()
        .map_err(|e| format!("Failed to execute wl-copy: {}", e))?;

    if !status.success() {
        return Err("wl-copy failed".into());
    }

    Ok(())
}

/// Send a key combination (e.g., Ctrl+V) via wtype on Wayland.
#[cfg(target_os = "linux")]
fn send_key_combo_via_wtype(paste_method: &PasteMethod) -> Result<(), String> {
    let args: Vec<&str> = match paste_method {
        PasteMethod::CtrlV => vec!["-M", "ctrl", "-k", "v", "-m", "ctrl"],
        PasteMethod::ShiftInsert => vec!["-M", "shift", "-k", "Insert", "-m", "shift"],
        PasteMethod::CtrlShiftV => vec![
            "-M", "ctrl", "-M", "shift", "-k", "v", "-m", "shift", "-m", "ctrl",
        ],
        _ => return Err("Unsupported paste method".into()),
    };

    let output = Command::new("wtype")
        .args(&args)
        .output()
        .map_err(|e| format!("Failed to execute wtype: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("wtype failed: {}", stderr));
    }

    Ok(())
}

/// Send a key combination (e.g., Ctrl+V) via dotool.
#[cfg(target_os = "linux")]
fn send_key_combo_via_dotool(paste_method: &PasteMethod) -> Result<(), String> {
    let command;
    match paste_method {
        PasteMethod::CtrlV => command = "echo key ctrl+v | dotool",
        PasteMethod::ShiftInsert => command = "echo key shift+insert | dotool",
        PasteMethod::CtrlShiftV => command = "echo key ctrl+shift+v | dotool",
        _ => return Err("Unsupported paste method".into()),
    }
    use std::process::Stdio;
    let status = Command::new("sh")
        .arg("-c")
        .arg(command)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status()
        .map_err(|e| format!("Failed to execute dotool: {}", e))?;
    if !status.success() {
        return Err("dotool failed".into());
    }

    Ok(())
}

#[cfg(target_os = "linux")]
fn ydotool_key_args(
    paste_method: &PasteMethod,
    syntax: YdotoolKeySyntax,
) -> Result<&'static [&'static str], String> {
    let args = match (paste_method, syntax) {
        (PasteMethod::CtrlV, YdotoolKeySyntax::Symbolic) => &["key", "ctrl+v"][..],
        (PasteMethod::CtrlShiftV, YdotoolKeySyntax::Symbolic) => &["key", "ctrl+shift+v"][..],
        (PasteMethod::ShiftInsert, YdotoolKeySyntax::Symbolic) => &["key", "shift+insert"][..],
        (PasteMethod::CtrlV, YdotoolKeySyntax::RawKeycodes) => {
            &["key", "29:1", "47:1", "47:0", "29:0"][..]
        }
        (PasteMethod::CtrlShiftV, YdotoolKeySyntax::RawKeycodes) => {
            &["key", "29:1", "42:1", "47:1", "47:0", "42:0", "29:0"][..]
        }
        (PasteMethod::ShiftInsert, YdotoolKeySyntax::RawKeycodes) => {
            &["key", "42:1", "110:1", "110:0", "42:0"][..]
        }
        _ => return Err("Unsupported paste method".into()),
    };

    Ok(args)
}

/// Send a key combination (e.g., Ctrl+V) via ydotool (requires ydotoold daemon).
#[cfg(target_os = "linux")]
fn send_key_combo_via_ydotool(paste_method: &PasteMethod) -> Result<(), String> {
    let syntax = detect_ydotool_key_syntax();
    let args = ydotool_key_args(paste_method, syntax)?;

    let output = Command::new("ydotool")
        .args(args)
        .output()
        .map_err(|e| format!("Failed to execute ydotool: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("ydotool failed: {}", stderr));
    }

    Ok(())
}

#[cfg(any(target_os = "linux", test))]
fn xdotool_key_combo_args(paste_method: &PasteMethod) -> Result<Vec<&'static str>, String> {
    let key_combo = match paste_method {
        PasteMethod::CtrlV => "ctrl+v",
        PasteMethod::CtrlShiftV => "ctrl+shift+v",
        PasteMethod::ShiftInsert => "shift+Insert",
        _ => return Err("Unsupported paste method".into()),
    };

    // Keep the paste chord explicit after neutralizing a Ctrl-based trigger.
    // This both preserves Ctrl+V behavior and prevents a stale physical Ctrl
    // snapshot from being restored if the key is released during the command.
    Ok(vec![
        "keyup",
        "Control_L",
        "Control_R",
        "key",
        "--clearmodifiers",
        key_combo,
    ])
}

/// Send a key combination (e.g., Ctrl+V) via xdotool on X11.
#[cfg(target_os = "linux")]
fn send_key_combo_via_xdotool(paste_method: &PasteMethod) -> Result<(), String> {
    let output = Command::new("xdotool")
        .args(xdotool_key_combo_args(paste_method)?)
        .output()
        .map_err(|e| format!("Failed to execute xdotool: {}", e))?;

    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!("xdotool failed: {}", stderr));
    }

    Ok(())
}

#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
const EXTERNAL_SCRIPT_TIMEOUT: Duration = Duration::from_secs(10);
const EXTERNAL_SCRIPT_POLL_INTERVAL: Duration = Duration::from_millis(10);
const EXTERNAL_SCRIPT_STDIN_GRACE: Duration = Duration::from_millis(250);

fn isolate_external_script(command: &mut Command) {
    #[cfg(target_os = "linux")]
    // SAFETY: `pre_exec` runs after fork and before exec. `setsid` is
    // async-signal-safe and uses no shared Rust state. A private session lets a
    // timeout terminate descendants that inherited Kora Voice's transcript pipe.
    unsafe {
        command.pre_exec(|| {
            if libc::setsid() == -1 {
                Err(std::io::Error::last_os_error())
            } else {
                Ok(())
            }
        });
    }

    #[cfg(not(target_os = "linux"))]
    let _ = command;
}

fn terminate_external_script(child: &mut std::process::Child) -> Result<(), String> {
    // The process may have exited between try_wait and kill; either outcome is
    // fine. Do not call blocking wait after a failed kill unless try_wait proves
    // it already exited; that would defeat the timeout guarantee.
    #[cfg(target_os = "linux")]
    {
        // The child is the leader of the session created above. Killing the
        // process group closes inherited stdin readers before the writer's
        // bounded grace period, avoiding leaked transcript-holding threads.
        let result = unsafe { libc::kill(-(child.id() as i32), libc::SIGKILL) };
        if result != 0 {
            let error = std::io::Error::last_os_error();
            if error.raw_os_error() != Some(libc::ESRCH) {
                return Err(format!("failed to terminate process group: {error}"));
            }
        }
        return child
            .wait()
            .map(|_| ())
            .map_err(|error| format!("failed to reap terminated process: {error}"));
    }

    #[cfg(not(target_os = "linux"))]
    match child.kill() {
        Ok(()) => child
            .wait()
            .map(|_| ())
            .map_err(|error| format!("failed to reap terminated process: {error}")),
        Err(kill_error) => match child.try_wait() {
            Ok(Some(_)) => Ok(()),
            Ok(None) => Err(format!("failed to terminate process: {kill_error}")),
            Err(wait_error) => Err(format!(
                "failed to terminate process ({kill_error}) and query its state ({wait_error})"
            )),
        },
    }
}

fn run_external_script_command(
    mut command: Command,
    text: &str,
    display_path: &str,
    timeout: Duration,
) -> Result<(), String> {
    // Script output can contain transcripts, tokens, or an unbounded stream.
    // Discarding it gives both streams a hard zero-byte memory/logging cap and
    // is safer than attempting heuristic redaction after capture.
    command
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    isolate_external_script(&mut command);

    let mut child = command
        .spawn()
        .map_err(|error| format!("Failed to execute external script '{display_path}': {error}"))?;
    let mut stdin = child.stdin.take().ok_or_else(|| {
        let _ = terminate_external_script(&mut child);
        format!("Failed to open stdin for external script '{display_path}'")
    })?;

    let transcript = text.as_bytes().to_vec();
    let (stdin_sender, stdin_receiver) = mpsc::sync_channel(1);
    // Writing through a pipe happens off-thread so a script that never reads
    // stdin cannot prevent the timeout loop from terminating the process.
    let mut stdin_writer = Some(std::thread::spawn(move || {
        let result = stdin
            .write_all(&transcript)
            .and_then(|_| stdin.flush())
            .map_err(|error| error.to_string());
        drop(stdin); // EOF tells well-behaved scripts the complete text arrived.
        let _ = stdin_sender.send(result);
    }));

    let started = Instant::now();
    let mut stdin_result = None;
    loop {
        if stdin_result.is_none() {
            match stdin_receiver.try_recv() {
                Ok(result) => stdin_result = Some(result),
                Err(mpsc::TryRecvError::Empty) => {}
                Err(mpsc::TryRecvError::Disconnected) => {
                    stdin_result = Some(Err("stdin writer stopped unexpectedly".into()))
                }
            }
        }

        if let Some(Err(error)) = stdin_result.as_ref() {
            let termination_error = terminate_external_script(&mut child).err();
            if termination_error.is_none() {
                if let Some(writer) = stdin_writer.take() {
                    let _ = writer.join();
                }
            }
            return Err(format!(
                "Failed to deliver transcript to external script '{display_path}' via stdin: {error}{}",
                termination_error
                    .map(|error| format!("; {error}"))
                    .unwrap_or_default()
            ));
        }

        match child.try_wait() {
            Ok(Some(status)) => {
                if stdin_result.is_none() {
                    stdin_result = Some(
                        stdin_receiver
                            .recv_timeout(EXTERNAL_SCRIPT_STDIN_GRACE)
                            .unwrap_or_else(|_| {
                                Err("stdin delivery did not complete before the script exited"
                                    .into())
                            }),
                    );
                }

                if let Some(Err(error)) = stdin_result {
                    let termination_error = terminate_external_script(&mut child).err();
                    if termination_error.is_none() {
                        if let Some(writer) = stdin_writer.take() {
                            let _ = writer.join();
                        }
                    }
                    return Err(format!(
                        "Failed to deliver transcript to external script '{display_path}' via stdin: {error}{}",
                        termination_error
                            .map(|error| format!("; {error}"))
                            .unwrap_or_default()
                    ));
                }

                if let Some(writer) = stdin_writer.take() {
                    let _ = writer.join();
                }

                if status.success() {
                    return Ok(());
                }

                return Err(format!(
                    "External script '{display_path}' failed with exit code {:?}; stdout and stderr were discarded for privacy",
                    status.code()
                ));
            }
            Ok(None) => {}
            Err(error) => {
                let termination_error = terminate_external_script(&mut child).err();
                if termination_error.is_none() {
                    if let Some(writer) = stdin_writer.take() {
                        let _ = writer.join();
                    }
                }
                return Err(format!(
                    "Failed while waiting for external script '{display_path}': {error}{}",
                    termination_error
                        .map(|error| format!("; {error}"))
                        .unwrap_or_default()
                ));
            }
        }

        if started.elapsed() >= timeout {
            return match terminate_external_script(&mut child) {
                Ok(()) => {
                    if let Some(writer) = stdin_writer.take() {
                        let _ = writer.join();
                    }
                    Err(format!(
                    "External script '{display_path}' timed out after {} ms and was terminated; stdout and stderr were discarded for privacy",
                    timeout.as_millis()
                    ))
                }
                Err(error) => Err(format!(
                    "External script '{display_path}' timed out after {} ms; {error}; stdout and stderr were discarded for privacy",
                    timeout.as_millis()
                )),
            };
        }

        std::thread::sleep(EXTERNAL_SCRIPT_POLL_INTERVAL);
    }
}

fn run_external_script_legacy_argv_command(
    mut command: Command,
    text: &str,
    display_path: &str,
    timeout: Duration,
) -> Result<(), String> {
    // Compatibility mode deliberately preserves the historic argv[1]
    // contract. Output is still discarded and errors never echo arguments.
    command
        .arg(text)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    isolate_external_script(&mut command);

    let mut child = command
        .spawn()
        .map_err(|error| format!("Failed to execute external script '{display_path}': {error}"))?;
    let started = Instant::now();

    loop {
        match child.try_wait() {
            Ok(Some(status)) if status.success() => return Ok(()),
            Ok(Some(status)) => {
                return Err(format!(
                    "External script '{display_path}' failed with exit code {:?}; stdout and stderr were discarded for privacy",
                    status.code()
                ));
            }
            Ok(None) => {}
            Err(error) => {
                let termination_error = terminate_external_script(&mut child).err();
                return Err(format!(
                    "Failed while waiting for external script '{display_path}': {error}{}",
                    termination_error
                        .map(|error| format!("; {error}"))
                        .unwrap_or_default()
                ));
            }
        }

        if started.elapsed() >= timeout {
            return match terminate_external_script(&mut child) {
                Ok(()) => Err(format!(
                    "External script '{display_path}' timed out after {} ms and was terminated; stdout and stderr were discarded for privacy",
                    timeout.as_millis()
                )),
                Err(error) => Err(format!(
                    "External script '{display_path}' timed out after {} ms; {error}; stdout and stderr were discarded for privacy",
                    timeout.as_millis()
                )),
            };
        }

        std::thread::sleep(EXTERNAL_SCRIPT_POLL_INTERVAL);
    }
}

/// Pastes text by invoking an external script. The complete transcript is sent
/// through stdin by default. Compatibility mode preserves argv[1] only for
/// scripts configured before the secure transport setting existed.
#[cfg_attr(not(target_os = "linux"), allow(dead_code))]
fn paste_via_external_script(
    text: &str,
    script_path: &str,
    uses_stdin: bool,
) -> Result<(), String> {
    info!("Pasting via external script: {}", script_path);
    if uses_stdin {
        run_external_script_command(
            Command::new(script_path),
            text,
            script_path,
            EXTERNAL_SCRIPT_TIMEOUT,
        )
    } else {
        run_external_script_legacy_argv_command(
            Command::new(script_path),
            text,
            script_path,
            EXTERNAL_SCRIPT_TIMEOUT,
        )
    }
}

/// Types text directly by simulating individual key presses.
fn paste_direct(
    text: &str,
    app_handle: &AppHandle,
    #[cfg(target_os = "linux")] typing_tool: TypingTool,
) -> Result<(), String> {
    #[cfg(target_os = "linux")]
    {
        if try_direct_typing_linux(text, typing_tool)? {
            return Ok(());
        }
        info!("Falling back to enigo for direct text input");
    }

    with_enigo(app_handle, |enigo| input::paste_text_direct(enigo, text))
}

pub(crate) fn send_return_key(enigo: &mut Enigo, key_type: AutoSubmitKey) -> Result<(), String> {
    match key_type {
        AutoSubmitKey::Enter => input::send_key_chord(enigo, &[], Key::Return, 0),
        AutoSubmitKey::CtrlEnter => input::send_key_chord(enigo, &[Key::Control], Key::Return, 0),
        AutoSubmitKey::CmdEnter => input::send_key_chord(enigo, &[Key::Meta], Key::Return, 0),
    }
}

fn should_send_auto_submit(auto_submit: bool, paste_method: PasteMethod) -> bool {
    auto_submit && paste_method != PasteMethod::None
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum PasteOutcome {
    Pasted,
    Skipped,
}

pub fn paste(text: String, app_handle: AppHandle) -> Result<PasteOutcome, String> {
    let settings = get_settings(&app_handle);
    let paste_method = settings.paste_method;
    let paste_delay_ms = settings.paste_delay_ms;
    let paste_delay_after_ms = settings.paste_delay_after_ms;

    // Append trailing space if setting is enabled
    let text = if settings.append_trailing_space {
        format!("{} ", text)
    } else {
        text
    };

    info!(
        "Using paste method: {:?}, delay before: {}ms, delay after: {}ms",
        paste_method, paste_delay_ms, paste_delay_after_ms
    );

    // Perform the paste operation
    match paste_method {
        PasteMethod::None => {
            info!("PasteMethod::None selected - skipping paste action");
        }
        PasteMethod::Direct => {
            paste_direct(
                &text,
                &app_handle,
                #[cfg(target_os = "linux")]
                settings.typing_tool,
            )?;
        }
        PasteMethod::CtrlV | PasteMethod::CtrlShiftV | PasteMethod::ShiftInsert => {
            // Debug-gated receipt-sequenced paste (#502): restore the clipboard
            // after the target actually reads the transcript, not on a timer.
            // On success it fully handles the paste (including auto-submit and
            // clipboard handling) asynchronously; on failure fall through to
            // the legacy path untouched.
            #[cfg(any(target_os = "macos", target_os = "windows"))]
            if settings.reliable_paste {
                let reliable_result = with_enigo(&app_handle, |enigo| {
                    crate::paste_tx::try_reliable_paste(
                        &text,
                        &app_handle,
                        &paste_method,
                        enigo,
                        settings.auto_submit,
                        settings.auto_submit_key,
                        settings.clipboard_handling,
                    )
                });
                match reliable_result {
                    Ok(()) => return Ok(PasteOutcome::Pasted),
                    Err(e) => {
                        log::warn!("Reliable paste unavailable ({e}); falling back to legacy paste")
                    }
                }
            }
            paste_via_clipboard(
                &text,
                &app_handle,
                &paste_method,
                paste_delay_ms,
                paste_delay_after_ms,
            )?
        }
        PasteMethod::ExternalScript => {
            #[cfg(not(target_os = "linux"))]
            return Err("External paste scripts are supported only on Linux".to_string());

            #[cfg(target_os = "linux")]
            {
                let script_path = settings
                    .external_script_path
                    .as_ref()
                    .filter(|p| !p.is_empty())
                    .ok_or("External script path is not configured")?;
                paste_via_external_script(&text, script_path, settings.external_script_uses_stdin)?;
            }
        }
    }

    if should_send_auto_submit(settings.auto_submit, paste_method) {
        std::thread::sleep(Duration::from_millis(50));
        if let Err(error) = with_enigo(&app_handle, |enigo| {
            send_return_key(enigo, settings.auto_submit_key)
        }) {
            log::warn!("Paste succeeded, but auto-submit failed: {error}");
        }
    }

    // After pasting, optionally copy to clipboard based on settings
    if settings.clipboard_handling == ClipboardHandling::CopyToClipboard {
        write_text_to_clipboard(&app_handle, &text)?;
    }

    if paste_method == PasteMethod::None {
        Ok(PasteOutcome::Skipped)
    } else {
        Ok(PasteOutcome::Pasted)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    use std::io::Read;
    use std::path::Path;

    const EXTERNAL_SCRIPT_HELPER_TEST: &str = "clipboard::tests::external_script_test_child";

    fn external_script_helper_command(mode: &str, output_path: Option<&Path>) -> Command {
        let mut command = Command::new(std::env::current_exe().expect("current test executable"));
        command
            .args(["--exact", EXTERNAL_SCRIPT_HELPER_TEST, "--nocapture"])
            .env("KORA_VOICE_EXTERNAL_SCRIPT_TEST_MODE", mode);
        if let Some(path) = output_path {
            command.env("KORA_VOICE_EXTERNAL_SCRIPT_TEST_OUTPUT", path);
        }
        command
    }

    /// Subprocess fixture for external-script tests. In a normal test run this
    /// returns immediately; parent tests select it by exact name and set a mode.
    #[test]
    fn external_script_test_child() {
        let Ok(mode) = std::env::var("KORA_VOICE_EXTERNAL_SCRIPT_TEST_MODE") else {
            return;
        };

        match mode.as_str() {
            "stdin" => {
                let mut transcript = String::new();
                std::io::stdin()
                    .read_to_string(&mut transcript)
                    .expect("read transcript from stdin");
                assert!(
                    !std::env::args().any(|argument| argument == transcript),
                    "transcript must never appear in argv"
                );
                std::fs::write(
                    std::env::var("KORA_VOICE_EXTERNAL_SCRIPT_TEST_OUTPUT")
                        .expect("test output path"),
                    transcript,
                )
                .expect("write received transcript");
            }
            "argv" => {
                let transcript = std::env::args()
                    .next_back()
                    .expect("legacy argv transcript");
                std::fs::write(
                    std::env::var("KORA_VOICE_EXTERNAL_SCRIPT_TEST_OUTPUT")
                        .expect("test output path"),
                    transcript,
                )
                .expect("write received legacy transcript");
            }
            "fail" => {
                println!(
                    "{}",
                    std::env::var("KORA_VOICE_EXTERNAL_SCRIPT_TEST_SECRET").unwrap()
                );
                eprintln!(
                    "{}",
                    std::env::var("KORA_VOICE_EXTERNAL_SCRIPT_TEST_SECRET").unwrap()
                );
                panic!("intentional external-script fixture failure");
            }
            "sleep" => std::thread::sleep(Duration::from_secs(5)),
            other => panic!("unknown external-script fixture mode: {other}"),
        }
    }

    #[test]
    fn xdotool_direct_type_excludes_control_from_the_restore_snapshot() {
        let transcript = "--option-looking text";
        let args = xdotool_direct_type_args(transcript);

        assert_eq!(
            args,
            [
                "keyup",
                "Control_L",
                "Control_R",
                "type",
                "--clearmodifiers",
                "--",
                transcript,
            ]
        );
        assert_eq!(args.iter().filter(|arg| **arg == "type").count(), 1);
        assert!(!args.contains(&"keydown"));
    }

    #[test]
    fn xdotool_paste_preserves_explicit_ctrl_v_after_neutralizing_trigger_ctrl() {
        assert_eq!(
            xdotool_key_combo_args(&PasteMethod::CtrlV).unwrap(),
            [
                "keyup",
                "Control_L",
                "Control_R",
                "key",
                "--clearmodifiers",
                "ctrl+v",
            ]
        );
        assert_eq!(
            xdotool_key_combo_args(&PasteMethod::CtrlShiftV).unwrap(),
            [
                "keyup",
                "Control_L",
                "Control_R",
                "key",
                "--clearmodifiers",
                "ctrl+shift+v",
            ]
        );
        assert_eq!(
            xdotool_key_combo_args(&PasteMethod::ShiftInsert).unwrap(),
            [
                "keyup",
                "Control_L",
                "Control_R",
                "key",
                "--clearmodifiers",
                "shift+Insert",
            ]
        );
    }

    #[test]
    fn xdotool_paste_rejects_non_keyboard_paste_methods() {
        assert!(xdotool_key_combo_args(&PasteMethod::Direct).is_err());
        assert!(xdotool_key_combo_args(&PasteMethod::None).is_err());
        assert!(xdotool_key_combo_args(&PasteMethod::ExternalScript).is_err());
    }

    #[cfg(target_os = "linux")]
    const YDOTOOL_0_1_8_HELP: &str = r#"
Usage: key [--delay <ms>] [--key-delay <ms>] [--repeat <times>] [--repeat-delay <ms>] <key sequence> ...
Each key sequence can be any number of modifiers and keys, separated by plus (+)
For example: alt+r Alt+F4 CTRL+alt+f3 aLT+1+2+3 ctrl+Backspace
"#;

    #[cfg(target_os = "linux")]
    const YDOTOOL_1_0_4_HELP: &str = r#"
Usage: key [OPTION]... [KEYCODES]...
Since there's no way to know how many keyboard layouts are there in the world,
we're using raw keycodes now.
Syntax: <keycode>:<pressed>
e.g. 28:1 28:0 means pressing on the Enter button on a standard US keyboard.
"#;

    #[cfg(target_os = "linux")]
    #[test]
    fn classifies_ydotool_0_1_8_symbolic_help() {
        assert_eq!(
            classify_ydotool_key_syntax(YDOTOOL_0_1_8_HELP),
            Some(YdotoolKeySyntax::Symbolic)
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn classifies_ydotool_1_0_4_raw_keycode_help() {
        assert_eq!(
            classify_ydotool_key_syntax(YDOTOOL_1_0_4_HELP),
            Some(YdotoolKeySyntax::RawKeycodes)
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn unknown_ydotool_help_falls_back_to_raw_keycodes() {
        let syntax = classify_ydotool_key_syntax("unrecognized help output")
            .unwrap_or(YDOTOOL_UNKNOWN_HELP_FALLBACK);

        assert_eq!(syntax, YdotoolKeySyntax::RawKeycodes);
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn generates_symbolic_ydotool_arguments_for_all_paste_methods() {
        assert_eq!(
            ydotool_key_args(&PasteMethod::CtrlV, YdotoolKeySyntax::Symbolic).unwrap(),
            ["key", "ctrl+v"]
        );
        assert_eq!(
            ydotool_key_args(&PasteMethod::CtrlShiftV, YdotoolKeySyntax::Symbolic).unwrap(),
            ["key", "ctrl+shift+v"]
        );
        assert_eq!(
            ydotool_key_args(&PasteMethod::ShiftInsert, YdotoolKeySyntax::Symbolic).unwrap(),
            ["key", "shift+insert"]
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn generates_raw_ydotool_arguments_for_all_paste_methods() {
        assert_eq!(
            ydotool_key_args(&PasteMethod::CtrlV, YdotoolKeySyntax::RawKeycodes).unwrap(),
            ["key", "29:1", "47:1", "47:0", "29:0"]
        );
        assert_eq!(
            ydotool_key_args(&PasteMethod::CtrlShiftV, YdotoolKeySyntax::RawKeycodes).unwrap(),
            ["key", "29:1", "42:1", "47:1", "47:0", "42:0", "29:0"]
        );
        assert_eq!(
            ydotool_key_args(&PasteMethod::ShiftInsert, YdotoolKeySyntax::RawKeycodes).unwrap(),
            ["key", "42:1", "110:1", "110:0", "42:0"]
        );
    }

    #[test]
    fn auto_submit_requires_setting_enabled() {
        assert!(!should_send_auto_submit(false, PasteMethod::CtrlV));
        assert!(!should_send_auto_submit(false, PasteMethod::Direct));
    }

    #[test]
    fn auto_submit_skips_none_paste_method() {
        assert!(!should_send_auto_submit(true, PasteMethod::None));
    }

    #[test]
    fn auto_submit_runs_for_active_paste_methods() {
        assert!(should_send_auto_submit(true, PasteMethod::CtrlV));
        assert!(should_send_auto_submit(true, PasteMethod::Direct));
        assert!(should_send_auto_submit(true, PasteMethod::CtrlShiftV));
        assert!(should_send_auto_submit(true, PasteMethod::ShiftInsert));
    }

    #[test]
    fn clipboard_is_restored_before_key_injection_error_is_returned() {
        let restored = Cell::new(false);
        let result = finish_clipboard_paste(Err("input failed".into()), 0, || {
            restored.set(true);
        });

        assert_eq!(result.unwrap_err(), "input failed");
        assert!(restored.get());
    }

    #[test]
    fn clipboard_restoration_requires_sequence_ownership_when_available() {
        assert!(should_restore_clipboard(Some(42), Some(42)));
        assert!(!should_restore_clipboard(Some(42), Some(43)));
    }

    #[test]
    fn clipboard_restoration_preserves_legacy_behavior_without_sequence_api() {
        assert!(should_restore_clipboard(None, None));
        assert!(should_restore_clipboard(Some(42), None));
        assert!(should_restore_clipboard(None, Some(42)));
    }

    #[test]
    fn external_script_receives_complete_transcript_via_stdin_not_argv() {
        let directory = tempfile::tempdir().unwrap();
        let output_path = directory.path().join("received.txt");
        let transcript = "--looks-like-an-option\nprivate second line";
        let command = external_script_helper_command("stdin", Some(&output_path));

        run_external_script_command(command, transcript, "test helper", Duration::from_secs(5))
            .unwrap();

        assert_eq!(std::fs::read_to_string(output_path).unwrap(), transcript);
    }

    #[test]
    fn existing_external_script_can_keep_legacy_argv_contract() {
        let directory = tempfile::tempdir().unwrap();
        let output_path = directory.path().join("received.txt");
        let transcript = "legacy multiline\n--option-looking value";
        let command = external_script_helper_command("argv", Some(&output_path));

        run_external_script_legacy_argv_command(
            command,
            transcript,
            "test helper",
            Duration::from_secs(5),
        )
        .unwrap();

        assert_eq!(std::fs::read_to_string(output_path).unwrap(), transcript);
    }

    #[test]
    fn external_script_failure_never_exposes_stdout_or_stderr() {
        let secret = "super-secret-transcript-output";
        let mut command = external_script_helper_command("fail", None);
        command.env("KORA_VOICE_EXTERNAL_SCRIPT_TEST_SECRET", secret);

        let error = run_external_script_command(
            command,
            "small transcript",
            "test helper",
            Duration::from_secs(5),
        )
        .unwrap_err();

        assert!(!error.contains(secret));
    }

    #[test]
    fn external_script_timeout_terminates_the_direct_child() {
        let command = external_script_helper_command("sleep", None);
        let started = Instant::now();

        let error = run_external_script_command(
            command,
            "small transcript",
            "test helper",
            Duration::from_millis(50),
        )
        .unwrap_err();

        assert!(error.contains("timed out"), "unexpected error: {error}");
        assert!(started.elapsed() < Duration::from_secs(2));
    }
}
