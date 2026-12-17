# Stages public documentation and notices for the packages in this publish.
param(
    [Parameter(Mandatory)][string]$Publish,
    [string]$NuGetPackages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' })
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$publishRoot = (Resolve-Path -LiteralPath $Publish).Path
$depsPath = Join-Path $publishRoot 'KoraIsland.deps.json'
if (-not (Test-Path -LiteralPath $depsPath -PathType Leaf)) { throw "Published dependency manifest is missing: $depsPath" }
$deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json
$libraries = @($deps.libraries.PSObject.Properties | ForEach-Object { $_.Name })

# Review reports contain local paths and test details; keep them in the source checkout.
$publicDocs = @(
    'ARCHITECTURE.md', 'GUIDE.md', 'MANUAL_TESTS.md', 'PACKAGING.md', 'REFERENCES.md',
    'focus-day.png', 'focus-night.png', 'compact.png', 'hover.png', 'music.png',
    'countdown.png', 'timers.png', 'weather.png', 'clipboard.png', 'notes.png', 'translation.png',
    'controls.png', 'appearance.png', 'bare.png', 'day-bar.png', 'plain-focus.png', 'plain-weather.png',
    'plain.gif', 'landscape.gif', 'plain.mp4', 'landscape.mp4'
)
$copies = @()
foreach ($file in @('README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
    $copies += @{ Source = Join-Path $root $file; Destination = Join-Path $publishRoot $file }
}
foreach ($file in $publicDocs) {
    $copies += @{ Source = Join-Path $root "docs\$file"; Destination = Join-Path $publishRoot "docs\$file" }
}
$packages = @(
    @{ Library = 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64'; Package = 'microsoft.netcore.app.runtime.win-x64'; Files = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT'); Required = $false },
    @{ Library = 'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64'; Package = 'microsoft.windowsdesktop.app.runtime.win-x64'; Files = @('LICENSE'); Required = $false },
    @{ Library = 'runtimepack.Microsoft.AspNetCore.App.Runtime.win-x64'; Package = 'microsoft.aspnetcore.app.runtime.win-x64'; Files = @('LICENSE.txt', 'THIRD-PARTY-NOTICES.TXT'); Required = $false },
    @{ Library = 'Panlingo.LanguageIdentification.FastText'; Package = 'panlingo.languageidentification.fasttext'; Files = @('LICENSE_FASTTEXT'); Required = $true },
    @{ Library = 'Panlingo.LanguageIdentification.FastText.Native'; Package = 'panlingo.languageidentification.fasttext.native'; Files = @('LICENSE_FASTTEXT'); Required = $true }
)
foreach ($package in $packages) {
    $resolved = @($libraries | Where-Object { $_ -match ('^' + [regex]::Escape($package.Library) + '/[^/]+$') })
    if ($resolved.Count -eq 0 -and -not $package.Required) { continue } # Framework-dependent publish does not bundle runtime packs.
    if ($resolved.Count -ne 1) { throw "Expected one resolved $($package.Library) version in $depsPath; found $($resolved.Count)." }
    $version = $resolved[0].Substring($resolved[0].LastIndexOf('/') + 1)
    if ($version -notmatch '^[0-9A-Za-z][0-9A-Za-z.+-]*$') { throw "Invalid package version in ${depsPath}: $version" }
    foreach ($file in $package.Files) {
        $source = Join-Path $NuGetPackages "$($package.Package)\$version\$file"
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
            throw "Required redistribution notice is missing: $source. Restore the resolved package or set NUGET_PACKAGES to its cache folder."
        }
        $copies += @{ Source = $source; Destination = Join-Path $publishRoot "licenses\$($package.Package)\$version\$file" }
    }
}
foreach ($copy in $copies) {
    if (-not (Test-Path -LiteralPath $copy.Source -PathType Leaf)) { throw "Required release document is missing: $($copy.Source)" }
}

$docsPath = Join-Path $publishRoot 'docs'
if (Test-Path -LiteralPath $docsPath) {
    if (Get-ChildItem -LiteralPath $docsPath -Directory -Force) { throw "Use a clean publish folder; unexpected documentation subdirectories exist in $docsPath." }
    Get-ChildItem -LiteralPath $docsPath -File -Force | Where-Object { $_.Name -notin $publicDocs } | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
}
foreach ($copy in $copies) {
    New-Item -ItemType Directory -Path (Split-Path $copy.Destination -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $copy.Source -Destination $copy.Destination -Force
}
Write-Host "Staged public documentation and $($copies.Count - 3 - $publicDocs.Count) resolved package notices."
