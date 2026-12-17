# AGENTS.md

Guidance for AI coding assistants working in `engine/`.

Kora Voice is the headless dictation engine for Kora Island (the WPF app at the repository root). Read `README.md` first: the engine has no UI, and everything a user sees is drawn by Kora through the bridge in `src-tauri/src/kora_bridge/`.

- Build and test from `src-tauri`: `cargo build --release`, `cargo test --release`. See README for the Windows path-limit workaround.
- A new setting or action Kora needs: add the command function, add it to the dispatcher's allow-list in `kora_bridge/dispatch.rs` (snake_case parameter names, synchronous commands on the main thread), and add its page control in `src/KoraIsland.App/Views/Voice/`.
- A new event Kora should react to: add its name to `kora_bridge/events.rs`.
- Never log request or reply values: they can hold API keys and transcripts.
- Keep `cargo fmt` and `cargo clippy` clean. Handle errors explicitly; avoid `unwrap` outside tests.
- Commits use conventional prefixes (`feat:`, `fix:`, `refactor:`, `docs:`, `chore:`).
