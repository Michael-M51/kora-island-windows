using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// When another packaged app (Claude Code, for one) starts Kora inside its container, Kora's settings and
/// its startup entry land in that app's private copy of the profile: Explorer never sees the entry, so Kora
/// doesn't start at sign-in, and a normal launch finds none of the settings. A plain launch in that state
/// hands itself to Explorer, which starts Kora again outside the container.
/// </summary>
internal static class ContainerLaunch
{
    // Explorer normally hands the launch to a COM-started instance that has the shell's environment, so this
    // only reaches the new Kora when the hand-off failed and it is still inside the container: no second try.
    private const string RelaunchedVariable = "KORA_ISLAND_RELAUNCHED";

    /// <returns>True when a new instance was started outside the container and this one should exit.</returns>
    public static bool RelaunchOutside(string[] args)
    {
        // Arguments come from the startup entry, a restart, --exit or review tooling; Explorer can't pass
        // them on. Review runs use their own data folder on purpose, and a packaged Kora owns its container.
        if (args.Length > 0 || Native.HasPackageIdentity
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KORA_ISLAND_DATA_DIR"))
            || Environment.GetEnvironmentVariable(RelaunchedVariable) is not null) return false;
        try
        {
            if (!InsideForeignPackage() || Environment.ProcessPath is not { } exe) return false;
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { ArgumentList = { exe }, UseShellExecute = false };
            start.Environment[RelaunchedVariable] = "1";
            using var explorer = Process.Start(start);
            AppLog.Write("Application.HandedToExplorer");
            return explorer is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            AppLog.Write("Application.ContainerCheck", e);
            return false;
        }
    }

    // Registry redirection can't be seen from inside, but file redirection can. Folders that already exist in
    // the real AppData are written in place, so the probe is a new top-level folder: inside a container
    // Windows creates that in the package's cache.
    private static bool InsideForeignPackage()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), $"Kora-probe-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        try
        {
            using var probe = new FileStream(Path.Combine(folder, "probe.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return PackageRedirect.IsRedirected(Native.FinalPath(probe.SafeFileHandle));
        }
        finally { try { Directory.Delete(folder); } catch (IOException) { } }
    }
}
