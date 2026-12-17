param(
    [Parameter(Mandatory)][string]$FilePath,
    [Parameter(Mandatory)][string[]]$Arguments,
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 180,
    [Parameter(Mandatory)][string]$LogPath
)
$ErrorActionPreference = 'Stop'
$start = [System.Diagnostics.ProcessStartInfo]::new($FilePath)
$start.WorkingDirectory = (Get-Location).ProviderPath
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
$process = [System.Diagnostics.Process]::Start($start)
$output = $process.StandardOutput.ReadToEndAsync()
$errors = $process.StandardError.ReadToEndAsync()
if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
    $process.Kill($true)
    $process.WaitForExit(5000) | Out-Null
    Set-Content -LiteralPath $LogPath -Value ($output.GetAwaiter().GetResult() + $errors.GetAwaiter().GetResult())
    throw "Command exceeded $TimeoutSeconds seconds. See $LogPath."
}
Set-Content -LiteralPath $LogPath -Value ($output.GetAwaiter().GetResult() + $errors.GetAwaiter().GetResult())
$exitCode = $process.ExitCode
$process.Dispose()
Get-Content -LiteralPath $LogPath | Select-Object -Last 8
exit $exitCode
