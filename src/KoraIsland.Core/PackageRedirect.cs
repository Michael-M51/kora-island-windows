using System;

namespace KoraIsland.Core;

/// <summary>
/// A packaged (MSIX) app such as Claude Code can start Kora inside its own container. Windows then
/// writes new AppData files to that app's private <c>Packages\&lt;name&gt;\LocalCache</c> folder and HKCU
/// changes to its private hive, so settings and the startup entry never reach the real profile.
/// </summary>
public static class PackageRedirect
{
    /// <summary>True when a file's resolved path (GetFinalPathNameByHandle) sits in a package's LocalCache.</summary>
    public static bool IsRedirected(string finalPath)
    {
        var parts = finalPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("Packages", StringComparison.OrdinalIgnoreCase)
                && parts[i + 2].Equals("LocalCache", StringComparison.OrdinalIgnoreCase)
                && i > 0 && parts[i - 1].Equals("Local", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
