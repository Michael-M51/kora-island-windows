# Builds Kora Voice, the dictation engine in engine\, and stages it with its runtime in vendor\voice,
# which Build.cmd then bundles into the Kora publish.
# Needs Rust (engine\rust-toolchain.toml pins the version), CMake and the Vulkan SDK; see engine\README.md.
param([string]$TargetDir = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tauri = Join-Path $root 'engine\src-tauri'
$vendor = Join-Path $root 'vendor\voice'

# The engine loads ONNX Runtime and the Visual C++ runtime from beside it. Those come from a one-time
# runtime baseline in vendor\voice; this script refreshes everything that the build produces.
if (-not (Test-Path (Join-Path $vendor 'onnxruntime.dll'))) {
    throw "vendor\voice has no runtime baseline (onnxruntime.dll, the Visual C++ runtime DLLs). Copy one in first; see engine\README.md."
}

Push-Location $tauri
try {
    if ($TargetDir) { $env:CARGO_TARGET_DIR = $TargetDir }
    # custom-protocol is a default feature, so a plain release build is the shipping engine.
    & cargo build --release; if ($LASTEXITCODE) { throw 'Engine build failed.' }
    $out = if ($TargetDir) { Join-Path $TargetDir 'release' } else { Join-Path $tauri 'target\release' }
}
finally { Pop-Location }

Copy-Item (Join-Path $out 'KoraVoice.exe') $vendor -Force
# build.rs stages the speech library and its ggml backends (CPU variants and Vulkan) here.
Get-ChildItem (Join-Path $tauri 'transcribe-libs') -Filter '*.dll' | Copy-Item -Destination $vendor -Force
# Resources come from the source tree, so nothing the engine no longer uses is shipped.
$resources = Join-Path $vendor 'resources'
if (Test-Path $resources) { Remove-Item $resources -Recurse -Force }
Copy-Item (Join-Path $tauri 'resources') $resources -Recurse
Copy-Item (Join-Path $root 'engine\LICENSE') (Join-Path $vendor 'LICENSE.txt') -Force
Write-Host "Kora Voice built and staged in $vendor"
