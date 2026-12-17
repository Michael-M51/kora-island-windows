using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App;

internal sealed partial class AppController
{
    private TimerService? _timerService;
    private DispatcherTimer? _timerWake;
    private SoundPlayer? _timerChime;
    private (FocusPhase Phase, TimeSpan Duration)? _focusSuggestion;
    private readonly object _timerSaveLock = new();
    private Task _timerSaveTask = Task.CompletedTask;

    public TimerBoard Timers => _timerService?.Board ?? EmptyTimerBoard;
    private static readonly TimerBoard EmptyTimerBoard = new();
    public FocusCycle Focus => _timerService?.Focus ?? new(25, 5, 15, 4);
    public TimerEntry? ActiveFocus => Timers.Items.FirstOrDefault(t => t.Phase != FocusPhase.None && t.State != TimerState.Done);
    public TimerEntry? CountdownTimer => Settings.TimersEnabled ? Timers.Countdown : null;
    public bool ShowCountdown => CountdownTimer is { } timer && (timer.State == TimerState.Running
        || State.Mode != IslandMode.Hidden && !(State.Mode == IslandMode.Peek && (State.Suppressed || State.Minimized)));
    public string TimerTitle => CountdownTimer is { } nearest
        ? (nearest.Phase == FocusPhase.Work ? "Focus" : string.IsNullOrWhiteSpace(nearest.Label) ? "Timer" : nearest.Label)
        : "";
    public (FocusPhase Phase, TimeSpan Duration)? FocusSuggestion => _focusSuggestion;
    public bool TimerPulseRequired => Settings.TimersEnabled && Timers.HasRunning
        && (State.Mode == IslandMode.Preview || State.Mode == IslandMode.Expanded && State.Module == IslandModule.Timers);

    public void InitializeTimers()
    {
        _timerService = new TimerService(System.IO.Path.Combine(AppLog.DataDirectory, "timers.json"));
        var expired = _timerService.Load(Settings.FocusWorkMinutes, Settings.FocusBreakMinutes, Settings.FocusLongBreakMinutes);
        _timerWake = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _timerWake.Tick += TimerWake_Tick;
        if (_timerService.Recovered) AppLog.Write("Timers.Recovered");
        if (Settings.TimersEnabled && expired.Count > 0)
        {
            foreach (var timer in expired) CompleteFocus(timer);
            string names = string.Join(", ", expired.Select(t => string.IsNullOrWhiteSpace(t.Label) ? "Timer" : t.Label));
            Alerts.Push("timer-closed", "Finished while Kora was closed", names, "◷", 85, TimeSpan.FromSeconds(8), IslandModule.Timers);
            ChimeForCompletions(expired);
            if (State.Suppressed) NotifyTimer("Timer finished while Kora was closed", names);
            SaveTimers();
        }
        ScheduleTimerWakeup();
    }

    public void ApplyTimerSettings(AppSettings old)
    {
        if (_timerService is null) return;
        _timerService.ConfigureFocus(Settings.FocusWorkMinutes, Settings.FocusBreakMinutes, Settings.FocusLongBreakMinutes);
        if (!Settings.TimersEnabled)
        {
            foreach (var timer in Timers.Items.ToArray()) Timers.Remove(timer.Id);
            _focusSuggestion = null;
        }
        ScheduleTimerWakeup(); SaveTimers(); Refresh();
    }

    public void ResumeTimersAfterSleep()
    {
        if (_timerService is null || !Settings.TimersEnabled) return;
        HandleTimerDeadlines(); ScheduleTimerWakeup();
    }

    public void DisposeTimers()
    {
        _timerWake?.Stop();
        _timerChime?.Stream?.Dispose();
        _timerChime?.Dispose();
    }

    internal void PlayTimerChime()
    {
        try
        {
            _timerChime ??= new SoundPlayer(typeof(AppController).Assembly.GetManifestResourceStream("TimerChime.wav")
                ?? throw new FileNotFoundException("Missing timer chime."));
            _timerChime.Play();
        }
        catch (Exception error)
        {
            AppLog.Write("Timers.Chime", error);
            SystemSounds.Asterisk.Play();
        }
    }

