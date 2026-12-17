using System;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.ApplicationModel;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;
internal static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static async Task<bool> IsEnabledAsync()
    {
        if (Native.HasPackageIdentity)
        {
            var task = await StartupTask.GetAsync("KoraIslandStartup");
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("KoraIsland") is string;
    }
    public static async Task SetAsync(bool enabled)
    {
        if (Native.HasPackageIdentity)
        {
            var task = await StartupTask.GetAsync("KoraIslandStartup");
            if (!enabled) { task.Disable(); return; }
            var state = await task.RequestEnableAsync();
            if (state is not (StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy))
                throw new InvalidOperationException("Startup is disabled by Windows or policy. Check Settings > Apps > Startup.");
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
            if (!exe.EndsWith("KoraIsland.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Launch the published KoraIsland.exe before enabling startup.");
            key.SetValue("KoraIsland", $"\"{exe}\" --startup", RegistryValueKind.String);
        }
        else key.DeleteValue("KoraIsland", throwOnMissingValue: false);
    }
}
