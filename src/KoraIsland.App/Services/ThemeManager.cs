using System.Windows;
using System.Windows.Media;
using KoraIsland.App.Views;
using KoraIsland.Core;
using Microsoft.Win32;

namespace KoraIsland.App.Services;
internal static class ThemeManager
{
    /// <summary>
    /// True when Liquid Glass is see-through (Windows transparency effects on). The island then runs the real glass
    /// (<see cref="Views.LiquidGlassLayer"/>). DWM's own blur is not used: it blurs a layered window's whole rectangle
    /// (square corners), and Acrylic/Mica only show on the active window, which the island never is.
    /// </summary>
    public static bool GlassActive { get; private set; }

    private static AccentMotion? _motion;
    private static bool _paused;

    /// <summary>One color standing for the accent, animated or not: for glows and shadows.</summary>
    public static Color AccentColor => _motion?.Color ?? Colors.White;

    public static void Apply(AppSettings settings)
    {
        // Liquid Glass follows Windows' "Transparency effects"; with it off, glass becomes solid (Apple's Reduce Transparency rule).
        GlassActive = settings.Theme == "Glass" && TransparencyEnabled();
        bool glass = settings.Theme == "Glass";
        var colors = Palette.Resolve(settings, GlassActive);
        foreach (var (name, color) in colors) if (name != "Accent") Put(name, color);
        Put("ErrorTextBrush", Palette.IsLight(colors["IslandBackground"]) ? "#A22D26" : "#FFAEA5");
        _motion?.Stop();
        _motion = Motion(settings, colors);
        _motion.Pause(_paused);
        Application.Current.Resources["Accent"] = _motion.Brush;
        // The top sheen of a glass pane: light catching the upper edge, fading out by mid-height.
        Application.Current.Resources["GlassSheen"] = glass ? Frozen(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0), new(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 0.35), new(Colors.Transparent, 0.6)
        }, 90)) : Brushes.Transparent;
        // A replaced outline color wins over the glass's own specular rim.
        _glassRim = glass && !settings.CustomColors.ContainsKey("Stroke");
        SetGlow(_glow);
    }

    /// <summary>The accent for <paramref name="settings"/> as it would move, for the island or a preview of it.</summary>
    public static AccentMotion Motion(AppSettings settings, System.Collections.Generic.IReadOnlyDictionary<string, string> colors) =>
        AccentMotion.Create(settings.ReducedMotion || !SystemParameters.ClientAreaAnimation ? "Static" : settings.AccentAnimation,
            Parse(colors["Accent"]), Parse(colors["IslandBackground"]), Palette.IsLight(colors["IslandBackground"]),
            settings.AnimationSpeed, settings.AnimationIntensity);

    /// <summary>Holds the accent's animation while nothing shows it, such as over a fullscreen app.</summary>
    public static void Pause(bool paused)
    {
        if (paused == _paused) return;
        _paused = paused;
        _motion?.Pause(paused);
    }

    private static Rgb? _glow;
    private static bool _glassRim;
    /// <summary>
    /// Album-art tint for the live bars and the island's outline. Null falls back to the accent and normal stroke.
    /// </summary>
    public static void SetGlow(Rgb? tint)
    {
        _glow = tint;
        var stroke = (SolidColorBrush)Application.Current.Resources["Stroke"];
        // Without a cover, the bars and glow move with the accent.
        if (tint is { } art) Put("Glow", art.Hex);
        else Application.Current.Resources["Glow"] = _motion?.Brush ?? Brushes.White;
        if (_glassRim && tint is null)
        {
            // Specular rim: bright where light hits the top-left edge, fading to a faint line elsewhere.
            Application.Current.Resources["GlowStroke"] = Frozen(new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), 0), new(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 0.45),
                new(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.7), new(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF), 1)
            }, new Point(0, 0), new Point(1, 1)));
            return;
        }
        // A soft ring in the cover's color, like the iPhone island glowing with the song.
        Put("GlowStroke", tint is { } t ? $"#99{t.R:X2}{t.G:X2}{t.B:X2}" : stroke.Color.ToString());
    }

    internal static bool TransparencyEnabled() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;

    internal static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);
    private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }
    private static void Put(string name, string color) => Application.Current.Resources[name] = Frozen(new SolidColorBrush(Parse(color)));
}
