# Builds the publish (tests, app, bundled voice engine) and wraps it in a single per-user installer.
# Needs Inno Setup 6 (free): winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }

& cmd /c (Join-Path $root 'Build.cmd'); if ($LASTEXITCODE) { throw 'Build failed.' }
if (-not (Test-Path (Join-Path $root 'artifacts\win-x64\voice\KoraVoice.exe'))) { throw 'Kora Voice is missing from the publish; the installer would ship without dictation.' }
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
& $iscc "/DMyVersion=$version" (Join-Path $root 'packaging\KoraIsland.iss'); if ($LASTEXITCODE) { throw 'Installer build failed.' }
Write-Host "Installer: artifacts\KoraIsland-Setup-$version.exe"
