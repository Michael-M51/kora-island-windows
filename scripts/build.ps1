[CmdletBinding()]
param([switch]$FrameworkDependent, [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET 10 SDK before building.' }
    & dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'The requested .NET 10 SDK could not be selected.' }
    if (-not $SkipTests) {
        & dotnet run --project tests/KoraIsland.Core.Tests/KoraIsland.Core.Tests.csproj -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Core tests failed. Publish was not attempted.' }
        & dotnet run --project tests/KoraIsland.Drop.Tests/KoraIsland.Drop.Tests.csproj -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Drop tests failed. Publish was not attempted.' }
        & dotnet run --project tests/KoraIsland.App.Tests/KoraIsland.App.Tests.csproj -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Windows app tests failed. Publish was not attempted.' }
    }
    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    # Start from an empty folder so nothing from an older build is shipped.
    $publishPath = [IO.Path]::GetFullPath((Join-Path $root 'artifacts/win-x64'))
    if (-not $publishPath.StartsWith([IO.Path]::GetFullPath($root).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Publish path is outside the workspace.' }
    if (Test-Path -LiteralPath $publishPath) { Remove-Item -LiteralPath $publishPath -Recurse -Force }
    & dotnet publish src/KoraIsland.App/KoraIsland.App.csproj -c Release -r win-x64 --self-contained $selfContained -o artifacts/win-x64
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    & (Join-Path $PSScriptRoot 'bundle-voice.ps1')
    & (Join-Path $PSScriptRoot 'stage-release-docs.ps1') -Publish artifacts/win-x64
    & (Join-Path $PSScriptRoot 'check-names.ps1') -Publish artifacts/win-x64
    if ($LASTEXITCODE -ne 0) { throw 'The name check failed; see above.' }
    Compress-Archive -Path artifacts/win-x64/* -DestinationPath artifacts/Kora-Island-win-x64.zip -Force
    Write-Host 'Published artifacts/Kora-Island-win-x64.zip. Run the Windows manual tests before distribution.'
} finally { Pop-Location }
