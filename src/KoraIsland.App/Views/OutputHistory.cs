using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KoraIsland.App.Views;

/// <summary>A short history of actual Windows output peaks. Samples come from the existing island meter.</summary>
internal sealed class OutputHistory : Control
{
    private readonly double[] _levels = new double[19];
    private int _next, _lastSignal;

    internal void Sample(double peak)
    {
        if (!double.IsFinite(peak)) peak = 0;
        peak = Math.Clamp(peak, 0, 1);
        if (peak > 0.001) _lastSignal = _levels.Length;
        else if (_lastSignal == 0) return;
        else _lastSignal--;
        _levels[_next] = Math.Sqrt(peak);
        _next = (_next + 1) % _levels.Length;
        InvalidateVisual();
    }

    internal void Clear()
    {
        if (_lastSignal == 0) return;
        Array.Clear(_levels);
        _lastSignal = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double step = ActualWidth / _levels.Length;
        for (int i = 0; i < _levels.Length; i++)
        {
            double height = Math.Max(2, _levels[(_next + i) % _levels.Length] * ActualHeight);
            dc.DrawRoundedRectangle(Foreground, null,
                new Rect(i * step, (ActualHeight - height) / 2, 2.2, height), 1.1, 1.1);
        }
    }
}
