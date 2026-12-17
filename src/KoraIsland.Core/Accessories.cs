using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public enum AccessoryKind { Other, Headphones, Mouse, Keyboard, Controller }
public sealed record AccessoryReading(string ContainerId, string NodeId, string Name, AccessoryKind Kind, int? Percent,
    bool? Charging, bool Connected, DateTimeOffset AtUtc);
public sealed record Accessory(string Id, string Name, AccessoryKind Kind, int? Percent, bool? Charging, bool Connected,
    DateTimeOffset? ReadAtUtc);

public sealed class AccessoryBoard
{
    private readonly Dictionary<string, Accessory> _devices = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<Accessory> Devices => _devices.Values.OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToList();
    public Accessory Apply(AccessoryReading reading)
    {
        int? percent = reading.Percent is >= 0 and <= 100 ? reading.Percent : null;
        _devices.TryGetValue(reading.ContainerId, out var old);
        var next = new Accessory(reading.ContainerId,
            string.IsNullOrWhiteSpace(reading.Name) ? old?.Name ?? "Device" : reading.Name,
            reading.Kind != AccessoryKind.Other ? reading.Kind : old?.Kind ?? AccessoryKind.Other,
            percent ?? old?.Percent, reading.Charging ?? (percent is null ? old?.Charging : null), reading.Connected,
            percent is not null ? reading.AtUtc : old?.ReadAtUtc);
        _devices[reading.ContainerId] = next;
        return next;
    }
    public void Remove(string containerId) => _devices.Remove(containerId);
    public void Merge(string sourceId, string targetId)
    {
        if (string.Equals(sourceId, targetId, StringComparison.OrdinalIgnoreCase) || !_devices.Remove(sourceId, out var source)) return;
        if (!_devices.TryGetValue(targetId, out var target))
        {
            _devices[targetId] = source with { Id = targetId };
            return;
        }
        bool sourceNewer = source.ReadAtUtc > target.ReadAtUtc;
        _devices[targetId] = target with
        {
            Name = target.Name == "Device" ? source.Name : target.Name,
            Kind = target.Kind == AccessoryKind.Other ? source.Kind : target.Kind,
            Percent = sourceNewer ? source.Percent : target.Percent,
            Charging = source.Charging ?? target.Charging,
            Connected = source.Connected || target.Connected,
            ReadAtUtc = sourceNewer ? source.ReadAtUtc : target.ReadAtUtc
        };
    }
}

public sealed class AccessoryAlerts(IEnumerable<string>? latched = null)
{
    private readonly HashSet<string> _latched = new(latched ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> Latched => _latched;
    public bool ShouldAlert(string id, int? percent, bool connected, bool? charging, int threshold)
    {
        if (charging == true || percent > threshold + 5) { _latched.Remove(id); return false; }
        if (!connected || percent is not { } level || level > threshold || !_latched.Add(id)) return false;
        return true;
    }
}
