using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KoraIsland.App.Views;

/// <summary>
/// Lights the island's outline like a keyboard's RGB modes. Breathing, Chroma and Wave are WPF animations capped at
/// <see cref="FrameRate"/>; Music samples the output level. Nothing runs while the effect is off.
/// </summary>
internal sealed class RimEffect
{
    private const int FrameRate = 30;
    private const double Dim = 0.12;
    private readonly Border _rim;
    private readonly Func<double> _level;
    private readonly DispatcherTimer _sampler;
    private Action _halt = () => { };
    private string _running = "None";
    private bool _light;
    private double _pulse;

    public RimEffect(Border rim, Func<double> level)
    {
        _rim = rim; _level = level;
        _sampler = new DispatcherTimer(DispatcherPriority.Render, rim.Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _sampler.Tick += (_, _) => Sample();
    }

    /// <summary>Runs <paramref name="effect"/> ("None" stops it). Calling again with the same effect keeps its phase.</summary>
    public void Show(string effect, bool light)
    {
        if (effect == _running && light == _light) return;
        _halt(); _halt = () => { };
        _rim.Opacity = 1; _rim.ClearValue(Border.BorderBrushProperty); _rim.Visibility = Visibility.Collapsed;
        _running = effect; _light = light;
        switch (effect)
        {
            case "Breathing":
                _rim.SetResourceReference(Border.BorderBrushProperty, "Glow");
                _rim.BeginAnimation(UIElement.OpacityProperty, Capped(new DoubleAnimation(Dim, 1, TimeSpan.FromSeconds(2.2))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }));
                _halt = () => _rim.BeginAnimation(UIElement.OpacityProperty, null);
                break;
            case "Chroma":
                var colors = Spectrum(light);
                var brush = new SolidColorBrush(colors[0]);
                var cycle = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(9), RepeatBehavior = RepeatBehavior.Forever };
                for (int i = 0; i <= colors.Length; i++)
                    cycle.KeyFrames.Add(new LinearColorKeyFrame(colors[i % colors.Length], KeyTime.FromPercent((double)i / colors.Length)));
                brush.BeginAnimation(SolidColorBrush.ColorProperty, Capped(cycle));
                _rim.BorderBrush = brush;
                _halt = () => brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                break;
            case "Wave":
                // The whole spectrum around the rim, turning; Repeat keeps the seam invisible at every angle.
                var hues = Spectrum(light);
                var turn = new RotateTransform(0, 0.5, 0.5);
                var stops = new GradientStopCollection(hues.Append(hues[0]).Select((c, i) => new GradientStop(c, (double)i / hues.Length)));
                _rim.BorderBrush = new LinearGradientBrush(stops, 0) { SpreadMethod = GradientSpreadMethod.Repeat, RelativeTransform = turn };
                turn.BeginAnimation(RotateTransform.AngleProperty, Capped(new DoubleAnimation(0, 360, TimeSpan.FromSeconds(6)) { RepeatBehavior = RepeatBehavior.Forever }));
                _halt = () => turn.BeginAnimation(RotateTransform.AngleProperty, null);
                break;
            case "Music":
                _rim.SetResourceReference(Border.BorderBrushProperty, "Glow");
                _rim.Opacity = Dim; _pulse = 0; _sampler.Start();
                _halt = _sampler.Stop;
                break;
            default:
                return;
        }
        _rim.Visibility = Visibility.Visible;
    }

    private void Sample()
    {
        double peak = _level();
        double level = double.IsFinite(peak) ? Math.Sqrt(Math.Clamp(peak, 0, 1)) : 0;
        // Flash up with each beat, then fade back gently.
        _pulse = Math.Max(level, _pulse * 0.82);
        _rim.Opacity = Dim + (1 - Dim) * _pulse;
    }

    /// <summary>Six hues around the wheel at a fixed saturation, so straight RGB blends between them stay on the wheel.</summary>
    internal static Color[] Spectrum(bool light)
    {
        // Pastel on the dark surfaces, deeper on Stone so it still shows against the light background.
        byte hi = light ? (byte)0xBF : (byte)0xFF, lo = light ? (byte)0x39 : (byte)0x8C;
        return new[]
        {
            Color.FromRgb(hi, lo, lo), Color.FromRgb(hi, hi, lo), Color.FromRgb(lo, hi, lo),
            Color.FromRgb(lo, hi, hi), Color.FromRgb(lo, lo, hi), Color.FromRgb(hi, lo, hi)
        };
    }

    internal static T Capped<T>(T timeline) where T : Timeline { Timeline.SetDesiredFrameRate(timeline, FrameRate); return timeline; }
}
