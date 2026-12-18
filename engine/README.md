# Kora Voice

The on-device dictation engine behind Kora Island. It records the microphone, transcribes with a local speech model, applies local text cleanup, and pastes it into the app you were using.

Kora Voice has no windows of its own. Kora Island starts it hidden, passes it a private pipe name with `--kora-pipe`, and is its whole interface: the recording pill, the Voice tab (dictation, history and meetings) and every voice setting under Settings > Voice. Started any other way, it exits.

## Dictation profiles

Choose a profile in **Settings → Voice → General → Writing style**. Kora applies it locally after transcription, including when you retry a dictation. Changing profiles leaves your custom words, replacements and optional Whisper style prompt intact.

| Profile | What happens to your text |
| --- | --- |
| Standard | Keep the model’s punctuation and use voice emphasis. |
| Formal | Capitalize a plain English opening and add a missing final period. Speaking louder won’t add an exclamation mark. |
| Business casual | Use the same sentence formatting as Formal and allow an emphatic ending. |
| Informal | Drop the final period while keeping capitalization, commas, questions and exclamations. |
| Casual | Use lowercase with minimal punctuation, keeping questions and exclamations. |

Existing installations keep their previous style until you choose one. An explicit choice takes precedence over the legacy `startup_profile.json` file on restart.

## Dictating symbols by name

Say a symbol’s English name on its own, or say “Alt code” before the name to insert it anywhere in a sentence. “Alt code for” and names followed by “sign” or “symbol” also work. Kora pastes the Unicode character directly, so you don’t need a number pad.

| Say | Kora types |
| --- | --- |
| Plus or minus | `±` |
| Square root | `√` |
| Squared | `²` |
| x squared plus y squared | `x² + y²` |
| Square root of 16 | `√16` |
| 10 plus or minus 2 | `10 ± 2` |
| Use Alt code pi here. | `Use π here.` |

Other names include “cubed” (³), “cube root” (∛), “times” (×), “divided by” (÷), “not equal” (≠), “approximately equal” (≈), “less than or equal to” (≤), “greater than or equal to” (≥), “infinity” (∞), “degree” (°), “one half” (½), “integral” (∫), “summation” (∑), “copyright” (©) and “euro” (€).

Outside a clear calculation, Kora keeps ordinary speech like “we squared the account” intact. For additional symbols, add your own replacements in **Voice → Output and text**.

## Dictating percentages and emphasis

Say “twenty-five percent” for `25%` or “percent sign” for `%`. Saying “percent” on its own also inserts `%`. The word stays intact in questions like “What percent of the work is done?” Casual dictation keeps the symbol.

Kora can add `!` when you finish much louder than you started or give a short, loud exclamation. It checks the last part of the recording, ignores brief peaks and keeps existing question marks. Microphone gain can affect how readily it detects emphasis.

## How it talks to Kora

Kora creates two named pipes with a random name, readable only by the current user:

- `kora-island-<id>`: the engine writes one JSON object per line: dictation state, microphone levels, live words, the final text, productivity totals, replies to Kora's requests and forwarded events.
- `kora-island-<id>-cmd`: Kora writes requests such as `{"id":7,"m":"download_model","p":{"model_id":"…"}}`.

The pipes are one-way each because Windows serializes all I/O on a synchronous handle. `src-tauri/src/kora_bridge/` holds the writer, the request reader, the allow-listed dispatcher and the event forwarding.

## Where things live

- Settings, history, recordings and logs: `%LOCALAPPDATA%\Kora\Voice\`. On first start, data from earlier builds is copied over once (see `src-tauri/src/migrate.rs`); the old folder is left untouched.
- Downloaded speech models: the shared Hugging Face cache, so other tools can reuse them.

## Building

From the Kora Island root: `powershell -File scripts\build-engine.ps1`. It runs `cargo build --release` in `src-tauri` and stages `KoraVoice.exe`, its native libraries and `resources\` into `vendor\voice`, which `Build.cmd` bundles into the Kora publish.

Prerequisites on Windows:

- A native runtime baseline in `vendor\voice\` at the repository root. This folder is excluded from Git. From a trusted, compatible Kora Voice distribution, copy `onnxruntime.dll`, `DirectML.dll` and the Microsoft Visual C++ runtime DLLs alongside each other there. See [third-party notices](../THIRD_PARTY_NOTICES.md) for the file list. The build script refreshes the engine and speech libraries but does not fetch the baseline.
- Rust (the version is pinned in `rust-toolchain.toml`)
- Visual Studio 2022 Build Tools with the C++ workload
- CMake on `PATH`: `winget install Kitware.CMake`
- The Vulkan SDK, for the GPU backend: `winget install KhronosGroup.VulkanSDK` (open a new terminal afterwards so `VULKAN_SDK` is set)

The native speech library builds through a short NTFS junction under `%LOCALAPPDATA%\tcs` to stay under Windows' path limit. Where junctions can't be written, build with a short target folder and the junction off: set `CARGO_TARGET_DIR=C:\kvt`, clear `LOCALAPPDATA` and `TEMP` for the `cargo` process, then pass `-TargetDir C:\kvt` to the script.

Tests: `cargo test --release` in `src-tauri`.

## License

MIT. See `LICENSE`. Speech engines and runtimes loaded at run time carry their own licenses.
