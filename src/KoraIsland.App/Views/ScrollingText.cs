using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KoraIsland.App.Views;

internal sealed class ScrollingText : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(ScrollingText),
        new PropertyMetadata("", TextChanged));
    public static readonly DependencyProperty IsScrollingEnabledProperty = DependencyProperty.Register(nameof(IsScrollingEnabled), typeof(bool), typeof(ScrollingText),
        new PropertyMetadata(true, (d, _) => ((ScrollingText)d).UpdateScrolling()));

    private const double PixelsPerSecond = 24, PauseSeconds = 2;
    private readonly TextBlock _still, _moving;
    private readonly Canvas _canvas;
    private readonly Grid _viewport;
    private readonly TranslateTransform _offset = new();

    public ScrollingText()
    {
        Focusable = false;
        FontFamily = new FontFamily("Segoe UI");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Center;
        // Inherit the owning control's typography rather than the app's implicit TextBlock style.
        _still = new TextBlock { Style = null, TextTrimming = TextTrimming.CharacterEllipsis };
        _moving = new TextBlock { Style = null, RenderTransform = _offset };
        _canvas = new Canvas { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _canvas.Children.Add(_moving);
        _viewport = new Grid { ClipToBounds = true };
        _viewport.Children.Add(_still);
        _viewport.Children.Add(_canvas);
        Content = _viewport;
        _viewport.SizeChanged += (_, _) => UpdateScrolling();
        _moving.SizeChanged += (_, _) => UpdateScrolling();
        Loaded += (_, _) => UpdateScrolling();
        Unloaded += (_, _) => StopScrolling();
        IsVisibleChanged += (_, _) => UpdateScrolling();
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool IsScrollingEnabled { get => (bool)GetValue(IsScrollingEnabledProperty); set => SetValue(IsScrollingEnabledProperty, value); }

    private static void TextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (ScrollingText)d;
        control._still.Text = control._moving.Text = (string)e.NewValue;
        AutomationProperties.SetName(control, control.Text);
        control.UpdateScrolling();
    }

    private void UpdateScrolling()
    {
        StopScrolling();
        if (!IsLoaded || !IsVisible || !IsScrollingEnabled || _viewport.ActualWidth <= 0) return;
        _moving.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double overflow = _moving.DesiredSize.Width - _viewport.ActualWidth;
        if (overflow <= 0.5) return;

        // The hidden trimmed copy supplies the line's height without letting the full title widen the column.
        _still.Visibility = Visibility.Hidden;
        _canvas.Visibility = Visibility.Visible;
        double end = PauseSeconds + overflow / PixelsPerSecond;
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(end + PauseSeconds), RepeatBehavior = RepeatBehavior.Forever
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(PauseSeconds))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(end))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(end + PauseSeconds))));
        _offset.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopScrolling()
    {
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _offset.X = 0;
        _canvas.Visibility = Visibility.Collapsed;
        _still.Visibility = Visibility.Visible;
    }
}
