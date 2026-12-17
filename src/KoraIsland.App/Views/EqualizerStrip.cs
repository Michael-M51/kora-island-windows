using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>
/// The equalizer: a row of thin bars hanging from the bottom edge of the resting bar or the notch, moving with
/// whatever the PC plays. Listens (<see cref="OutputSpectrumService"/>) and draws only while it shows.
/// </summary>
internal sealed class EqualizerStrip : IDisposable
{
    /// <summary>Room the window keeps under the island for the bars: a hairline gap plus the longest bar.</summary>
    public static double Room(AppSettings settings) => Gap + settings.EqualizerLength + 1;
    /// <summary>The gap under the island, and the inset that keeps the ends under the island's flat edge.</summary>
    private const double Gap = 1, BarInset = 22, NotchInset = 6;
    private readonly UniformGrid _host;
    private readonly Rectangle[] _bars;
    private readonly DispatcherTimer _frame;
    private readonly OutputSpectrumService _source = new();
    private readonly Func<bool> _muted;
    private readonly Func<ImageSource?> _art;
    private double _height;
    private (string Mode, string Start, string End, ImageSource? Art)? _colors;
    private AppSettings? _settings;

    public EqualizerStrip(UniformGrid host, Func<bool> muted, Func<ImageSource?> art, Dispatcher dispatcher)
    {
        _host = host; _muted = muted; _art = art;
        _host.Columns = SpectrumAnalyzer.DefaultBands;
        _bars = Enumerable.Range(0, SpectrumAnalyzer.DefaultBands).Select(_ => new Rectangle
        {
            Height = 0, RadiusX = 1, RadiusY = 1, Margin = new Thickness(0.75, 0, 0.75, 0), VerticalAlignment = VerticalAlignment.Top
        }).ToArray();
        foreach (var bar in _bars) _host.Children.Add(bar);
        _frame = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
        _frame.Tick += (_, _) => Draw();
    }

    /// <param name="visible">On in Settings, and the island resting as the bar or the notch.</param>
    public void Show(bool visible, bool notch, AppSettings settings)
    {
        _settings = settings;
        if (!visible)
        {
            _frame.Stop(); _source.SetRunning(false);
            _host.Visibility = Visibility.Collapsed;
            foreach (var bar in _bars) bar.Height = 0;
            return;
        }
        // Under the notch the bars are a little shorter, like the notch itself.
        _height = notch ? Math.Max(3, settings.EqualizerLength - 2) : settings.EqualizerLength;
        _host.Height = _height;
        _host.Margin = notch ? new Thickness(NotchInset, Gap, NotchInset, 0) : new Thickness(BarInset, Gap, BarInset, 0);
        // Under the notch the bars are as faint as the notch, so they don't distract from a game or video.
        _host.Opacity = notch ? 0.75 : 1;
        Paint();
        _host.Visibility = Visibility.Visible;
        _source.SetRunning(true); _frame.Start();
    }

    /// <summary>
    /// Theme: the accent, moving as it moves. Art: a fade between the cover's two main colors, or the accent when
    /// nothing with a colorful cover plays. Custom: a fade between two picked colors. All fades run low to high, left to right.
    /// </summary>
    private void Paint()
    {
        if (_settings is not { } s) return;
        var art = s.EqualizerColors == "Art" ? _art() : null;
        var colors = (s.EqualizerColors, s.EqualizerStart, s.EqualizerEnd, art);
        if (_colors == colors) return;
        _colors = colors;
        (Color, Color)? fade = s.EqualizerColors switch
        {
            "Custom" => (Parse(s.EqualizerStart), Parse(s.EqualizerEnd)),
            "Art" when VisualService.Palette(art) is { } cover => (Parse(cover.First.Hex), Parse(cover.Second.Hex)),
            _ => null
        };
        if (fade is not { } pair)
        {
            foreach (var bar in _bars) bar.SetResourceReference(Shape.FillProperty, "Accent");
            return;
        }
        var (start, end) = pair;
        for (int i = 0; i < _bars.Length; i++)
        {
            double t = _bars.Length == 1 ? 0 : (double)i / (_bars.Length - 1);
            var brush = new SolidColorBrush(Color.FromRgb(Mix(start.R, end.R, t), Mix(start.G, end.G, t), Mix(start.B, end.B, t)));
            brush.Freeze();
            _bars[i].Fill = brush;
        }
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);

    private void Draw()
    {
        // A new song brings a new cover; repaint is a no-op unless it changed.
        if (_settings?.EqualizerColors == "Art") Paint();
        var bands = _source.Bands;
        bool muted = _muted();
        for (int i = 0; i < _bars.Length; i++)
            _bars[i].Height = muted || i >= bands.Length ? 0 : Math.Round(Math.Clamp(bands[i], 0, 1) * _height * 2) / 2;
    }

    public void Dispose() { _frame.Stop(); _source.Dispose(); }
}
