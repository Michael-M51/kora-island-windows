using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KoraIsland.Core;

/// <summary>
/// Reads Windows' own microphone privacy records (the same data behind the taskbar mic icon). An entry whose
/// LastUsedTimeStop is 0 after a nonzero start is recording right now.
/// </summary>
public static class MicUsage
{
    /// <param name="entries">Registry key name, LastUsedTimeStart, LastUsedTimeStop.</param>
    /// <param name="exclude">Process names (without .exe) to leave out, such as Kora's own voice engine.</param>
    public static IReadOnlyList<string> ActiveApps(IEnumerable<(string Key, long Start, long Stop)> entries, IEnumerable<string>? exclude = null)
    {
        var skip = new HashSet<string>(exclude ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return entries.Where(e => e.Start > 0 && e.Stop == 0)
            .Select(e => (Process: ProcessName(e.Key), Label: Label(e.Key)))
            .Where(e => !skip.Contains(e.Process))
            .Select(e => e.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Desktop apps are stored as their path with '#' for '\'; packaged apps as PackageFamilyName.
    private static string ProcessName(string key) =>
        key.Contains('#') ? Path.GetFileNameWithoutExtension(key.Replace('#', '\\')) : key;

    private static string Label(string key)
    {
        if (key.Contains('#')) return ProcessName(key);
        var name = key.Split('_')[0];
        return name[(name.LastIndexOf('.') + 1)..];
    }
}
