using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace KoraIsland.App.Views;

/// <summary>
/// The time with seconds at the center of the hovered or opened island's header. A new second settles in softly,
/// a new minute rolls over like a drum, and a new hour also glows once in the accent.
/// Ticks on each second boundary, and only while visible.
/// </summary>
internal sealed class IslandClock : StackPanel
{
    private const double Size = 12.5;
    private readonly DispatcherTimer _tick;
    private readonly Drum _hours, _minutes, _seconds, _meridiem;
    private bool _use24Hour, _animate = true;

    public IslandClock()
    {
        Orientation = Orientation.Horizontal;
        _hours = new Drum("Text", Size, FontWeights.SemiBold);
        _minutes = new Drum("Text", Size, FontWeights.SemiBold);
        _seconds = new Drum("Muted", Size, FontWeights.Normal);
        _meridiem = new Drum("Muted", 9, FontWeights.SemiBold) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0.5) };
        foreach (var part in new UIElement[] { _hours, Colon("Text"), _minutes, Colon("Muted"), _seconds, _meridiem }) Children.Add(part);
        _tick = new DispatcherTimer(DispatcherPriority.Render, Dispatcher);
        _tick.Tick += (_, _) => Show(_animate);
        IsVisibleChanged += (_, _) => { if (IsVisible) Show(false); else _tick.Stop(); };
    }

    /// <summary>Called whenever the island re-lays out; only a format change redraws.</summary>
    public void Configure(bool use24Hour, bool animate)
    {
        _animate = animate;
        if (use24Hour == _use24Hour) return;
        _use24Hour = use24Hour;
        if (IsVisible) Show(false);
    }

    private void Show(bool animate)
    {
        var now = DateTime.Now;
        string hours = now.ToString(_use24Hour ? "HH" : "%h", CultureInfo.InvariantCulture);
        string minutes = now.ToString("mm", CultureInfo.InvariantCulture), seconds = now.ToString("ss", CultureInfo.InvariantCulture);
        string meridiem = _use24Hour ? "" : now.Hour < 12 ? "AM" : "PM";
        _meridiem.Visibility = _use24Hour ? Visibility.Collapsed : Visibility.Visible;
        bool newHour = hours != _hours.Text || meridiem != _meridiem.Text;
        bool newMinute = newHour || minutes != _minutes.Text;
        if (!animate) { _hours.Snap(hours); _minutes.Snap(minutes); _seconds.Snap(seconds); _meridiem.Snap(meridiem); }
        else if (newMinute)
        {
            // The minute turns the whole drum, seconds included; the hour turns slower and lights up.
            if (newHour) { _hours.Roll(hours, 900); _meridiem.Roll(meridiem, 900); Glow(); }
            _minutes.Roll(minutes, 720); _seconds.Roll(seconds, 720);
        }
        else _seconds.Settle(seconds);
        // Re-aimed every tick so it never drifts; an early tick just lands again a few milliseconds later.
        _tick.Interval = TimeSpan.FromMilliseconds(1005 - now.Millisecond);
        _tick.Start();
    }

    private void Glow()
    {
        var glow = new DropShadowEffect { Color = Services.ThemeManager.AccentColor, ShadowDepth = 0, BlurRadius = 14, Opacity = 0 };
        var pulse = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1800) };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)), new SineEase { EasingMode = EasingMode.EaseOut }));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1800)), new SineEase { EasingMode = EasingMode.EaseInOut }));
        pulse.Completed += (_, _) => { if (Effect == glow) Effect = null; };
        Effect = glow;
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, pulse);
    }

    private static TextBlock Face(string brush, double size, FontWeight weight)
    {
        var face = new TextBlock { FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = size, FontWeight = weight };
        face.SetResourceReference(TextBlock.ForegroundProperty, brush);
        Typography.SetNumeralAlignment(face, FontNumeralAlignment.Tabular);
        return face;
    }

    private static TextBlock Colon(string brush)
    {
        var colon = Face(brush, Size, FontWeights.Normal);
        colon.Text = ":"; colon.Opacity = 0.55; colon.Margin = new Thickness(0.5, 0, 0.5, 1.5); colon.VerticalAlignment = VerticalAlignment.Center;
        return colon;
    }

    /// <summary>One group of digits in a clipped slot: the old value rolls up and out as the new one rolls in from below.</summary>
    internal sealed class Drum : Grid
    {
        private readonly TextBlock _current, _leaving;

        public Drum(string brush, double size, FontWeight weight)
        {
            ClipToBounds = true; VerticalAlignment = VerticalAlignment.Center;
            _current = Face(brush, size, weight); _leaving = Face(brush, size, weight);
            _current.RenderTransform = new TranslateTransform(); _leaving.RenderTransform = new TranslateTransform();
            _leaving.Opacity = 0;
            Children.Add(_leaving); Children.Add(_current);
        }

        public string Text => _current.Text;

        public void Snap(string text)
        {
            Stop(_current); Stop(_leaving);
            _current.Text = text; _leaving.Text = "";
        }

        /// <summary>The seconds: fades in where it stands, nothing leaves.</summary>
        public void Settle(string text)
        {
            if (text == _current.Text) return;
            _current.Text = text;
            // Opacity only: any slide leaves the digits below the hours and minutes, and between pixels, for part of every second.
            _current.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
            _current.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(340)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }

        public void Roll(string text, int milliseconds)
        {
            if (text == _current.Text) return;
            _leaving.Text = _current.Text; _current.Text = text;
            double height = Math.Max(ActualHeight, 12);
            var time = TimeSpan.FromMilliseconds(milliseconds);
            var ease = new ExponentialEase { Exponent = 4, EasingMode = EasingMode.EaseOut };
            // The old value clears the slot faster than the new one arrives, so the two never read as a smear.
            Move(_leaving, 0, -height, 1, 0, time * 0.6, ease, () => _leaving.Text = "");
            Move(_current, height, 0, 0, 1, time, ease);
        }

        private static void Move(TextBlock face, double fromY, double toY, double fromOpacity, double toOpacity, TimeSpan time, IEasingFunction ease, Action? done = null)
        {
            // FillBehavior.Stop hands back to the resting values: in place and opaque, or (leaving) invisible.
            var fade = new DoubleAnimation(fromOpacity, toOpacity, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            if (done is not null) fade.Completed += (_, _) => done();
            face.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, toY, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            face.BeginAnimation(OpacityProperty, fade);
        }

        private static void Stop(TextBlock face)
        {
            face.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
            face.BeginAnimation(OpacityProperty, null);
        }
    }
}
