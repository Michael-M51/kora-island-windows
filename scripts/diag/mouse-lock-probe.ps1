<#
.SYNOPSIS
  Diagnostic probe for the "mouse locks after a quick double press" bug. Not shipped.

.DESCRIPTION
  Polls input state every -IntervalMs and appends a line to the log whenever
  anything changes. It records button/modifier state, mouse capture, the
  foreground and under-cursor windows (process name only) and whether the Kora
  Island window is hung. It never records window titles, keystrokes or content.

  Reading the log after a lock:
    XBUTTON1 (or any button) stays down        -> a button-up was swallowed by a global hook
    hwndCapture set to a window that never
      clears (and no button down)               -> a window stranded its mouse capture
    clipRect smaller than the screen            -> something called ClipCursor
    hung=1                                      -> the Kora window stopped pumping messages

  Run:  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\diag\mouse-lock-probe.ps1
  Stop: Ctrl+C. Default log: %LOCALAPPDATA%\Kora\diag\mouse-lock-probe.log
#>
param(
    [int]$IntervalMs = 100,
    [int]$DurationSec = 0,
    [int]$StuckWarnSec = 3,
    [string]$LogPath = (Join-Path $env:LOCALAPPDATA 'Kora\diag\mouse-lock-probe.log')
)

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class KoraProbe
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO info);
    [DllImport("user32.dll")] public static extern bool GetClipCursor(out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);

    // True when any visible top-level window of the process is hung.
    public static bool AnyWindowHung(uint targetPid)
    {
        bool hung = false;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == targetPid && IsWindowVisible(h) && IsHungAppWindow(h)) { hung = true; return false; }
            return true;
        }, IntPtr.Zero);
        return hung;
    }
}
'@

$VK = [ordered]@{
    LBUTTON = 0x01; RBUTTON = 0x02; MBUTTON = 0x04; XBUTTON1 = 0x05; XBUTTON2 = 0x06
    CTRL = 0x11; SHIFT = 0x10; ALT = 0x12; LWIN = 0x5B; RWIN = 0x5C
}
$ButtonNames = @('LBUTTON', 'RBUTTON', 'MBUTTON', 'XBUTTON1', 'XBUTTON2')
$procNames = @{}

function Get-ProcName([IntPtr]$hwnd) {
    if ($hwnd -eq [IntPtr]::Zero) { return '-' }
    $pid_ = [uint32]0
    [void][KoraProbe]::GetWindowThreadProcessId($hwnd, [ref]$pid_)
    if ($pid_ -eq 0) { return '?' }
    if (-not $procNames.ContainsKey($pid_)) {
        try { $procNames[$pid_] = [System.Diagnostics.Process]::GetProcessById([int]$pid_).ProcessName }
        catch { $procNames[$pid_] = "pid$pid_" }
    }
    return $procNames[$pid_]
}

function Get-Snapshot {
    $s = [ordered]@{}
    foreach ($name in $VK.Keys) {
        $s[$name] = if (([KoraProbe]::GetAsyncKeyState($VK[$name]) -band 0x8000) -ne 0) { 1 } else { 0 }
    }

    $gti = New-Object KoraProbe+GUITHREADINFO
    $gti.cbSize = [uint32][System.Runtime.InteropServices.Marshal]::SizeOf([type][KoraProbe+GUITHREADINFO])
    if ([KoraProbe]::GetGUIThreadInfo(0, [ref]$gti)) {
        $s['capture'] = if ($gti.hwndCapture -eq [IntPtr]::Zero) { '-' } else { '0x{0:X}/{1}' -f $gti.hwndCapture.ToInt64(), (Get-ProcName $gti.hwndCapture) }
        $s['active'] = Get-ProcName $gti.hwndActive
        $f = $gti.flags
        $flags = @()
        if ($f -band 0x2)  { $flags += 'INMOVESIZE' }
        if ($f -band 0x4)  { $flags += 'INMENUMODE' }
        if ($f -band 0x8)  { $flags += 'SYSMENUMODE' }
        if ($f -band 0x10) { $flags += 'POPUPMENUMODE' }
        $s['guiFlags'] = if ($flags.Count) { $flags -join '|' } else { '-' }
    } else {
        $s['capture'] = '?'; $s['active'] = '?'; $s['guiFlags'] = '?'
    }

    $clip = New-Object KoraProbe+RECT
    if ([KoraProbe]::GetClipCursor([ref]$clip)) {
        $full = ($clip.Left -le 0 -and $clip.Top -le 0 -and
                 $clip.Right -ge ([KoraProbe]::GetSystemMetrics(78) - 1) -and
                 $clip.Bottom -ge ([KoraProbe]::GetSystemMetrics(79) - 1))
        $s['clipRect'] = if ($full) { 'full' } else { '{0},{1},{2},{3}' -f $clip.Left, $clip.Top, $clip.Right, $clip.Bottom }
    } else { $s['clipRect'] = '?' }

    $s['foreground'] = Get-ProcName ([KoraProbe]::GetForegroundWindow())

    $pt = New-Object KoraProbe+POINT
    if ([KoraProbe]::GetCursorPos([ref]$pt)) {
        $s['underCursor'] = Get-ProcName ([KoraProbe]::WindowFromPoint($pt))
    } else { $s['underCursor'] = '?' }

    $hung = 0
    foreach ($p in [System.Diagnostics.Process]::GetProcessesByName('KoraIsland')) {
        if ([KoraProbe]::AnyWindowHung([uint32]$p.Id)) { $hung = 1 }
    }
    $s['hung'] = $hung
    return $s
}

function Write-Log([string]$line) {
    $stamp = (Get-Date).ToString('HH:mm:ss.fff')
    [System.IO.File]::AppendAllText($LogPath, "$stamp $line`r`n")
}

$dir = Split-Path -Parent $LogPath
if (-not (Test-Path $dir)) { [void](New-Item -ItemType Directory -Force $dir) }

$prev = $null
$heldSince = @{}
$warned = @{}
$deadline = if ($DurationSec -gt 0) { (Get-Date).AddSeconds($DurationSec) } else { [datetime]::MaxValue }

Write-Log "== probe start interval=${IntervalMs}ms =="
Write-Host "Logging to $LogPath (Ctrl+C to stop)"
try {
    while ((Get-Date) -lt $deadline) {
        $cur = Get-Snapshot
        if ($null -eq $prev) {
            Write-Log ('INIT ' + (($cur.Keys | ForEach-Object { "$_=$($cur[$_])" }) -join ' '))
        } else {
            $changes = foreach ($k in $cur.Keys) { if ("$($cur[$k])" -ne "$($prev[$k])") { "$k=$($prev[$k])->$($cur[$k])" } }
            if ($changes) { Write-Log ($changes -join ' ') }
        }

        foreach ($b in $ButtonNames) {
            if ($cur[$b] -eq 1) {
                if (-not $heldSince.ContainsKey($b)) { $heldSince[$b] = Get-Date }
                elseif (-not $warned.ContainsKey($b) -and ((Get-Date) - $heldSince[$b]).TotalSeconds -ge $StuckWarnSec) {
                    Write-Log "WARN $b held for >= ${StuckWarnSec}s (stuck down?)"
                    $warned[$b] = $true
                }
            } else {
                $heldSince.Remove($b); $warned.Remove($b)
            }
        }

        $prev = $cur
        Start-Sleep -Milliseconds $IntervalMs
    }
} finally {
    Write-Log '== probe stop =='
}
