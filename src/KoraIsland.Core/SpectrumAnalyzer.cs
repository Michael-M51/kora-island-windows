using System;

namespace KoraIsland.Core;

/// <summary>
/// Turns windows of the PC's output (mono samples) into equalizer bars, 0–1, about 30 times a second.
/// Bars follow loudness, but only partly: a slow gain makes up most of the gap between quiet and loud playback,
/// so quiet music still moves the bars (lower and calmer), and loud music keeps its shape under a soft ceiling
/// instead of pinning every bar at the top.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int WindowSize = 2048, DefaultBands = 24;
    private const double MinHz = 45, MaxHz = 16_000;
    /// <summary>Treble lift per octave from 1 kHz. Music falls off toward the top, so flat bars would leave the right side empty.</summary>
    private const double TiltPerOctave = 3;
    /// <summary>A band this many dB below the gain's target draws nothing; the target draws full height.</summary>
    private const double Floor = -52, Target = -11;
    /// <summary>Loudness of typical loud playback (the loudest band), and of quiet playback, in dB.</summary>
    private const double Loud = -12, Quiet = -50;
    /// <summary>How much of the gap to <see cref="Loud"/> the gain makes up, and its limits in dB.</summary>
    private const double Compensation = 0.85, MaxBoost = 24, MaxCut = 24;
    /// <summary>The share of full height (and of movement) quiet playback keeps.</summary>
    private const double QuietPresence = 0.3;
    /// <summary>Anything quieter than this is silence.</summary>
    private const double Gate = -72;
    private const double GainAttack = 0.3, GainRelease = 0.015, BarAttack = 0.6, BarRelease = 0.2;
    /// <summary>Above this the bars are compressed smoothly toward the top instead of clipping.</summary>
    private const double Knee = 0.7;

    private readonly double[] _hann = new double[WindowSize], _re = new double[WindowSize], _im = new double[WindowSize];
    private readonly double[] _edges, _tilt, _levels;
    private readonly (int Low, int High)[] _bins;
    private double _loudness = Loud;

    public double[] Bands { get; private set; }

    public SpectrumAnalyzer(int sampleRate, int bands = DefaultBands)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (bands <= 0) throw new ArgumentOutOfRangeException(nameof(bands));
        for (int i = 0; i < WindowSize; i++) _hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (WindowSize - 1));
        double top = Math.Min(MaxHz, sampleRate * 0.45), binHz = (double)sampleRate / WindowSize;
        _edges = new double[bands + 1];
        for (int i = 0; i <= bands; i++) _edges[i] = MinHz * Math.Pow(top / MinHz, (double)i / bands);
        _bins = new (int, int)[bands]; _tilt = new double[bands]; _levels = new double[bands];
        for (int b = 0; b < bands; b++)
        {
            int low = (int)Math.Ceiling(_edges[b] / binHz), high = (int)Math.Floor(_edges[b + 1] / binHz);
            double center = Math.Sqrt(_edges[b] * _edges[b + 1]);
            // A low band narrower than one FFT bin takes the bin nearest its center.
            if (high < low) low = high = (int)Math.Round(center / binHz);
            _bins[b] = (Math.Clamp(low, 1, WindowSize / 2 - 1), Math.Clamp(high, 1, WindowSize / 2 - 1));
            _tilt[b] = TiltPerOctave * Math.Log2(center / 1000);
        }
        Bands = new double[bands];
    }

    public double BandLow(int band) => _edges[band];
    public double BandHigh(int band) => _edges[band + 1];
    public int BandOf(double hz) => Math.Clamp(Array.FindLastIndex(_edges, e => e <= hz), 0, Bands.Length - 1);

    /// <summary>Analyzes the latest <see cref="WindowSize"/> samples, oldest first.</summary>
    public void Update(ReadOnlySpan<float> window)
    {
        if (window.Length < WindowSize) throw new ArgumentException($"Needs {WindowSize} samples.", nameof(window));
        for (int i = 0; i < WindowSize; i++)
        {
            float sample = window[window.Length - WindowSize + i];
            _re[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) * _hann[i] : 0;
            _im[i] = 0;
        }
        Fft(_re, _im);
        double loudest = double.NegativeInfinity;
        for (int b = 0; b < _levels.Length; b++)
        {
            double power = 0;
            for (int k = _bins[b].Low; k <= _bins[b].High; k++) power = Math.Max(power, _re[k] * _re[k] + _im[k] * _im[k]);
            // A Hann-windowed sine of amplitude A peaks at A·N/4.
            _levels[b] = 20 * Math.Log10(4 * Math.Sqrt(power) / WindowSize + 1e-12) + _tilt[b];
            loudest = Math.Max(loudest, _levels[b]);
        }
        if (loudest < Gate) { Decay(); return; }
        _loudness += (loudest - _loudness) * (loudest > _loudness ? GainAttack : GainRelease);
        double gain = Math.Clamp(Compensation * (Loud - _loudness), -MaxCut, MaxBoost);
        double presence = QuietPresence + (1 - QuietPresence) * Math.Clamp((_loudness - Quiet) / (Loud - Quiet), 0, 1);
        var bands = Bands;
        for (int b = 0; b < bands.Length; b++)
        {
            double height = Shape((_levels[b] + gain - Floor) / (Target - Floor)) * presence;
            bands[b] += (height - bands[b]) * (height > bands[b] ? BarAttack : BarRelease);
        }
    }

    /// <summary>No new sound this frame: the bars fall back toward rest. The gain holds, so it is ready when sound returns.</summary>
    public void Decay()
    {
        var bands = Bands;
        for (int b = 0; b < bands.Length; b++) bands[b] -= bands[b] * BarRelease;
    }

    private static double Shape(double x) =>
        x <= 0 ? 0 : x < Knee ? x : Knee + (1 - Knee) * Math.Tanh((x - Knee) / (1 - Knee));

    /// <summary>In-place iterative radix-2 FFT. Length must be a power of two.</summary>
    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int size = 2; size <= n; size <<= 1)
        {
            double angle = -2 * Math.PI / size, wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (int start = 0; start < n; start += size)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < size / 2; k++)
                {
                    int a = start + k, b = a + size / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti; re[a] += tr; im[a] += ti;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
    }
}
