using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace KoraIsland.App.Views;

/// <summary>Grab a pixel-scrolling list or forecast with the mouse. Nested forecasts lock to the first drag direction.</summary>
internal sealed class DragScroll
{
    private readonly FrameworkElement _host;
    private readonly Func<bool> _motion;
    private ScrollViewer? _vertical, _horizontal, _active;
    private Point _start;
    private double _offset, _speed, _last;
    private bool _dragging, _coasting;
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public DragScroll(FrameworkElement host, Func<bool> motion)
    {
        _host = host;
        _motion = motion;
        host.PreviewMouseLeftButtonDown += Down;
        host.PreviewMouseMove += Move;
        host.PreviewMouseLeftButtonUp += Up;
        host.MouseLeave += (_, _) => { if (!_dragging && !_coasting) Stop(); };
        host.LostMouseCapture += (_, e) => { if (_dragging && e.OriginalSource == host) Stop(); };
        host.PreviewMouseWheel += (_, _) => Stop();
        host.PreviewKeyDown += (_, _) => Stop();
        host.IsVisibleChanged += (_, _) => Stop();
        host.Unloaded += (_, _) => Stop();
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        Stop();
        if (e.StylusDevice != null || Keyboard.Modifiers != ModifierKeys.None) return;
        ScrollViewer? vertical = null, horizontal = null;
        for (var node = e.OriginalSource as Visual; node != null && node != _host;
             node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (node is ButtonBase or TextBoxBase or Slider or ScrollBar or ComboBox or Thumb) return;
            if (node is not ScrollViewer view) continue;
            if (view.ScrollableWidth > 0) horizontal ??= view;
            if (view.ScrollableHeight > 0) vertical ??= view;
        }
        _vertical = vertical;
        _horizontal = horizontal;
        _start = e.GetPosition(_host);
        _last = Now;
    }

    private bool Horizontal => _active == _horizontal;
    private double Limit => Horizontal ? _active!.ScrollableWidth : _active!.ScrollableHeight;

    private void Move(object sender, MouseEventArgs e)
    {
        if (_coasting || (_vertical == null && _horizontal == null)) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Stop(); return; }
        var point = e.GetPosition(_host);
        var delta = _start - point;
        if (_active == null)
        {
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _active = Math.Abs(delta.X) > Math.Abs(delta.Y) ? _horizontal : _vertical;
            if (_active == null || !_host.CaptureMouse()) { Stop(); return; }
            _dragging = true;
            _offset = Horizontal ? _active.HorizontalOffset : _active.VerticalOffset;
            _host.SetCurrentValue(FrameworkElement.CursorProperty, Cursors.ScrollAll);
        }
        double now = Now;
        double distance = Horizontal ? delta.X : delta.Y;
        double dt = Math.Clamp(now - _last, .004, .08);
        double velocity = Math.Clamp(distance / dt, -2400, 2400);
        _speed += (velocity - _speed) * (1 - Math.Exp(-dt * 55));
        if (!Scroll(distance)) _speed = 0;
        _start = point;
        _last = now;
        e.Handled = true;
    }

    private bool Scroll(double distance)
    {
        _offset = Math.Clamp(_offset + distance, 0, Limit);
        if (Horizontal) _active!.ScrollToHorizontalOffset(_offset);
        else _active!.ScrollToVerticalOffset(_offset);
        return _offset > 0 && _offset < Limit;
    }

    private void Up(object sender, MouseButtonEventArgs e)
    {
        if (_active == null) { Stop(); return; }
        e.Handled = true;
        double now = Now;
        _speed *= Math.Exp(-Math.Max(0, now - _last - .025) * 32);
        _last = now;
        _coasting = _motion() && Math.Abs(_speed) > 35;
        if (_coasting) CompositionTarget.Rendering += Frame;
        Release();
        if (!_coasting) Stop();
    }

    private void Frame(object? sender, EventArgs e)
    {
        if (!_coasting) return;
        double now = Now;
        double dt = now - _last;
        _last = now;
        double step = Coast(ref _speed, dt);
        if (!_motion() || !_active!.IsVisible || !Scroll(step) || Math.Abs(_speed) < 10) Stop();
    }

    // Integrate exponential friction over elapsed time so a flick travels the same distance at any refresh rate.
    internal static double Coast(ref double velocity, double seconds)
    {
        double previous = velocity;
        velocity *= Math.Exp(-8 * seconds);
        return (previous - velocity) / 8;
    }

    private void Release()
    {
        if (!_dragging) return;
        _dragging = false;
        _host.ClearValue(FrameworkElement.CursorProperty);
        if (_host.IsMouseCaptured) _host.ReleaseMouseCapture();
    }

    private void Stop()
    {
        if (_coasting) CompositionTarget.Rendering -= Frame;
        _coasting = false;
        Release();
        _vertical = _horizontal = _active = null;
        _speed = 0;
    }
}
