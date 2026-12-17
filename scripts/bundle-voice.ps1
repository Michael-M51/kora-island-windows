# Copies Kora Voice, the dictation engine, into the Kora publish so installing Kora is all anyone needs.
# vendor\voice holds KoraVoice.exe, its native libraries and resources\, staged by scripts\build-engine.ps1.
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\vendor\voice'),
    [string]$Destination = (Join-Path $PSScriptRoot '..\artifacts\win-x64\voice')
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $Source 'KoraVoice.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Warning "Kora Voice was not bundled: $exe is missing. Run scripts\build-engine.ps1 first. Voice dictation will be unavailable in this build."
    exit 0
}
if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
New-Item -ItemType Directory -Path $Destination | Out-Null
# Models and history live in the user's AppData, so replacing this folder on update never deletes them.
Copy-Item -Path (Join-Path $Source '*') -Destination $Destination -Recurse
Write-Host "Bundled Kora Voice from $Source"
