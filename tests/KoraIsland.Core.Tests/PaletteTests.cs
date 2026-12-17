using System;
using System.Collections.Generic;
using KoraIsland.Core;

static class PaletteTests
{
    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
        }
        void True(bool value) { if (!value) throw new Exception("Expected true"); }

        test("palette gives every editable color for every theme", () =>
        {
            foreach (var theme in new[] { "Dark", "Oled", "Glass", "Stone", "Transparent", "Pine", "Paper" })
                foreach (var glassActive in new[] { true, false })
                    foreach (var name in Palette.Editable) True(Palette.IsColor(Palette.Defaults(theme, glassActive)[name]));
        });
        test("Pine and Paper retain the chosen accent and have distinct light and dark surfaces", () =>
        {
            foreach (var theme in new[] { "Pine", "Paper" })
            {
                var settings = new AppSettings { Theme = theme, Accent = "Rose" }.Normalize();
                Equal(theme, settings.Theme);
                var palette = Palette.Resolve(settings, false);
                Equal(theme == "Paper", Palette.IsLight(palette["IslandBackground"]));
                Equal(theme == "Pine", Palette.IsLight(palette["Accent"]));
                Equal(theme == "Paper", Palette.IsLight(palette["OnAccent"]));
            }
        });
        test("landscape preference round trips independently of existing glass settings", () =>
        {
            var glass = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Theme\":\"Glass\",\"Accent\":\"Rose\"}")!.Normalize();
            Equal("Auto", glass.Landscape);
            Equal("Auto", (glass with { Landscape = "unknown" }).Normalize().Landscape);
            foreach (var mode in new[] { "Auto", "Day", "Night", "Off" })
            {
                var saved = System.Text.Json.JsonSerializer.Serialize(glass with { Landscape = mode });
                var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(saved)!.Normalize();
                Equal(mode, restored.Landscape);
                Equal("Glass", restored.Theme);
                Equal("Rose", restored.Accent);
            }
        });
        test("palette uses solid glass colors when transparency is off", () =>
            Equal("#2A2E38", Palette.Defaults("Glass", glassActive: false)["IslandBackground"]));
        test("older glass settings retain the original tint", () =>
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Theme\":\"Glass\"}")!.Normalize();
            Equal("#3A4252", Palette.Resolve(settings, glassActive: true)["GlassTint"]);
            Equal(0, settings.CustomColors.Count);
        });
        test("glass tint survives saving and theme changes", () =>
        {
            var settings = new AppSettings { Theme = "Glass", CustomColors = new() { ["GlassTint"] = " #8055aacc " } }.Normalize();
            var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!.Normalize();
            Equal("#8055AACC", restored.CustomColors["GlassTint"]);
            foreach (var active in new[] { true, false }) Equal("#8055AACC", Palette.Resolve(restored, active)["GlassTint"]);
            var dark = restored with { Theme = "Dark" };
            Equal("#101114", Palette.Resolve(dark, false)["IslandBackground"]);
            Equal("#8055AACC", Palette.Resolve(dark with { Theme = "Glass" }, true)["GlassTint"]);
        });
        test("transparent palette is static and alpha-based with or without glass", () =>
        {
            foreach (var glassActive in new[] { true, false })
            {
                var colors = Palette.Defaults("Transparent", glassActive);
                Equal("#A8101114", colors["IslandBackground"]);
                Equal("#801B1D23", colors["Surface"]);
                Equal("#B0292C34", colors["SurfaceHover"]);
                Equal("#50FFFFFF", colors["Stroke"]);
                Equal("#D0D3DA", colors["Muted"]);
                Equal("#F6F4EF", colors["Text"]);
            }
        });
        test("palette overrides replace theme colors", () =>
        {
            var colors = Palette.Resolve(new AppSettings { CustomColors = new() { ["Surface"] = "#123456" } }, false);
            Equal("#123456", colors["Surface"]);
            Equal("#101114", colors["IslandBackground"]);
        });
        test("transparent palette keeps custom color overrides", () =>
        {
            var colors = Palette.Resolve(new AppSettings { Theme = "Transparent", CustomColors = new() { ["Surface"] = "#123456" } }, false);
            Equal("#123456", colors["Surface"]);
            Equal("#A8101114", colors["IslandBackground"]);
        });
        test("palette names accents per theme", () =>
        {
            Equal("#A8D4FF", Palette.Resolve(new AppSettings { Accent = "Sky" }, false)["Accent"]);
            Equal("#2D5F8A", Palette.Resolve(new AppSettings { Accent = "Sky", Theme = "Stone" }, false)["Accent"]);
        });
        test("palette picks readable text on a custom accent", () =>
            Equal("#FFFFFF", Palette.Resolve(new AppSettings { Accent = "#35264B" }, false)["OnAccent"]));
        test("palette keeps an overridden text-on-accent color", () =>
            Equal("#FF0000", Palette.Resolve(new AppSettings { Accent = "#35264B", CustomColors = new() { ["OnAccent"] = "#FF0000" } }, false)["OnAccent"]));
        test("palette accepts colors with alpha", () => True(Palette.IsColor("#80FFFFFF")));
        foreach (var bad in new[] { "", "#12345", "123456", "#GGGGGG", "#1234567", "red" })
        {
            string captured = bad;
            test("palette rejects color [" + bad + "]", () => True(!Palette.IsColor(captured)));
        }
        test("palette tells light backgrounds from dark", () =>
        {
            True(Palette.IsLight("#F2EFE9")); True(!Palette.IsLight("#101114")); True(!Palette.IsLight("#00FFFFFF"));
        });

        test("settings keep only valid custom colors", () =>
        {
            var s = new AppSettings { CustomColors = new() { ["Surface"] = " #abcdef ", ["Accent"] = "#000000", ["Text"] = "white", ["Muted"] = "#80112233" } }.Normalize();
            Equal(2, s.CustomColors.Count); Equal("#ABCDEF", s.CustomColors["Surface"]); Equal("#80112233", s.CustomColors["Muted"]);
        });
        test("settings tolerate missing custom colors", () => Equal(0, new AppSettings { CustomColors = null! }.Normalize().CustomColors.Count));
        test("settings accept and round-trip the transparent theme", () =>
        {
            var settings = new AppSettings { Theme = "Transparent" }.Normalize();
            Equal("Transparent", settings.Theme);
            var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!.Normalize();
            Equal("Transparent", restored.Theme);
        });
        test("settings accept every accent animation", () =>
        {
            foreach (var animation in AppSettings.AccentAnimations) Equal(animation, new AppSettings { AccentAnimation = animation }.Normalize().AccentAnimation);
        });
        test("settings reject an unknown accent animation", () => Equal("Static", new AppSettings { AccentAnimation = "Disco" }.Normalize().AccentAnimation));
        test("the old chroma accent becomes the chroma animation", () =>
        {
            var s = new AppSettings { Accent = "Chroma" }.Normalize();
            Equal("Mint", s.Accent); Equal("Chroma", s.AccentAnimation);
        });
        test("settings clamp animation speed and strength", () =>
        {
            var s = new AppSettings { AnimationSpeed = 40, AnimationIntensity = -1 }.Normalize();
            Equal(AppSettings.MaxAnimationSpeed, s.AnimationSpeed); Equal(0.0, s.AnimationIntensity);
            Equal(1.0, new AppSettings { AnimationSpeed = double.NaN }.Normalize().AnimationSpeed);
        });
        test("settings accept the new named accents", () =>
        {
            Equal("Sky", new AppSettings { Accent = "Sky" }.Normalize().Accent); Equal("Rose", new AppSettings { Accent = "Rose" }.Normalize().Accent);
        });
    }
}
