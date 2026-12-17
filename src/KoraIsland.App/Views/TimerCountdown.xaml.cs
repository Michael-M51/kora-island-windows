using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

internal partial class TimerCountdown : Button
{
    private readonly DispatcherTimer _tick;
    private readonly double _circumference;
    private TimerEntry? _timer;
    private bool _animate;

    public TimerCountdown()
    {
        InitializeComponent();
        // WPF measures dashes in stroke widths. One dash wraps the ring, starting at twelve.
        _circumference = Math.PI * (16 - Ring.StrokeThickness) / Ring.StrokeThickness;
        Ring.StrokeDashArray = new DoubleCollection { _circumference, _circumference };
        _tick = new DispatcherTimer(DispatcherPriority.Render, Dispatcher);
        _tick.Tick += (_, _) => Draw(_animate);
        IsVisibleChanged += (_, _) => { if (IsVisible) Draw(false); else _tick.Stop(); };
    }

    internal void Configure(TimerEntry? timer, bool animate)
    {
        if (_timer == timer && _animate == animate) return;
        _timer = timer;
        _animate = animate;
        _tick.Stop();
        if (timer is null) { Visibility = Visibility.Collapsed; return; }
        PauseMark.Visibility = timer.State == TimerState.Paused ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = string.IsNullOrWhiteSpace(timer.Label) ? "Open timers" : $"{timer.Label} · Open timers";
        if (Visibility == Visibility.Visible) Draw(false);
        else Visibility = Visibility.Visible;
    }

    private void Draw(bool animate)
    {
        _tick.Stop();
        if (_timer is not { } timer) return;
        var now = DateTimeOffset.UtcNow;
        var left = timer.RemainingAt(now);
        string time = TimerInput.Format(left).PadLeft(5, '0');
        AutomationProperties.SetName(this, $"{(string.IsNullOrWhiteSpace(timer.Label) ? "Timer" : timer.Label)}, {time} " +
            (timer.State == TimerState.Paused ? "paused" : "remaining"));

        // Keep each unchanged digit still, including the colon, as seconds roll over.
        if (Digits.Children.Count != time.Length)
        {
            Digits.Children.Clear();
            foreach (char c in time)
                Digits.Children.Add(new IslandClock.Drum(c == ':' ? "Muted" : "Text", 14, FontWeights.SemiBold));
            animate = false;
        }
        for (int i = 0; i < time.Length; i++)
        {
            var digit = (IslandClock.Drum)Digits.Children[i];
            if (animate) digit.Roll(time[i].ToString(), 310);
            else digit.Snap(time[i].ToString());
        }
        Tween.To(Ring, Shape.StrokeDashOffsetProperty, _circumference * timer.ProgressAt(now), animate ? 380 : 0);
        bool beat = animate && left.TotalSeconds is > 0 and <= 3;
        foreach (var axis in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            Tween.To(Digits.RenderTransform, axis, 1, beat ? 340 : 0, from: beat ? 1.1 : 1);

        if (!IsVisible || timer.State != TimerState.Running || left <= TimeSpan.Zero) return;
        // Align each tick to this deadline, independent of the island's slower idle refresh.
        long untilChange = (left.Ticks - 1) % TimeSpan.TicksPerSecond + 1;
        _tick.Interval = TimeSpan.FromTicks(untilChange) + TimeSpan.FromMilliseconds(5);
        _tick.Start();
    }
}
