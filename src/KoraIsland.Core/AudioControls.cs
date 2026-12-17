using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public sealed record AudioEndpoint(string Id, string Name);
public sealed record AudioSessionReading(string InstanceId, string ExePath, string Name, float Volume, bool Muted, float Peak,
    bool IsSystem, string DeviceId, bool Active);
public sealed record AudioApp(string Key, string Name, string ExePath, float Volume, bool Muted, bool Mixed, float Peak, bool IsSystem,
    string? OtherDevice, IReadOnlyList<AudioSessionReading> Sessions);

public static class AudioMixer
{
    public static IReadOnlyList<AudioApp> Group(IEnumerable<AudioSessionReading> sessions, string defaultDeviceId) =>
        sessions.GroupBy(s => s.IsSystem ? "\u0001system" : s.ExePath, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.ToList();
                float top = list.Max(s => s.Volume), low = list.Min(s => s.Volume);
                var devices = list.Select(s => s.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return new AudioApp(g.Key, list[0].IsSystem ? "System sounds" : list[0].Name, list[0].ExePath, top,
                    list.All(s => s.Muted), top - low > 0.005f, list.Max(s => s.Peak), list[0].IsSystem,
                    devices.Length == 1 && !string.Equals(devices[0], defaultDeviceId, StringComparison.OrdinalIgnoreCase) ? devices[0] : null,
                    list);
            })
            .OrderBy(a => a.IsSystem)
            .ThenByDescending(a => a.Peak > 0 || a.Sessions.Any(s => s.Active))
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}

public static class AudioDevices
{
    public static AudioEndpoint? Next(IReadOnlyList<string> favorites, IReadOnlyList<AudioEndpoint> present, string? current)
    {
        var ring = favorites.Count > 0
            ? favorites.Select(id => present.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))).OfType<AudioEndpoint>().ToList()
            : present.ToList();
        if (ring.Count == 0) return null;
        int at = ring.FindIndex(p => string.Equals(p.Id, current, StringComparison.OrdinalIgnoreCase));
        var next = ring[(at + 1) % ring.Count];
        return string.Equals(next.Id, current, StringComparison.OrdinalIgnoreCase) ? null : next;
    }
}
