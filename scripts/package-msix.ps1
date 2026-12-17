[CmdletBinding()]
param([string]$CertificateThumbprint = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET 10 SDK first.' }
    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $sdk = Get-ChildItem $sdkRoot -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'x64\makeappx.exe') } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $sdk) { throw 'Install a Windows SDK containing makeappx.exe and signtool.exe first.' }
    $makeappx = Join-Path $sdk.FullName 'x64\makeappx.exe'
    $signtool = Join-Path $sdk.FullName 'x64\signtool.exe'
    & dotnet run --project tests/KoraIsland.Core.Tests/KoraIsland.Core.Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
    $stage = Join-Path $root 'artifacts\msix-stage'
    if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    & dotnet publish src/KoraIsland.App/KoraIsland.App.csproj -c Release -r win-x64 --self-contained true -o $stage
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    Copy-Item packaging/AppxManifest.xml $stage/AppxManifest.xml
    Copy-Item packaging/Assets $stage/Assets -Recurse
    Copy-Item LICENSE, THIRD_PARTY_NOTICES.md $stage/
    Copy-Item docs $stage/docs -Recurse
    $package = Join-Path $root 'artifacts\Kora-Island-0.1.0-x64.msix'
    & $makeappx pack /d $stage /p $package /o
    if ($LASTEXITCODE -ne 0) { throw 'MSIX packaging or manifest validation failed.' }
    if ($CertificateThumbprint) {
        $thumbprint = $CertificateThumbprint.Replace(' ', '')
        $certificate = Get-Item "Cert:\CurrentUser\My\$thumbprint"
        if (-not $certificate.HasPrivateKey) { throw 'The selected certificate has no private key.' }
        if ($certificate.Subject -ne 'CN=KoraIsland.Local') { throw 'Certificate subject must match the manifest Publisher. Change the manifest for your own signing identity.' }
        & $signtool sign /fd SHA256 /sha1 $thumbprint /s My $package
        if ($LASTEXITCODE -ne 0) { throw 'Package signing failed.' }
        Write-Host "Signed package: $package"
        Write-Host 'Windows still must trust your signing identity. This script installs nothing and changes no certificate trust.'
    } else {
        Write-Host "Created UNSIGNED package: $package"
        Write-Host 'An unsigned MSIX is not an install-ready release. See docs/PACKAGING.md.'
    }
} finally { Pop-Location }
