using System;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

public partial class TimersPanel : UserControl
{
    private readonly AppController _app;
    private bool _showTimerList;
    public ObservableCollection<TimerRow> Rows { get; } = new();
    internal TimersPanel(AppController app)
    {
        InitializeComponent(); _app = app; DataContext = this;
        LabelBox.MaxLength = TimerBoard.MaxLabel;
        DurationBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { StartTimer(); e.Handled = true; } };
        LabelBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { StartTimer(); e.Handled = true; } };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Refresh();
    }

    public void Refresh()
    {
        var now = DateTimeOffset.UtcNow;
        var timers = _app.Timers.Items.OrderBy(t => t.DeadlineUtc ?? DateTimeOffset.MaxValue).ThenBy(t => t.CreatedUtc).ToArray();
        for (var i = 0; i < timers.Length; i++)
        {
            var timer = timers[i];
            var rowIndex = i < Rows.Count && Rows[i].Id == timer.Id ? i : Rows.ToList().FindIndex(row => row.Id == timer.Id);
            if (rowIndex >= 0)
            {
                if (rowIndex != i) Rows.Move(rowIndex, i);
                Rows[i].Update(timer, now);
            }
            else Rows.Insert(i, new TimerRow(timer, now));
        }
        while (Rows.Count > timers.Length) Rows.RemoveAt(Rows.Count - 1);
        var active = timers.FirstOrDefault(t => t.Phase != FocusPhase.None && t.State != TimerState.Done);
        var suggestion = _app.FocusSuggestion;
        bool scene = _app.ViewModel.HasLandscape;
        bool canFocus = active is not null;
        if (!canFocus) _showTimerList = false;
        bool focused = canFocus && !_showTimerList;
        TimerHeading.Text = focused ? "FOCUS TIMER" : "TIMERS";
        TimerCount.Visibility = canFocus ? Visibility.Collapsed : Visibility.Visible;
        ViewToggle.Visibility = canFocus ? Visibility.Visible : Visibility.Collapsed;
        if (canFocus) ViewToggle.Content = focused ? $"All timers  ·  {timers.Length}" : "Focus view";
        TimerComposer.Visibility = TimerRows.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        FocusBlock.Visibility = _showTimerList ? Visibility.Collapsed : Visibility.Visible;
        FocusLake.Height = focused ? 146 : 106;
        FocusSummary.Visibility = FocusProgress.Visibility = AddFocus.Visibility = RestartFocus.Visibility =
            focused ? Visibility.Visible : Visibility.Collapsed;
        if (active is not null)
        {
            var phase = active.Phase switch { FocusPhase.Work => "Focus", FocusPhase.Break => "Break", FocusPhase.LongBreak => "Long break", _ => "Focus" };
            var remaining = TimerInput.Format(active.RemainingAt(now));
            FocusTitle.Text = $"{phase} · {remaining}";
            FocusDetail.Text = $"Session {_app.Focus.CompletedWork + (active.Phase == FocusPhase.Work ? 1 : 0)} · {(active.State == TimerState.Paused ? "Paused" : "Running")}";
            FocusAction.Content = active.State == TimerState.Paused ? "Resume" : "Pause";
            FocusAction.Tag = active.Id;
            if (focused)
            {
                AddFocus.Tag = RestartFocus.Tag = active.Id;
                FocusProgress.Value = active.ProgressAt(now);
                if (!scene)
                {
                    PhaseName.Text = phase.ToUpperInvariant();
                    PhaseTime.Text = remaining;
                    PhaseStatus.Text = active.State == TimerState.Paused ? "Paused" : $"{(int)(FocusProgress.Value * 100)}% complete";
                }
                int session = active.Phase == FocusPhase.Work ? _app.Focus.CompletedWork % 4 + 1
                    : Math.Max(0, _app.Focus.CompletedWork - 1) % 4 + 1;
                CycleLabel.Text = $"SESSION {session} OF 4";
                NextPhase.Text = active.Phase != FocusPhase.Work ? $"Next · {_app.Settings.FocusWorkMinutes} min focus"
                    : session == 4 ? $"Next · {_app.Settings.FocusLongBreakMinutes} min break" : $"Next · {_app.Settings.FocusBreakMinutes} min break";
                for (int i = 0; i < PhaseMarks.Children.Count; i++)
                {
                    var mark = (Border)PhaseMarks.Children[i];
                    mark.Background = (Brush)FindResource(i < session ? "Accent" : "Stroke");
                    mark.Opacity = i == session - 1 && active.Phase == FocusPhase.Work ? 0.6 : 1;
                }
            }
            FocusStop.Visibility = Visibility.Visible;
        }
        else if (suggestion is { } next)
        {
            FocusTitle.Text = next.Phase is FocusPhase.Break or FocusPhase.LongBreak ? "Focus complete" : "Break complete";
            FocusDetail.Text = next.Phase switch
            {
                FocusPhase.Break => "Take a short break when you're ready.",
                FocusPhase.LongBreak => "Four work sessions done. Take a longer break.",
                _ => "Ready for another focus session?"
            };
            FocusAction.Content = next.Phase switch
            {
                FocusPhase.Break => $"Start break ({TimerInput.Format(next.Duration)})",
                FocusPhase.LongBreak => $"Start long break ({TimerInput.Format(next.Duration)})",
                _ => $"Start focus ({TimerInput.Format(next.Duration)})"
            };
            FocusAction.Tag = null; FocusStop.Visibility = Visibility.Visible;
        }
        else
        {
            FocusTitle.Text = "Focus";
            FocusDetail.Text = $"{_app.Settings.FocusWorkMinutes} min work · {_app.Settings.FocusBreakMinutes} min break\nLong break after 4 sessions";
            FocusAction.Content = $"Start focus ({_app.Settings.FocusWorkMinutes}:00)"; FocusAction.Tag = null;
            FocusStop.Visibility = Visibility.Collapsed;
        }
        FocusLake.Visibility = scene ? Visibility.Visible : Visibility.Collapsed;
        PlainCountdown.Visibility = focused && !scene ? Visibility.Visible : Visibility.Collapsed;
        bool stacked = scene || focused;
        PlainFocus.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
        FocusButtons.Orientation = stacked ? Orientation.Horizontal : Orientation.Vertical;
        FocusStop.Margin = stacked ? new Thickness(8,0,0,0) : new Thickness(0,3,0,0);
        Grid.SetColumn(FocusButtons, stacked ? 0 : 1);
        Grid.SetColumnSpan(FocusButtons, stacked ? 2 : 1);
        FocusButtons.HorizontalAlignment = stacked ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        if (scene && !_showTimerList && _app.State.Module == IslandModule.Timers && _app.State.Mode == IslandMode.Expanded)
        {
            if (active is not null) FocusLake.ShowTimer(_app, active, now);
            else if (suggestion is { } offered)
                FocusLake.ShowScene(_app, FocusTitle.Text, TimerInput.Format(offered.Duration), offered.Phase switch
                {
                    FocusPhase.Break => "Short break", FocusPhase.LongBreak => "Long break", _ => "Next focus session"
                }, 1);
            else FocusLake.ShowScene(_app, "Focus", $"{_app.Settings.FocusWorkMinutes} min", $"{_app.Settings.FocusBreakMinutes} min break");
        }
        TimerCount.Text = $"{timers.Length} of {TimerBoard.Capacity}";
        Footer.Visibility = !focused && timers.Any(t => t.State != TimerState.Done) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        _showTimerList = !_showTimerList;
        Refresh();
    }

    private void Start_Click(object sender, RoutedEventArgs e) => StartTimer();
    private void StartTimer()
    {
        if (TimerInput.Parse(DurationBox.Text) is not { } duration)
        { InputError.Text = "Enter minutes or a time like 90s, 1h30m or 4:30, up to 24 hours."; InputError.Visibility = Visibility.Visible; return; }
        InputError.Text = ""; InputError.Visibility = Visibility.Collapsed;
        if (_app.StartTimer(duration, LabelBox.Text) is null) InputError.Text = "Remove a timer to make room for another.";
        else { LabelBox.Clear(); Refresh(); }
        InputError.Visibility = string.IsNullOrEmpty(InputError.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string value } || !int.TryParse(value, out var minutes)) return;
        DurationBox.Text = minutes.ToString();
        InputError.Visibility = Visibility.Collapsed;
    }
    private void FocusAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            if (_app.Timers.Get(id)?.State == TimerState.Paused) _app.ResumeTimer(id); else _app.PauseTimer(id);
        }
        else
        {
            var started = _app.FocusSuggestion is not null ? _app.StartFocusBreak() : _app.StartFocus();
            if (started is null && _app.Timers.Items.Count >= TimerBoard.Capacity)
            {
                InputError.Text = "Remove a timer to make room for another.";
                InputError.Visibility = Visibility.Visible;
            }
            else
            {
                InputError.Text = "";
                InputError.Visibility = Visibility.Collapsed;
            }
        }
        Refresh();
    }
    private void FocusStop_Click(object sender, RoutedEventArgs e) { _app.StopFocus(); Refresh(); }
    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        var item = _app.Timers.Get(id);
        if (item?.State == TimerState.Done) _app.RestartTimer(id);
        else if (item?.State == TimerState.Paused) _app.ResumeTimer(id); else _app.PauseTimer(id);
        Refresh();
    }
    private void Add_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string id }) _app.AddTimer(id, TimeSpan.FromMinutes(1)); Refresh(); }
    private void Restart_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string id }) _app.RestartTimer(id); Refresh(); }
    private void Remove_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: string id }) _app.RemoveTimer(id); Refresh(); }
    private void Timer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node is not null && node is not FrameworkElement { DataContext: TimerRow }) node = VisualTreeHelper.GetParent(node);
        if (node is FrameworkElement { DataContext: TimerRow { IsDone: false } row })
        { _app.AddTimer(row.Id, TimeSpan.FromMinutes(e.Delta > 0 ? 1 : -1)); Refresh(); e.Handled = true; }
    }

    public sealed class TimerRow : INotifyPropertyChanged
    {
        public string Id { get; }
        private string _label = "", _remaining = "", _toggleLabel = "";
        private double _progress;
        private bool _isDone;
        public string Label { get => _label; private set => Set(ref _label, value); }
        public string Remaining { get => _remaining; private set => Set(ref _remaining, value); }
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public string ToggleLabel { get => _toggleLabel; private set => Set(ref _toggleLabel, value); }
        public bool IsDone { get => _isDone; private set => Set(ref _isDone, value); }
        public event PropertyChangedEventHandler? PropertyChanged;

        public TimerRow(TimerEntry entry, DateTimeOffset now) { Id = entry.Id; Update(entry, now); }
        public void Update(TimerEntry entry, DateTimeOffset now)
        {
            Label = string.IsNullOrWhiteSpace(entry.Label) ? entry.Phase == FocusPhase.None ? "Timer" : entry.Phase.ToString() : entry.Label;
            Remaining = entry.State == TimerState.Done ? "Done" : TimerInput.Format(entry.RemainingAt(now));
            Progress = entry.ProgressAt(now);
            IsDone = entry.State == TimerState.Done;
            ToggleLabel = entry.State == TimerState.Running ? "Pause" : entry.State == TimerState.Paused ? "Resume" : "Restart";
        }
        private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
        {
            if (Equals(field, value)) return;
            field = value; PropertyChanged?.Invoke(this, new(property));
        }
    }
}
