using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

/// <summary>
/// The island's colors by resource name: each theme's own, the named accents, and the colors replaced in
/// Settings > Appearance > Advanced colors. Values are #RRGGBB or #AARRGGBB.
/// </summary>
public static class Palette
{
    /// <summary>Colors Advanced colors can replace, in the order it lists them. The accent is picked on its own.</summary>
    public static readonly string[] Editable = { "IslandBackground", "GlassTint", "Surface", "SurfaceHover", "Stroke", "Text", "Muted", "OnAccent" };

    /// <summary>A theme's colors before any are replaced. <paramref name="glassActive"/>: Liquid Glass is see-through.</summary>
    public static Dictionary<string, string> Defaults(string theme, bool glassActive)
    {
        if (theme is "Pine" or "Paper")
        {
            bool paper = theme == "Paper";
            return new()
            {
                ["IslandBackground"] = paper ? "#F8F6EC" : "#101E1B",
                ["GlassTint"] = "#3A4252",
                ["Surface"] = paper ? "#EFEEE2" : "#1B3029",
                ["SurfaceHover"] = paper ? "#DFE7D9" : "#28473C",
                ["Stroke"] = paper ? "#D0D6C9" : "#365348",
                ["Text"] = paper ? "#19342B" : "#F6F4E9",
                ["Muted"] = paper ? "#52645B" : "#ADBFBA",
                ["OnAccent"] = paper ? "#FFFEF2" : "#0E261B"
            };
        }
        bool stone = theme == "Stone", oled = theme == "Oled", glass = theme == "Glass", transparent = theme == "Transparent";
        // OLED uses true black so the island blends into the display and its pixels switch off.
        // Glass: a dark tint over the blur keeps white text readable; controls sit on near-solid fills, not bare glass.
        return new()
        {
            ["IslandBackground"] = stone ? "#F2EFE9" : oled ? "#000000" : transparent ? "#A8101114" : glass ? (glassActive ? "#A6262B36" : "#2A2E38") : "#101114",
            ["GlassTint"] = "#3A4252",
            ["Surface"] = stone ? "#E6E1D8" : oled ? "#0D0D0F" : transparent ? "#801B1D23" : glass ? "#A6343A47" : "#1B1D23",
            ["SurfaceHover"] = stone ? "#DAD3C8" : oled ? "#18181B" : transparent ? "#B0292C34" : glass ? "#C04A5161" : "#292C34",
            ["Stroke"] = stone ? "#D4CDC2" : oled ? "#1A1A1D" : transparent ? "#50FFFFFF" : glass ? "#59FFFFFF" : "#30333B",
            ["Text"] = stone ? "#252824" : "#F6F4EF",
            ["Muted"] = stone ? "#5C635B" : transparent ? "#D0D3DA" : glass ? "#C4C8D2" : "#ADB2BF",
            ["OnAccent"] = stone ? "#FFFFFF" : "#111815",
        };
    }

    /// <summary>A named accent's color on a theme (deeper on Stone so it shows on the light surface), or a custom #RRGGBB as is.</summary>
    public static string AccentColor(string accent, string theme)
    {
        if (accent.StartsWith('#')) return accent;
        if (theme == "Paper" && accent == "Mint") return "#174C39";
        if (theme == "Pine" && accent == "Mint") return "#A9DBBD";
        bool stone = theme is "Stone" or "Paper";
        return accent switch
        {
            "Sky" => stone ? "#2D5F8A" : "#A8D4FF",
            "Lilac" => stone ? "#635184" : "#D3B9FF",
            "Rose" => stone ? "#8C3A55" : "#FFB4C6",
            "Amber" => stone ? "#80581B" : "#F4CC89",
            _ => stone ? "#35664B" : "#B1E7C7",
        };
    }

    /// <summary>Every color the island uses, with the settings' accent and replaced colors applied.</summary>
    public static Dictionary<string, string> Resolve(AppSettings settings, bool glassActive)
    {
        var colors = Defaults(settings.Theme, glassActive);
        colors["Accent"] = AccentColor(settings.Accent, settings.Theme);
        // Button text stays readable on any custom accent.
        if (settings.Accent.StartsWith('#')) colors["OnAccent"] = AppSettings.TextOn(settings.Accent);
        foreach (var (name, value) in settings.CustomColors ?? new())
            if (colors.ContainsKey(name) && name != "Accent" && IsColor(value)) colors[name] = value;
        return colors;
    }

    /// <summary>#RRGGBB or #AARRGGBB.</summary>
    public static bool IsColor(string? value) =>
        value is { Length: 7 or 9 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    /// <summary>The color trimmed and in capitals, or null when it isn't one.</summary>
    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim().ToUpperInvariant();
        return IsColor(trimmed) ? trimmed : null;
    }

    /// <summary>A background light enough to want dark text and deeper colors on it. Mostly see-through counts as dark.</summary>
    public static bool IsLight(string color)
    {
        if (!IsColor(color)) return false;
        int at = color.Length == 9 ? 3 : 1;
        if (color.Length == 9 && Convert.ToInt32(color.Substring(1, 2), 16) < 0x80) return false;
        double Channel(int start) => Convert.ToInt32(color.Substring(start, 2), 16) / 255.0;
        return 0.2126 * Channel(at) + 0.7152 * Channel(at + 2) + 0.0722 * Channel(at + 4) > 0.5;
    }
}
