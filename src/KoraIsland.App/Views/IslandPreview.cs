using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>
/// A small opened island on a stand-in wallpaper, painted with the Settings form's colors and accent animation
/// before they are saved. Its colors live in its own resources, so the real island is untouched.
/// </summary>
internal sealed class IslandPreview : Border
{
    private AccentMotion? _motion;
    private readonly Brush _wallpaper;
    private readonly Grid _sample;
    private readonly RimEffect _rim;
    /// <summary>The outline effect and surface to show while visible.</summary>
    private (string Effect, bool Light) _outline = ("None", false);

    public IslandPreview()
    {
        Height = 150; CornerRadius = new CornerRadius(12); ClipToBounds = true;
        Background = _wallpaper = new LinearGradientBrush(new GradientStopCollection
        {
            new((Color)ColorConverter.ConvertFromString("#3B4C74"), 0), new((Color)ColorConverter.ConvertFromString("#6D4F7E"), 0.6),
            new((Color)ColorConverter.ConvertFromString("#C0826E"), 1)
        }, new Point(0, 0), new Point(1, 1));
        System.Windows.Automation.AutomationProperties.SetName(this, "Preview of the island");

        var art = new Border { Width = 66, Height = 66, CornerRadius = new CornerRadius(14), Child = Paint(new TextBlock
        {
            Text = "♫", FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        }, TextBlock.ForegroundProperty, "Accent") };
        Paint(art, BackgroundProperty, "Surface");

        var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        foreach (var height in new[] { 7.0, 13, 9, 5 })
            bars.Children.Add(Paint(new Rectangle { Width = 3, Height = height, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Bottom }, Shape.FillProperty, "Glow"));
        var title = new DockPanel();
        DockPanel.SetDock(bars, Dock.Right);
        title.Children.Add(bars);
        title.Children.Add(Paint(new TextBlock { Text = "Midnight Drive", FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, TextBlock.ForegroundProperty, "Text"));

        var progress = new Grid { Height = 4, Margin = new Thickness(0, 12, 0, 0) };
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var track = Paint(new Rectangle { RadiusX = 2, RadiusY = 2 }, Shape.FillProperty, "Stroke");
        Grid.SetColumnSpan(track, 2);
        progress.Children.Add(track);
        progress.Children.Add(Paint(new Rectangle { RadiusX = 2, RadiusY = 2 }, Shape.FillProperty, "Accent"));

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
        words.Children.Add(title);
        words.Children.Add(Paint(new TextBlock { Text = "Kora Island", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) }, TextBlock.ForegroundProperty, "Muted"));
        words.Children.Add(progress);

        var play = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), VerticalAlignment = VerticalAlignment.Center, Child = Paint(new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0)
        }, TextBlock.ForegroundProperty, "OnAccent") };
        Paint(play, BackgroundProperty, "Accent");

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1); Grid.SetColumn(play, 2);
        layout.Children.Add(art); layout.Children.Add(words); layout.Children.Add(play);

        var island = new Border
        {
            Width = 340, CornerRadius = new CornerRadius(24), BorderThickness = new Thickness(1), Padding = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = layout
        };
        Paint(island, BackgroundProperty, "IslandBackground");
        Paint(island, BorderBrushProperty, "Stroke");
        // The outline effect, drawn over the edge as on the island. Music pulses gently, as if a song played.
        var rim = new Border { CornerRadius = island.CornerRadius, BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _rim = new RimEffect(rim, () => 0.35 + 0.3 * System.Math.Sin(System.Environment.TickCount64 / 180.0));
        var stack = _sample = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(island); stack.Children.Add(rim);
        Child = stack;
        // Nothing moves while the page is hidden or the window is gone.
        IsVisibleChanged += (_, _) =>
        {
            _motion?.Pause(!IsVisible);
            _rim.Show(IsVisible ? _outline.Effect : "None", _outline.Light);
        };
    }

    /// <summary>Paints the island as <paramref name="settings"/> would.</summary>
    public void Show(AppSettings settings)
    {
        Background = settings.Landscape == "Off" ? _wallpaper
            : IslandLandscape.Artwork(IslandLandscape.IsNight(settings.Landscape, System.DateTime.Now.Hour));
        _sample.HorizontalAlignment = settings.Landscape == "Off" ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _sample.Margin = new Thickness(settings.Landscape == "Off" ? 0 : 22, 0, 0, 0);
        // Solid glass when Windows transparency is off, as the island will be.
        bool glassActive = settings.Theme == "Glass" && ThemeManager.TransparencyEnabled();
        var colors = Palette.Resolve(settings, glassActive);
        foreach (var (name, color) in colors)
        {
            if (name == "Accent") continue;
            var brush = new SolidColorBrush(ThemeManager.Parse(color));
            brush.Freeze();
            Resources[name] = brush;
        }
        if (glassActive)
        {
            var tint = ThemeManager.Parse(colors["GlassTint"]);
            tint.A = (byte)(tint.A * (settings.Landscape == "Off" ? 0.46 : 0.85));
            var brush = new SolidColorBrush(tint);
            brush.Freeze();
            Resources["IslandBackground"] = brush;
        }
        _motion?.Stop();
        _motion = ThemeManager.Motion(settings, colors);
        _motion.Pause(!IsVisible);
        Resources["Accent"] = Resources["Glow"] = _motion.Brush;
        bool still = settings.ReducedMotion || !SystemParameters.ClientAreaAnimation;
        _outline = (still ? "None" : settings.GlowEffect, Palette.IsLight(colors["IslandBackground"]));
        _rim.Show(IsVisible ? _outline.Effect : "None", _outline.Light);
    }

    public void Stop() { _motion?.Stop(); _motion = null; _outline = ("None", false); _rim.Show("None", false); }

    private static T Paint<T>(T element, DependencyProperty property, string resource) where T : FrameworkElement
    {
        element.SetResourceReference(property, resource);
        return element;
    }
}
