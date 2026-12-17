using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public enum IslandMode { Idle, Activity, Preview, Expanded, Alert, Hidden, Peek }
// Keep the remaining module IDs stable. Value 6 is retired.
public enum IslandModule { Media, Shelf, Clipboard, Notes, Dictation, Weather, Timers = 7, Drop, Controls }
public sealed class IslandState
{
    public bool ManuallyHidden { get; set; }
    public bool Suppressed { get; set; }
    /// <summary>When suppressed by a fullscreen app, keep a thin notch at the screen edge instead of hiding.</summary>
    public bool PeekEnabled { get; set; }
    /// <summary>The pointer is on the fullscreen notch, so the island temporarily drops down over the app.</summary>
    public bool PeekRevealed { get; set; }
    /// <summary>Rest as the notch everywhere, not only over fullscreen apps; hovering drops the island down.</summary>
    public bool AlwaysPeek { get; set; }
    /// <summary>Rest as the bar at the top edge instead of the notch; only fullscreen apps or <see cref="Minimized"/> shrink it.</summary>
    public bool StayDown { get; set; }
    /// <summary>Tucked into the notch with the shortcut until it is pressed again.</summary>
    public bool Minimized { get; set; }
    /// <summary>True while the island is at rest as a notch (or would be, once it collapses).</summary>
    public bool NotchMode => AlwaysPeek || Minimized || (Suppressed && PeekEnabled);
    private bool RestsDown => StayDown && !Minimized && !Suppressed;
    public bool Expanded { get; set; }
    public bool Preview { get; set; }
    public bool HasActivity { get; set; }
    public bool HasAlert { get; set; }
    public IslandModule Module { get; set; } = IslandModule.Media;
    public IslandMode Mode => ManuallyHidden ? IslandMode.Hidden
        : Suppressed && !PeekEnabled && !PeekRevealed ? IslandMode.Hidden
        : NotchMode && !PeekRevealed && !RestsDown ? IslandMode.Peek
        : Expanded ? IslandMode.Expanded : Preview ? IslandMode.Preview
        : HasAlert ? IslandMode.Alert : HasActivity ? IslandMode.Activity : IslandMode.Idle;
    public void Collapse() { Expanded = false; Preview = false; PeekRevealed = false; }
    public void Open(IslandModule module) { ManuallyHidden = false; PeekRevealed = true; Module = module; Expanded = true; Preview = false; }
}

public sealed record IslandAlert(string Key, string Title, string Detail, string Symbol,
    int Priority, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, IslandModule Module);

/// <summary>Bounded, keyed alerts. Highest priority wins; interrupted alerts resume only if still fresh.</summary>
public sealed class AlertQueue
{
    private readonly List<IslandAlert> _alerts = new();
    private readonly TimeProvider _clock;
    public AlertQueue(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;
    public bool Paused { get; set; }
    public IslandAlert? Current
    {
        get
        {
            if (_alerts.Count == 0) return null;
            var now = _clock.GetUtcNow();
            IslandAlert? best = null;
            for (int i = _alerts.Count - 1; i >= 0; i--)
            {
                var alert = _alerts[i];
                if (alert.ExpiresUtc <= now) { _alerts.RemoveAt(i); continue; }
                if (best is null || alert.Priority > best.Priority ||
                    alert.Priority == best.Priority && alert.CreatedUtc >= best.CreatedUtc) best = alert;
            }
            return Paused ? null : best;
        }
    }
    public void Push(string key, string title, string detail, string symbol, int priority,
        TimeSpan lifetime, IslandModule module)
    {
        _alerts.RemoveAll(a => a.Key == key || a.ExpiresUtc <= _clock.GetUtcNow());
        if (lifetime <= TimeSpan.Zero || Paused) return;
        var now = _clock.GetUtcNow();
        _alerts.Add(new(key, title, detail, symbol, priority, now, now + lifetime, module));
        if (_alerts.Count > 16)
        {
            var discard = _alerts.OrderBy(a => a.Priority).ThenBy(a => a.CreatedUtc).First();
            _alerts.Remove(discard);
        }
    }
    public void Remove(string key) => _alerts.RemoveAll(a => a.Key == key);
    public void Clear() => _alerts.Clear();
}
