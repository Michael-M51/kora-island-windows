using System;
using System.Linq;

namespace KoraIsland.Core;

public enum Audibility { Measuring, Quiet, Detected, Loud }

/// <summary>
/// The microphone meter from the voice engine's recording pill (engine/src/overlay/recordingHud.ts), ported so
/// the island reads the same: 16 smoothed bands, an RMS level, and a hysteresis status after 12 samples.
/// </summary>
public sealed class CaptureMeter
{
    public const int BandCount = 16, MeasuringSamples = 12;
    private const double Attack = 0.45, Release = 0.15;
    private const double QuietEnter = 0.22, QuietExit = 0.26, LoudEnter = 0.82, LoudExit = 0.72;
    private int _samples;
    public double[] Bands { get; private set; } = new double[BandCount];
    public double Level { get; private set; }
    public Audibility Audibility { get; private set; } = Audibility.Measuring;
    public int LevelPercent => (int)Math.Round(Level * 100, MidpointRounding.AwayFromZero);

    public void Reset() { _samples = 0; Bands = new double[BandCount]; Level = 0; Audibility = Audibility.Measuring; }

    public void Update(double[] raw)
    {
        var bands = Enumerable.Range(0, BandCount)
            .Select(i => i < raw.Length && double.IsFinite(raw[i]) ? Math.Clamp(raw[i], 0, 1) : 0).ToArray();
        Level = Smooth(Level, Math.Sqrt(bands.Sum(b => b * b) / BandCount));
        _samples = Math.Min(MeasuringSamples, _samples + 1);
        Bands = Bands.Zip(bands, Smooth).ToArray();
        Audibility = Classify(Audibility, Level, _samples);
    }

    private static double Smooth(double previous, double target) =>
        previous + (target - previous) * (target > previous ? Attack : Release);

    private static Audibility Classify(Audibility previous, double level, int samples)
    {
        if (samples < MeasuringSamples) return Audibility.Measuring;
        return previous switch
        {
            Audibility.Quiet => level > LoudEnter ? Audibility.Loud : level < QuietExit ? Audibility.Quiet : Audibility.Detected,
            Audibility.Loud => level < QuietEnter ? Audibility.Quiet : level < LoudExit ? Audibility.Detected : Audibility.Loud,
            _ => level < QuietEnter ? Audibility.Quiet : level > LoudEnter ? Audibility.Loud : Audibility.Detected,
        };
    }
}

/// <summary>Number formats from the engine's recording pill (English locale).</summary>
public static class HudFormat
{
    /// <summary>Intl compact notation with one decimal: 950, 4.3K, 52.9K, 1.3M.</summary>
    public static string Compact(long value)
    {
        value = Math.Max(0, value);
        (double scaled, string suffix) = value switch
        {
            >= 1_000_000_000_000 => (value / 1e12, "T"),
            >= 1_000_000_000 => (value / 1e9, "B"),
            >= 1_000_000 => (value / 1e6, "M"),
            >= 1_000 => (value / 1e3, "K"),
            _ => (value, "")
        };
        return Math.Round(scaled, 1, MidpointRounding.AwayFromZero).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + suffix;
    }

    /// <summary>Whole minutes under an hour ("9m"), then hours to one decimal ("2.7h").</summary>
    public static string Saved(TimeSpan saved)
    {
        long minutes = (long)Math.Floor(Math.Max(0, saved.TotalMinutes));
        return minutes < 60 ? $"{minutes}m"
            : Math.Round(minutes / 60.0, 1, MidpointRounding.AwayFromZero).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "h";
    }

    /// <summary>m:ss, or h:mm:ss after an hour.</summary>
    public static string Elapsed(TimeSpan elapsed)
    {
        long s = Math.Max(0, (long)Math.Floor(elapsed.TotalSeconds));
        return s < 3600 ? $"{s / 60}:{s % 60:00}" : $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}";
    }
}
