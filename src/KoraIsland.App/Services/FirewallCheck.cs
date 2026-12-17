using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace KoraIsland.App.Services;

internal enum FirewallVerdict { Unknown, Allowed, NoRule, Blocked }
internal static class FirewallCheck
{
    private const int Inbound = 1, Block = 0, PrivateProfile = 2;
    public static string Exe => Environment.ProcessPath ?? "";
    public static FirewallVerdict Private()
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;
            bool allow = false, block = false;
            foreach (dynamic rule in policy.Rules)
            {
                if ((int)rule.Direction != Inbound || !(bool)rule.Enabled || ((int)rule.Profiles & PrivateProfile) == 0) continue;
                string? program = rule.ApplicationName;
                if (string.IsNullOrWhiteSpace(program) || !SamePath(Environment.ExpandEnvironmentVariables(program), Exe)) continue;
                if ((int)rule.Action == Block) block = true; else allow = true;
            }
            return block ? FirewallVerdict.Blocked : allow ? FirewallVerdict.Allowed : FirewallVerdict.NoRule;
        }
        catch (Exception e) { AppLog.Write("Drop.Firewall", e); return FirewallVerdict.Unknown; }
    }
    /// <summary>Runs only from the user's explicit Fix action and may request elevation.</summary>
    public static async Task<bool> FixAsync()
    {
        var exe = Exe;
        if (exe.Length == 0 || exe.Contains('"') || exe.Contains('\n') || exe.Contains('\r')) return false;
        var quotedExe = exe.Replace("'", "''", StringComparison.Ordinal);
        var script = $"$ErrorActionPreference='Stop'; $exe='{quotedExe}'; Get-NetFirewallRule -PolicyStore PersistentStore -Direction Inbound -Action Block -ErrorAction SilentlyContinue | Where-Object {{ $_.DisplayName -in @('Kora Island Drop Block','Kora Island Block') -or $_.Group -eq 'Kora Island' }} | ForEach-Object {{ $rule=$_; $filters=@($rule | Get-NetFirewallApplicationFilter); if ($filters | Where-Object {{ $_.Program -and [string]::Equals([Environment]::ExpandEnvironmentVariables($_.Program),$exe,[StringComparison]::OrdinalIgnoreCase) }}) {{ Remove-NetFirewallRule -InputObject $rule }} }}; if (-not (Get-NetFirewallRule -PolicyStore PersistentStore -DisplayName 'Kora Island Drop' -ErrorAction SilentlyContinue)) {{ New-NetFirewallRule -PolicyStore PersistentStore -DisplayName 'Kora Island Drop' -Group 'Kora Island' -Direction Inbound -Action Allow -Program $exe -Profile Private -Enabled True | Out-Null }}";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (TimeoutException) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return false; }
            return process.ExitCode == 0 && Private() == FirewallVerdict.Allowed;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return false; }
        catch (Exception e) { AppLog.Write("Drop.FirewallFix", e); return false; }
    }
    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
}
