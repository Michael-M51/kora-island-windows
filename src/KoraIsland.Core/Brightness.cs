using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public sealed record BrightnessRange(uint Maximum, byte[] Levels)
{
    public static BrightnessRange? Ddc(uint maximum) => maximum is >= 1 and <= 1000 ? new(maximum, Array.Empty<byte>()) : null;
    public static BrightnessRange Wmi(byte[] levels) => new(100, levels.Where(l => l <= 100).Distinct().Order().ToArray());
    public int ToPercent(uint raw) => (int)Math.Round(Math.Min(raw, Maximum) * 100.0 / Maximum);
    public uint FromPercent(int percent)
    {
        uint raw = (uint)Math.Round(Math.Clamp(percent, 0, 100) * Maximum / 100.0);
        return Levels.Length == 0 ? raw : Levels.MinBy(l => Math.Abs(l - (int)raw));
    }
}

public sealed class BrightnessQueue(TimeProvider? clock = null)
{
    public static readonly TimeSpan PostWriteDelay = TimeSpan.FromMilliseconds(50);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, int> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _readyAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = new();

    public void Set(string display, int percent)
    {
        if (!_pending.ContainsKey(display)) _order.Add(display);
        _pending[display] = Math.Clamp(percent, 0, 100);
    }
    public (string Display, int Percent)? Next()
    {
        var now = _clock.GetUtcNow();
        foreach (var display in _order.ToArray())
        {
            if (_busy.Contains(display) || (_readyAt.TryGetValue(display, out var at) && at > now)) continue;
            int percent = _pending[display];
            _pending.Remove(display); _order.Remove(display); _busy.Add(display);
            return (display, percent);
        }
        return null;
    }
    public void Done(string display) { _busy.Remove(display); _readyAt[display] = _clock.GetUtcNow() + PostWriteDelay; }
    public TimeSpan? WaitHint => _order.Count == 0 ? null : _order.Where(d => !_busy.Contains(d))
        .Select(d => _readyAt.TryGetValue(d, out var at) ? at - _clock.GetUtcNow() : TimeSpan.Zero)
        .DefaultIfEmpty(TimeSpan.FromMilliseconds(10)).Min();
    public bool HasPending => _order.Count != 0;
}

public static class DisplayIds
{
    public static string ToInstance(string devicePath)
    {
        var parts = devicePath.TrimStart('\\', '?').Split('#');
        return parts.Length >= 3 ? string.Join('\\', parts.Take(3)).ToUpperInvariant() : devicePath.ToUpperInvariant();
    }
    public static bool SameMonitor(string devicePath, string wmiInstanceName)
    {
        var stem = wmiInstanceName.ToUpperInvariant();
        int suffix = stem.LastIndexOf('_');
        if (suffix > 0) stem = stem[..suffix];
        return ToInstance(devicePath) == stem;
    }
}
