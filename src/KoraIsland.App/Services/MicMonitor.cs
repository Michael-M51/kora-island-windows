using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using KoraIsland.Core;
using Microsoft.Win32;

namespace KoraIsland.App.Services;

/// <summary>Which apps are recording from the microphone right now, from Windows' own privacy records.</summary>
internal sealed class MicMonitor : IDisposable
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    // Kora's own voice engine already shows its state in the island.
    private static readonly string[] Own = { "KoraVoice", "KoraIsland" };
    private readonly DispatcherTimer _poll;
    public IReadOnlyList<string> Apps { get; private set; } = Array.Empty<string>();
    public bool InUse => Apps.Count > 0;
    /// <summary>Raised with the apps that just started using the mic (empty when it went quiet).</summary>
    public event Action<IReadOnlyList<string>>? Changed;

    public MicMonitor(Dispatcher dispatcher)
    {
        // A 2 s registry poll, a few dozen tiny reads. RegNotifyChangeKeyValue would replace it if it ever shows up in a profile.
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Poll(), dispatcher);
        _poll.Stop();
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled) { _poll.Start(); Poll(); }
        else { _poll.Stop(); Update(Array.Empty<string>()); }
    }

    private void Poll()
    {
        try { Update(MicUsage.ActiveApps(Read(), Own)); }
        catch (Exception e) { AppLog.Write("Mic.Poll", e); _poll.Stop(); }
    }

    private void Update(IReadOnlyList<string> apps)
    {
        if (apps.SequenceEqual(Apps)) return;
        var started = apps.Except(Apps).ToList();
        Apps = apps;
        Changed?.Invoke(started);
    }

    private static IEnumerable<(string, long, long)> Read()
    {
        using var root = Registry.CurrentUser.OpenSubKey(Store);
        if (root is null) yield break;
        foreach (var name in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(name);
            if (key is null) continue;
            if (name == "NonPackaged")
            {
                foreach (var app in key.GetSubKeyNames())
                {
                    using var entry = key.OpenSubKey(app);
                    if (entry is not null) yield return (app, Long(entry, "LastUsedTimeStart"), Long(entry, "LastUsedTimeStop"));
                }
            }
            else yield return (name, Long(key, "LastUsedTimeStart"), Long(key, "LastUsedTimeStop"));
        }
    }

    private static long Long(RegistryKey key, string name) => key.GetValue(name) is long value ? value : 0;

    public void Dispose() => _poll.Stop();
}
