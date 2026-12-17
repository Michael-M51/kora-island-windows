using System;
using System.Collections.Generic;

namespace KoraIsland.Core;

/// <summary>Recent copied text, newest first. In memory only; never persisted or logged.</summary>
public sealed class ClipboardHistory
{
    public const int Capacity = 25;
    public const int MaxLength = 100_000;
    private readonly List<string> _items = new();
    public IReadOnlyList<string> Items => _items;
    public bool Add(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) return false;
        _items.Remove(text);
        _items.Insert(0, text);
        if (_items.Count > Capacity) _items.RemoveAt(_items.Count - 1);
        return true;
    }
    public void Remove(string text) => _items.Remove(text);
    public void Clear() => _items.Clear();
}

/// <summary>Turns a real output peak (0–1) into compact bar heights. Phase only varies bar shape, never loudness.</summary>
public static class AudioLevels
{
    public const double MinBar = 0.18;
    private static readonly double[] Rates = { 7.1, 9.7, 8.3, 11.3 };
    public static double[] Bars(double peak, double phaseSeconds)
    {
        var bars = new double[Rates.Length];
        double level = double.IsFinite(peak) ? Math.Sqrt(Math.Clamp(peak, 0, 1)) : 0;
        if (!double.IsFinite(phaseSeconds)) phaseSeconds = 0;
        for (int i = 0; i < bars.Length; i++)
            bars[i] = MinBar + (1 - MinBar) * level * (0.55 + 0.45 * Math.Abs(Math.Sin(phaseSeconds * Rates[i] + i * 1.3)));
        return bars;
    }
}
