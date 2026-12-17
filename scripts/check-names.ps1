# Fails when the name of the project Kora Voice was forked from appears anywhere a user could see it, or
# anywhere in the source outside the few places that have to keep it. Run by Build.cmd and scripts\build.ps1.
#   -Publish <folder>  also checks a publish folder: every file and folder name, the text files, and the
#                      version details of KoraVoice.exe (what Explorer and Task Manager show).
param([string]$Publish = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pattern = 'handy'

# External names that are not ours to change: the model host, the Hugging Face organization that
# publishes the models, and a method of the published key-listener crate.
$allowedAnywhere = 'blob\.handy\.computer|handy-computer|to_handy_string'
# Files that must keep it, and on which lines.
$allowedFiles = @{
    'engine/src-tauri/Cargo.lock'               = '.'                        # the published crate's own name
    'engine/src-tauri/src/catalog/catalog.json' = '.'                        # model repository names
    'engine/src-tauri/src/migrate.rs'           = '.'                        # where older builds kept their data
    'packaging/KoraIsland.iss'                  = '\{app\}\\handy'           # removes an older build's engine folder
    'scripts/check-names.ps1'                   = '.'                        # this file
    'src/KoraIsland.Core/LegacyVoiceData.cs'    = '.'                        # the older settings key, read once
    'tests/KoraIsland.Core.Tests/LegacyVoiceDataTests.cs' = '.'
}
$binary = '\.(png|gif|mp4|ico|icns|wav|onnx|dll|exe|bin|gguf|zip|pfx)$'
$textExtensions = '.md', '.txt', '.json', '.xml', '.config', '.ps1', '.cmd', '.html', '.yml', '.ini'
$problems = [System.Collections.Generic.List[string]]::new()

function Test-Line([string]$File, [int]$Number, [string]$Line, [switch]$Published) {
    $rest = [regex]::Replace($Line, $allowedAnywhere, '', 'IgnoreCase')
    # Preserve the dependency's real name in its build declaration and attribution, including the packaged notice.
    if ($File -eq 'THIRD_PARTY_NOTICES.md' -or (!$Published -and $File -in 'engine/src-tauri/Cargo.toml', '.github/workflows/windows-build.yml')) {
        $rest = $rest -creplace '\bhandy-keys\b', ''
    }
    if ($rest -notmatch $pattern) { return }
    if (!$Published -and $allowedFiles.ContainsKey($File) -and $Line -match $allowedFiles[$File]) { return }
    $prefix = if ($Published) { 'publish: ' } else { '' }
    $problems.Add("$prefix${File}:${Number}: $($Line.Trim())")
}

Push-Location $root
try {
    foreach ($file in (git ls-files)) {
        # Preserve upstream names and licenses in vendored code.
        if ($file -match $binary -or $file -like 'docs/superpowers/*' -or $file -like 'engine/vendor/*') { continue }
        $full = Join-Path $root $file
        if (-not (Test-Path -LiteralPath $full)) { continue }
        $number = 0
        foreach ($line in [System.IO.File]::ReadLines($full)) { $number++; Test-Line $file $number $line }
    }
}
finally { Pop-Location }

if ($Publish) {
    $publishRoot = (Resolve-Path -LiteralPath $Publish).Path.TrimEnd('\')
    foreach ($item in Get-ChildItem -LiteralPath $publishRoot -Recurse -Force) {
        $relative = $item.FullName.Substring($publishRoot.Length + 1)
        if ($item.Name -match $pattern) { $problems.Add("publish: $relative"); continue }
        if ($item.PSIsContainer -or $item.Extension -notin $textExtensions) { continue }
        $number = 0
        foreach ($line in [System.IO.File]::ReadLines($item.FullName)) {
            $number++
            Test-Line $relative $number $line -Published
        }
    }
    $engine = Join-Path $publishRoot 'voice\KoraVoice.exe'
    if (Test-Path -LiteralPath $engine) {
        $info = (Get-Item -LiteralPath $engine).VersionInfo
        foreach ($field in 'ProductName', 'FileDescription', 'CompanyName', 'InternalName', 'OriginalFilename', 'LegalCopyright') {
            if ("$($info.$field)" -match $pattern) { $problems.Add("publish: voice\KoraVoice.exe $field is '$($info.$field)'") }
        }
    }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host $_ }
    Write-Host "Name check failed: $($problems.Count) place(s) above still use the upstream project's name."
    exit 1
}
Write-Host 'Name check passed.'
exit 0
