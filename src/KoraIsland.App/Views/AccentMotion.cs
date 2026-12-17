using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KoraIsland.App.Views;

/// <summary>
/// The accent as one live brush, so everything painted with it moves together: a breath, a heartbeat, a glint,
/// an aurora, a color cycle or a rainbow wave like a keyboard's RGB. Capped at <see cref="RimEffect"/>'s frame
/// rate, and paused while nothing shows it. <see cref="Static"/> is a plain frozen brush with nothing running.
/// </summary>
internal sealed class AccentMotion
{
    private readonly List<(Animatable Target, DependencyProperty Property, AnimationClock Clock)> _clocks = new();

    private AccentMotion(Brush brush, Color color) { Brush = brush; Color = color; }

    /// <summary>What Accent resources point at.</summary>
    public Brush Brush { get; }
    /// <summary>One color standing for the brush, for things that need a single color, such as a drop shadow.</summary>
    public Color Color { get; }

    /// <param name="animation">One of <see cref="Core.AppSettings.AccentAnimations"/>; anything else is static.</param>
    /// <param name="background">The island's color, which a breath fades toward.</param>
    /// <param name="light">A light surface, which wants the deeper spectrum.</param>
    /// <param name="speed">A multiple of normal speed.</param>
    /// <param name="intensity">0 to 1: depth of a breath, brightness of a glint, spread of an aurora, number of rainbow bands.</param>
    public static AccentMotion Create(string animation, Color accent, Color background, bool light, double speed, double intensity)
    {
        speed = double.IsFinite(speed) && speed > 0 ? speed : 1;
        intensity = double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 1) : 0.6;
        TimeSpan Seconds(double normal) => TimeSpan.FromSeconds(normal / speed);
        // An opaque stand-in for the background, so a breath dims instead of turning see-through.
        var dimTo = Color.FromRgb(background.R, background.G, background.B);
        switch (animation)
        {
            case "Breathing":
            {
                var brush = new SolidColorBrush(accent);
                var motion = new AccentMotion(brush, accent);
                motion.Run(brush, SolidColorBrush.ColorProperty, new ColorAnimation(accent, Mix(accent, dimTo, 0.2 + 0.6 * intensity), Seconds(2.4))
                    { AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
                return motion;
            }
            case "Heartbeat":
            {
                // Two quick beats, then a rest only a little dimmer than the accent, which shows most of the time.
                var rest = Mix(accent, dimTo, 0.1 + 0.35 * intensity);
                var brush = new SolidColorBrush(rest);
                var beat = new ColorAnimationUsingKeyFrames { Duration = Seconds(1.8) };
                foreach (var (at, color) in new[] { (0.0, rest), (0.07, accent), (0.2, Mix(accent, rest, 0.6)), (0.3, accent), (0.55, rest), (1.0, rest) })
                    beat.KeyFrames.Add(new EasingColorKeyFrame(color, KeyTime.FromPercent(at), new SineEase { EasingMode = EasingMode.EaseInOut }));
                var motion = new AccentMotion(brush, accent);
                motion.Run(brush, SolidColorBrush.ColorProperty, beat);
                return motion;
            }
            case "Shimmer":
            {
                // A band of light crosses, then the color rests before the next glint.
                var glint = Mix(accent, Colors.White, 0.25 + 0.6 * intensity);
                var slide = new TranslateTransform(-1, 0);
                var brush = new LinearGradientBrush(new GradientStopCollection
                {
                    new(accent, 0), new(accent, 0.36), new(glint, 0.5), new(accent, 0.64), new(accent, 1)
                }, new Point(0, 0), new Point(1, 0.35)) { RelativeTransform = slide };
                var sweep = new DoubleAnimationUsingKeyFrames { Duration = Seconds(3.4) };
                sweep.KeyFrames.Add(new LinearDoubleKeyFrame(-1, KeyTime.FromPercent(0)));
                sweep.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.4), new SineEase { EasingMode = EasingMode.EaseInOut }));
                sweep.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
                var motion = new AccentMotion(brush, accent);
                motion.Run(slide, TranslateTransform.XProperty, sweep);
                return motion;
            }
            case "Aurora":
            {
                // Neighbouring hues of the accent drift across, slowly.
                double spread = 18 + 50 * intensity;
                return Flow(new[] { accent, Turn(accent, spread), accent, Turn(accent, -spread) }, 1, Seconds(9), accent);
            }
            case "Chroma":
            {
                var colors = RimEffect.Spectrum(light);
                var brush = new SolidColorBrush(colors[0]);
                var cycle = new ColorAnimationUsingKeyFrames { Duration = Seconds(12) };
                for (int i = 0; i <= colors.Length; i++)
                    cycle.KeyFrames.Add(new LinearColorKeyFrame(colors[i % colors.Length], KeyTime.FromPercent((double)i / colors.Length)));
                var motion = new AccentMotion(brush, colors[0]);
                motion.Run(brush, SolidColorBrush.ColorProperty, cycle);
                return motion;
            }
            case "Rainbow":
            {
                // The whole spectrum sweeps across everything accented, left to right, like an RGB keyboard's wave.
                var colors = RimEffect.Spectrum(light);
                return Flow(colors, 1 + 2 * intensity, Seconds(4), colors[0]);
            }
            default:
            {
                var brush = new SolidColorBrush(accent);
                brush.Freeze();
                return new AccentMotion(brush, accent);
            }
        }
    }

    /// <summary>Colors repeating across each accented thing, <paramref name="bands"/> times over, sliding by one band per cycle.</summary>
    private static AccentMotion Flow(Color[] colors, double bands, TimeSpan cycle, Color stand)
    {
        double width = 1 / bands;
        var slide = new TranslateTransform();
        var stops = new GradientStopCollection(colors.Append(colors[0]).Select((c, i) => new GradientStop(c, (double)i / colors.Length)));
        var brush = new LinearGradientBrush(stops, new Point(0, 0), new Point(width, 0)) { SpreadMethod = GradientSpreadMethod.Repeat, RelativeTransform = slide };
        var motion = new AccentMotion(brush, stand);
        motion.Run(slide, TranslateTransform.XProperty, new DoubleAnimation(0, width, cycle));
        return motion;
    }

    private void Run(Animatable target, DependencyProperty property, AnimationTimeline timeline)
    {
        timeline.RepeatBehavior = RepeatBehavior.Forever;
        var clock = RimEffect.Capped(timeline).CreateClock();
        target.ApplyAnimationClock(property, clock);
        _clocks.Add((target, property, clock));
    }

    /// <summary>Holds the animation where it is, for when nothing on screen shows it.</summary>
    public void Pause(bool paused)
    {
        foreach (var (_, _, clock) in _clocks)
            if (paused) clock.Controller?.Pause(); else clock.Controller?.Resume();
    }

    /// <summary>Stops for good: the brush is being replaced.</summary>
    public void Stop()
    {
        foreach (var (target, property, clock) in _clocks) { clock.Controller?.Stop(); target.ApplyAnimationClock(property, null); }
        _clocks.Clear();
    }

    /// <summary><paramref name="amount"/> of the way from <paramref name="from"/> to <paramref name="to"/>, keeping <paramref name="from"/>'s alpha.</summary>
    internal static Color Mix(Color from, Color to, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(from.A, Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    /// <summary>The color turned <paramref name="degrees"/> around the hue wheel, same saturation and brightness.</summary>
    internal static Color Turn(Color color, double degrees)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), chroma = max - min;
        double hue = chroma == 0 ? 0 : max == r ? 60 * ((g - b) / chroma % 6) : max == g ? 60 * ((b - r) / chroma + 2) : 60 * ((r - g) / chroma + 4);
        hue = ((hue + degrees) % 360 + 360) % 360;
        double x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var (r1, g1, b1) = (int)(hue / 60) switch
        {
            0 => (chroma, x, 0.0), 1 => (x, chroma, 0.0), 2 => (0.0, chroma, x),
            3 => (0.0, x, chroma), 4 => (x, 0.0, chroma), _ => (chroma, 0.0, x)
        };
        double m = max - chroma;
        byte Byte(double v) => (byte)Math.Round(Math.Clamp(v + m, 0, 1) * 255);
        return Color.FromArgb(color.A, Byte(r1), Byte(g1), Byte(b1));
    }
}
