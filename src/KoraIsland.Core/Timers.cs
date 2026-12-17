using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KoraIsland.Core;

public static partial class TimerInput
{
    public static readonly TimeSpan Min = TimeSpan.FromSeconds(1), Max = TimeSpan.FromHours(24);

    /// <summary>Parses minutes, unit forms (1h30m), m:ss and h:mm:ss, bounded to 1 second–24 hours.</summary>
    public static TimeSpan? Parse(string? text)
    {
        try
        {
            var s = (text ?? "").Trim().ToLowerInvariant();
            TimeSpan? value = null;
            if (double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minutes))
            {
                if (!double.IsFinite(minutes)) return null;
                value = TimeSpan.FromMinutes(minutes);
            }
            else if (Clock().Match(s) is { Success: true } c)
            {
                int a = int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture), b = int.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
                bool hours = c.Groups[3].Success;
                int seconds = hours ? int.Parse(c.Groups[3].Value, CultureInfo.InvariantCulture) : b;
                if (seconds > 59 || (hours && b > 59)) return null;
                value = hours ? new TimeSpan(a, b, seconds) : new TimeSpan(0, a, b);
            }
            else if (Units().Match(s) is { Success: true, Length: > 0 } u && u.Value.Trim().Length > 0)
            {
                if (u.Groups.Cast<Group>().Skip(1).All(g => !g.Success)) return null;
                value = TimeSpan.FromHours(Num(u.Groups[1])) + TimeSpan.FromMinutes(Num(u.Groups[2])) + TimeSpan.FromSeconds(Num(u.Groups[3]));
            }
            return value is { } v && v >= Min && v <= Max ? v : null;
        }
        catch (OverflowException) { return null; }
        static double Num(Group g) => g.Success ? double.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>m:ss or h:mm:ss, rounding up so a running timer never shows zero before it finishes.</summary>
    public static string Format(TimeSpan remaining)
    {
        var t = TimeSpan.FromSeconds((long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    [GeneratedRegex(@"^([0-9]{1,2}):([0-9]{2})(?::([0-9]{2}))?$")] private static partial Regex Clock();
    [GeneratedRegex(@"^(?:([0-9]+(?:\.[0-9]+)?)\s*h)?\s*(?:([0-9]+(?:\.[0-9]+)?)\s*m)?\s*(?:([0-9]+(?:\.[0-9]+)?)\s*s)?$")] private static partial Regex Units();
}

public enum TimerState { Running, Paused, Done }
public enum FocusPhase { None, Work, Break, LongBreak }

/// <summary>Running timers keep a UTC deadline; paused timers keep the remaining duration.</summary>
public sealed record TimerEntry(string Id, string Label, TimeSpan Duration, TimerState State, DateTimeOffset? DeadlineUtc,
    TimeSpan Remaining, FocusPhase Phase, DateTimeOffset CreatedUtc)
{
    public TimeSpan RemainingAt(DateTimeOffset now) => State switch
    {
        TimerState.Running when DeadlineUtc is { } d => d > now ? d - now : TimeSpan.Zero,
        TimerState.Paused => Remaining,
        _ => TimeSpan.Zero
    };
    public double ProgressAt(DateTimeOffset now) => Duration <= TimeSpan.Zero ? 1 : Math.Clamp(1 - RemainingAt(now).TotalSeconds / Duration.TotalSeconds, 0, 1);
}

public sealed record TimersSnapshot(int Version, TimerEntry[] Timers, int CompletedWork)
{
    public static TimersSnapshot Empty => new(1, Array.Empty<TimerEntry>(), 0);
}

/// <summary>Up to three durable deadline timers, all evaluated against the injected wall clock.</summary>
public sealed class TimerBoard
{
    public const int Capacity = 3, MaxLabel = 40;
    private readonly TimeProvider _clock;
    private readonly List<TimerEntry> _items = new();

    public TimerBoard(TimeProvider? clock = null, IEnumerable<TimerEntry>? saved = null)
    {
        _clock = clock ?? TimeProvider.System;
        foreach (var t in (saved ?? Array.Empty<TimerEntry>()).Where(Valid).Take(Capacity)) _items.Add(t);
    }
    public IReadOnlyList<TimerEntry> Items => _items.ToArray();
    public TimerEntry? Get(string id) => _items.FirstOrDefault(t => t.Id == id);
    public bool HasRunning => _items.Any(t => t.State == TimerState.Running);
    public TimerEntry? Nearest
    {
        get
        {
            TimerEntry? next = null;
            foreach (var timer in _items)
                if (timer.State == TimerState.Running && (next is null || timer.DeadlineUtc < next.DeadlineUtc ||
                    timer.DeadlineUtc == next.DeadlineUtc && timer.CreatedUtc < next.CreatedUtc)) next = timer;
            return next;
        }
    }
    public DateTimeOffset? NextDeadline => Nearest?.DeadlineUtc;
    public TimerEntry? Countdown => Nearest ?? _items.Find(t => t.State == TimerState.Paused);

    public TimerEntry? Start(TimeSpan duration, string? label, FocusPhase phase = FocusPhase.None)
    {
        if (_items.Count >= Capacity || duration < TimerInput.Min || duration > TimerInput.Max) return null;
        if (HasFocusConflict(phase)) return null;
        var now = _clock.GetUtcNow();
        var entry = new TimerEntry(Guid.NewGuid().ToString("N")[..12], Clean(label), duration, TimerState.Running, now + duration, duration, phase, now);
        _items.Add(entry); return entry;
    }
    public bool Pause(string id) => Update(id, t => t.State != TimerState.Running ? null
        : t with { State = TimerState.Paused, Remaining = t.RemainingAt(_clock.GetUtcNow()), DeadlineUtc = null });
    public bool Resume(string id) => Update(id, t => t.State != TimerState.Paused || HasFocusConflict(t.Phase, id) ? null
        : t with { State = TimerState.Running, DeadlineUtc = _clock.GetUtcNow() + t.Remaining });
    public bool Restart(string id) => Update(id, t => HasFocusConflict(t.Phase, id) ? null
        : t with { State = TimerState.Running, DeadlineUtc = _clock.GetUtcNow() + t.Duration, Remaining = t.Duration });
    public bool Add(string id, TimeSpan delta) => Update(id, t =>
    {
        if (t.State is not (TimerState.Running or TimerState.Paused)) return null;
        var now = _clock.GetUtcNow(); var left = Clamp(t.RemainingAt(now) + delta);
        return t.State == TimerState.Running
            ? t with { DeadlineUtc = now + left, Duration = Clamp(t.Duration + delta) }
            : t with { Remaining = left, Duration = Clamp(t.Duration + delta) };
    });
    public bool Remove(string id) => _items.RemoveAll(t => t.Id == id) > 0;

    /// <summary>Marks all expired running entries Done and returns each exactly once.</summary>
    public IReadOnlyList<TimerEntry> Advance()
    {
        var now = _clock.GetUtcNow(); var finished = new List<TimerEntry>();
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i] is not { State: TimerState.Running, DeadlineUtc: { } d } || d > now) continue;
            _items[i] = _items[i] with { State = TimerState.Done, Remaining = TimeSpan.Zero };
            finished.Add(_items[i]);
        }
        return finished;
    }
    public TimersSnapshot Snapshot(int completedWork) => new(1, _items.ToArray(), Math.Max(0, completedWork));
    private bool HasFocusConflict(FocusPhase phase, string? exceptId = null) =>
        phase != FocusPhase.None && _items.Any(t =>
            t.Id != exceptId && t.Phase != FocusPhase.None && t.State != TimerState.Done);

    private bool Update(string id, Func<TimerEntry, TimerEntry?> change)
    {
        int i = _items.FindIndex(t => t.Id == id);
        if (i < 0 || change(_items[i]) is not { } next) return false;
        _items[i] = next; return true;
    }
    private static TimeSpan Clamp(TimeSpan t) => t < TimerInput.Min ? TimerInput.Min : t > TimerInput.Max ? TimerInput.Max : t;
    private static string Clean(string? label)
    {
        var s = new string((label ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > MaxLabel ? s[..MaxLabel] : s;
    }
    private static bool Valid(TimerEntry t) => t is { Id.Length: > 0 } && t.Duration >= TimerInput.Min && t.Duration <= TimerInput.Max
        && (t.State != TimerState.Running || t.DeadlineUtc is not null) && t.Remaining >= TimeSpan.Zero
        && Enum.IsDefined(t.State) && Enum.IsDefined(t.Phase);
}

/// <summary>Focus/break suggestions; completed phases are never started automatically.</summary>
public sealed class FocusCycle(int work, int rest, int longRest, int every, int completedWork = 0)
{
    private readonly int _work = Math.Clamp(work, 1, 120), _rest = Math.Clamp(rest, 1, 120), _longRest = Math.Clamp(longRest, 1, 120), _every = Math.Max(1, every);
    public int CompletedWork { get; private set; } = Math.Max(0, completedWork);
    public void Completed(FocusPhase phase) { if (phase == FocusPhase.Work) CompletedWork++; }
    public (FocusPhase Phase, TimeSpan Duration) Next(FocusPhase finished) => finished == FocusPhase.Work
        ? CompletedWork > 0 && CompletedWork % _every == 0 ? (FocusPhase.LongBreak, TimeSpan.FromMinutes(_longRest)) : (FocusPhase.Break, TimeSpan.FromMinutes(_rest))
        : (FocusPhase.Work, TimeSpan.FromMinutes(_work));
}
