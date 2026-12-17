using System;
using System.Collections.Generic;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Loads and saves the compact timer snapshot; timer deadlines remain UTC values in the core board.</summary>
internal sealed class TimerService(string path, TimeProvider? clock = null)
{
    private readonly AtomicJsonStore<TimersSnapshot> _store = new(path);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public TimerBoard Board { get; private set; } = new(clock);
    public FocusCycle Focus { get; private set; } = new(25, 5, 15, 4);
    public bool Recovered { get; private set; }
    public bool IsReadOnly => _store.IsReadOnly;

    /// <summary>Restores saved timers and returns timers that elapsed while the app was closed.</summary>
    public IReadOnlyList<TimerEntry> Load(int workMinutes, int breakMinutes, int longBreakMinutes)
    {
        var loaded = _store.Load(() => TimersSnapshot.Empty); Recovered = loaded.Recovered;
        var snapshot = loaded.Value.Version == 1 ? loaded.Value : TimersSnapshot.Empty;
        Board = new TimerBoard(_clock, snapshot.Timers);
        Focus = new FocusCycle(workMinutes, breakMinutes, longBreakMinutes, 4, snapshot.CompletedWork);
        return Board.Advance();
    }
    public void ConfigureFocus(int workMinutes, int breakMinutes, int longBreakMinutes) =>
        Focus = new FocusCycle(workMinutes, breakMinutes, longBreakMinutes, 4, Focus.CompletedWork);
    public TimersSnapshot Snapshot() => Board.Snapshot(Focus.CompletedWork);
    public void Save() => Save(Snapshot());
    public void Save(TimersSnapshot snapshot) => _store.Save(snapshot);
}