    private void ChimeForCompletions(IReadOnlyList<TimerEntry> expired)
    {
        // One chime for simultaneous deadlines. Stay quiet for old timers after sleep or restart.
        if (!Settings.TimerSound || expired.Count == 0) return;
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-1);
        if (expired.Any(timer => timer.DeadlineUtc >= cutoff)) PlayTimerChime();
    }

    public Task FlushTimersAsync()
    {
        SaveTimers(); lock (_timerSaveLock) return _timerSaveTask;
    }

    public TimerEntry? StartTimer(TimeSpan duration, string? label = null)
    {
        if (!Settings.TimersEnabled || _timerService is null) return null;
        var timer = Timers.Start(duration, label);
        if (timer is not null)
        {
            Settings = Settings with { LastTimerSeconds = (int)Math.Clamp(Math.Ceiling(duration.TotalSeconds), 1, 86400) };
            ScheduleTimerWakeup(); SaveTimers(); _ = PersistAsync(); Refresh();
        }
        return timer;
    }
    public bool PauseTimer(string id) => ChangeTimer(() => Timers.Pause(id));
    public bool ResumeTimer(string id) => ChangeTimer(() => Timers.Resume(id));
    public bool AddTimer(string id, TimeSpan amount) => ChangeTimer(() => Timers.Add(id, amount));
    public bool RestartTimer(string id) => ChangeTimer(() => Timers.Restart(id));
    public bool RemoveTimer(string id) => ChangeTimer(() =>
    {
        if (Timers.Get(id) is not { } timer || !Timers.Remove(id)) return false;
        if (timer.Phase != FocusPhase.None) _focusSuggestion = null;
        return true;
    });

    public TimerEntry? StartFocus()
    {
        if (!Settings.TimersEnabled || _timerService is null) return null;
        return StartFocusPhase(_timerService.Focus.Next(FocusPhase.None));
    }
    public TimerEntry? StartFocusBreak()
    {
        if (!Settings.TimersEnabled || _timerService is null || _focusSuggestion is not { } next) return null;
        return StartFocusPhase(next);
    }
    public void StopFocus()
    {
        foreach (var timer in Timers.Items.Where(t => t.Phase != FocusPhase.None).ToArray()) Timers.Remove(timer.Id);
        _focusSuggestion = null; ScheduleTimerWakeup(); SaveTimers(); Refresh();
    }

    private TimerEntry? StartFocusPhase((FocusPhase Phase, TimeSpan Duration) next)
    {
        var label = next.Phase switch { FocusPhase.Work => "Focus", FocusPhase.Break => "Break", FocusPhase.LongBreak => "Long break", _ => "Focus" };
        foreach (var finished in Timers.Items.Where(t => t.Phase != FocusPhase.None && t.State == TimerState.Done).ToArray()) Timers.Remove(finished.Id);
        var timer = Timers.Start(next.Duration, label, next.Phase);
        if (timer is not null) { _focusSuggestion = null; ScheduleTimerWakeup(); SaveTimers(); Refresh(); }
        return timer;
    }
    private bool ChangeTimer(Func<bool> change)
    {
        if (_timerService is null || !Settings.TimersEnabled || !change()) return false;
        ScheduleTimerWakeup(); SaveTimers(); Refresh(); return true;
    }
    private void TimerWake_Tick(object? sender, EventArgs e) => HandleTimerDeadlines();
    private void HandleTimerDeadlines()
    {
        if (_timerService is null || !Settings.TimersEnabled) return;
        var expired = Timers.Advance();
        foreach (var timer in expired)
        {
            CompleteFocus(timer);
            var label = string.IsNullOrWhiteSpace(timer.Label) ? "Timer" : timer.Label;
            Alerts.Push("timer-" + timer.Id, $"{label} is done", "", "◷", 85, TimeSpan.FromSeconds(8), IslandModule.Timers);
            if (State.Suppressed) NotifyTimer("Timer finished", label);
        }
        if (expired.Count > 0) { ChimeForCompletions(expired); SaveTimers(); Refresh(); }
        ScheduleTimerWakeup();
    }
    private void CompleteFocus(TimerEntry timer)
    {
        if (timer.Phase == FocusPhase.None || _timerService is null) return;
        _timerService.Focus.Completed(timer.Phase);
        _focusSuggestion = _timerService.Focus.Next(timer.Phase);
    }
    private void ScheduleTimerWakeup()
    {
        if (_timerWake is null) return;
        _timerWake.Stop();
        if (!Settings.TimersEnabled || _timerService is null || Timers.NextDeadline is not { } deadline) return;
        var delay = deadline - DateTimeOffset.UtcNow;
        _timerWake.Interval = delay <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : delay;
        _timerWake.Start();
    }
    private void SaveTimers()
    {
        if (_timerService is null) return;
        var service = _timerService; var snapshot = service.Snapshot();
        lock (_timerSaveLock)
        {
            var prior = _timerSaveTask;
            _timerSaveTask = Task.Run(async () =>
            {
                await prior.ConfigureAwait(false);
                try { await Task.Run(() => service.Save(snapshot)).ConfigureAwait(false); }
                catch (Exception e) { AppLog.Write("Timers.Save", e); }
            });
        }
    }
}
