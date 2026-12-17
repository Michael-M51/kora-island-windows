using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;
    public string Theme { get; init; } = "Dark";
    /// <summary>Illustrated lake in previews, focus and weather. Auto follows the local clock.</summary>
    public string Landscape { get; init; } = "Auto";
    public string Accent { get; init; } = "Mint";
    public string MonitorId { get; init; } = "";
    public double HorizontalOffset { get; init; }
    public double TopOffset { get; init; } = 12;
    public double CompactWidth { get; init; } = 224;
    public double ExpandedWidth { get; init; } = 416;
    public int HoverDelayMs { get; init; } = 420;
    public int CollapseDelayMs { get; init; } = 500;
    /// <summary>Once clicked open, the island closes after the pointer has been away this long. 0 keeps it open.</summary>
    public int ExpandedCloseSeconds { get; init; } = 5;
    public bool HoverPreview { get; init; } = true;
    public bool ReducedMotion { get; init; }
    public bool SuppressFullscreen { get; init; } = true;
    public bool FullscreenPeek { get; init; } = true;
    /// <summary>Stay a thin notch on the desktop too, until hovered. The least intrusive way to run.</summary>
    public bool AlwaysPeek { get; init; } = true;
    /// <summary>With <see cref="AlwaysPeek"/>, rest as the bar instead; the notch only over fullscreen apps or when minimized.</summary>
    public bool StayDown { get; init; }
    public bool ScrollVolume { get; init; } = true;
    public bool ClipboardEnabled { get; init; } = true;
    public bool ArtTint { get; init; } = true;
    /// <summary>How the island's outline is lit: one of <see cref="GlowEffects"/>.</summary>
    public string GlowEffect { get; init; } = "None";
    /// <summary>A small live spectrum of the PC's sound hanging from the bottom of the bar and the notch.</summary>
    public bool Equalizer { get; init; }
    /// <summary>"Theme" follows the accent (and its animation); "Art" fades between the album cover's two main colors;
    /// "Custom" fades from <see cref="EqualizerStart"/> to <see cref="EqualizerEnd"/>.</summary>
    public string EqualizerColors { get; init; } = "Theme";
    public string EqualizerStart { get; init; } = "#5FD6B4";
    public string EqualizerEnd { get; init; } = "#7B8CFF";
    /// <summary>How far the longest equalizer bar hangs below the bar, in pixels, from <see cref="MinEqualizerLength"/> to <see cref="MaxEqualizerLength"/>.</summary>
    public int EqualizerLength { get; init; } = 7;
    public const int MinEqualizerLength = 4, MaxEqualizerLength = 16;
    /// <summary>How the accent color moves: one of <see cref="AccentAnimations"/>.</summary>
    public string AccentAnimation { get; init; } = "Static";
    /// <summary>Accent animation speed as a multiple of normal, from <see cref="MinAnimationSpeed"/> to <see cref="MaxAnimationSpeed"/>.</summary>
    public double AnimationSpeed { get; init; } = 1;
    /// <summary>From 0 to 1: how deep a breath, how bright a shimmer, how many rainbow bands.</summary>
    public double AnimationIntensity { get; init; } = 0.6;
    /// <summary>Theme colors replaced in Advanced colors, by <see cref="Palette.Editable"/> name, as #RRGGBB or #AARRGGBB.</summary>
    public Dictionary<string, string> CustomColors { get; init; } = new();
    public bool SwipeSkip { get; init; } = true;
    public bool MicIndicator { get; init; } = true;
    public bool LyricsEnabled { get; init; } = true;
    public bool WeatherEnabled { get; init; } = true;
    /// <summary>Superseded by <see cref="WeatherPlaces"/>; read once for older settings files.</summary>
    public string WeatherCity { get; init; } = "";
    /// <summary>Older text-only places; still looked up by name when <see cref="WeatherLocations"/> is empty.</summary>
    public string[] WeatherPlaces { get; init; } = Array.Empty<string>();
    /// <summary>Places picked in Settings, with coordinates. The first sits beside the clock.</summary>
    public SavedPlace[] WeatherLocations { get; init; } = Array.Empty<SavedPlace>();
    /// <summary>Also show the forecast for where this PC is (Windows location, when allowed).</summary>
    public bool WeatherHere { get; init; }
    /// <summary>Extra global shortcuts, by <see cref="Shortcuts.Actions"/> name. The show/hide one is <see cref="ToggleShortcut"/>.</summary>
    public Dictionary<string, string> Hotkeys { get; init; } = new();
    public bool WeatherFahrenheit { get; init; } = !System.Globalization.RegionInfo.CurrentRegion.IsMetric;
    public bool DictationEnabled { get; init; } = true;
    public bool ShowClock { get; init; } = true;
    /// <summary>24-hour time on the island's clocks. The default follows Windows' short time format.</summary>
    public bool Clock24Hour { get; init; } = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
    public bool MediaEnabled { get; init; } = true;
    /// <summary>Which app opens on a song click. Playback controls always follow the selected media session.</summary>
    public string MusicPlayer { get; init; } = "auto";
    public bool AudioEnabled { get; init; } = true;
    public bool ShelfEnabled { get; init; } = true;
    public bool BatteryEnabled { get; init; } = true;
    public bool BatteryAlerts { get; init; } = true;
    public int LowBatteryPercent { get; init; } = 15;
    public bool StartWithWindows { get; init; }
    public string ToggleShortcut { get; init; } = "Ctrl+Alt+I";
    public bool PersistShelf { get; init; } = true;
    public bool TimersEnabled { get; init; } = true;
    public bool TimerSound { get; init; } = true;
    public int FocusWorkMinutes { get; init; } = 25;
    public int FocusBreakMinutes { get; init; } = 5;
    public int FocusLongBreakMinutes { get; init; } = 15;
    public int LastTimerSeconds { get; init; } = 300;
    public bool ClipboardImages { get; init; } = true;
    public bool ClipboardFiles { get; init; } = true;
    public bool KeepPinnedClips { get; init; }
    public bool AskedKeepPins { get; init; }
    /// <summary>Translate copied text on this PC. Off until turned on; turning it on offers the model download.</summary>
    public bool TranslationEnabled { get; init; }
    /// <summary>Translate foreign clips as they're copied, not only from the shortcut and the Translate button.</summary>
    public bool TranslationAuto { get; init; }
    /// <summary>A <see cref="TranslationLanguages"/> code, or empty to follow the Windows display language.</summary>
    public string TranslationTarget { get; init; } = "";
    public bool ControlsEnabled { get; init; } = true;
    public bool AudioMixerEnabled { get; init; } = true;
    public bool AudioSwitchCalls { get; init; } = true;
    public string[] FavoriteOutputs { get; init; } = Array.Empty<string>();
    public bool BrightnessEnabled { get; init; }
    public bool BrightnessLinked { get; init; }
    public bool AccessoriesEnabled { get; init; }
    public bool AccessoryAlerts { get; init; } = true;
    public int AccessoryLowPercent { get; init; } = 15;
    public string[] HiddenAccessories { get; init; } = Array.Empty<string>();
    public Dictionary<string, string> AccessoryNames { get; init; } = new();
    public bool DropEnabled { get; init; }
    public bool DropLocalSend { get; init; } = true;
    public bool DropTailscale { get; init; }
    public bool DropCopyText { get; init; }
    public string DropFolder { get; init; } = "";
    public string DropName { get; init; } = "";
    public int DropBrowserPort { get; init; } = DefaultDropPort;
    public const int DefaultDropPort = 53318;

    public AppSettings Normalize() => this with
    {
        SchemaVersion = 1,
        Theme = Theme is "Dark" or "Oled" or "Stone" or "Glass" or "Transparent" or "Pine" or "Paper" ? Theme : "Dark",
        Landscape = Landscape is "Day" or "Night" or "Off" ? Landscape : "Auto",
        Accent = NormalizeAccent(Accent),
        // Chroma was briefly an accent; it is now an animation of any accent.
        AccentAnimation = Array.IndexOf(AccentAnimations, AccentAnimation) >= 0 && !(Accent == "Chroma" && AccentAnimation == "Static")
            ? AccentAnimation : Accent == "Chroma" ? "Chroma" : "Static",
        AnimationSpeed = FiniteClamp(AnimationSpeed, MinAnimationSpeed, MaxAnimationSpeed, 1),
        AnimationIntensity = FiniteClamp(AnimationIntensity, 0, 1, 0.6),
        CustomColors = (CustomColors ?? new()).Where(x => Array.IndexOf(Palette.Editable, x.Key) >= 0 && Palette.Clean(x.Value) is not null)
            .ToDictionary(x => x.Key, x => Palette.Clean(x.Value)!),
        GlowEffect = Array.IndexOf(GlowEffects, GlowEffect) >= 0 ? GlowEffect : "None",
        EqualizerColors = EqualizerColors is "Custom" or "Art" ? EqualizerColors : "Theme",
        EqualizerStart = CleanHex(EqualizerStart) ?? new AppSettings().EqualizerStart,
        EqualizerEnd = CleanHex(EqualizerEnd) ?? new AppSettings().EqualizerEnd,
        EqualizerLength = Math.Clamp(EqualizerLength, MinEqualizerLength, MaxEqualizerLength),
        MonitorId = MonitorId ?? "",
        MusicPlayer = NormalizeMusicPlayer(MusicPlayer),
        WeatherCity = "",
        WeatherPlaces = ((WeatherPlaces ?? Array.Empty<string>()).Length > 0 ? WeatherPlaces! : new[] { WeatherCity ?? "" })
            .Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Select(x => x.Length > 80 ? x[..80] : x)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxWeatherPlaces).ToArray(),
        WeatherLocations = (WeatherLocations ?? Array.Empty<SavedPlace>()).Where(p => p is { IsValid: true })
            .Aggregate(new List<SavedPlace>(), (kept, p) => { if (!kept.Any(k => k.SameSpot(p))) kept.Add(p); return kept; })
            .Take(MaxWeatherPlaces).ToArray(),
        Hotkeys = (Hotkeys ?? new()).Where(x => Shortcuts.Actions.Contains(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key, x => x.Value.Trim()),
        HorizontalOffset = FiniteClamp(HorizontalOffset, -4000, 4000, 0),
        TopOffset = FiniteClamp(TopOffset, 0, 1000, 12),
        CompactWidth = FiniteClamp(CompactWidth, 180, 300, 224),
        ExpandedWidth = FiniteClamp(ExpandedWidth, 380, 520, 416),
        HoverDelayMs = Math.Clamp(HoverDelayMs, 100, 2000),
        CollapseDelayMs = Math.Clamp(CollapseDelayMs, 150, 2500),
        ExpandedCloseSeconds = Math.Clamp(ExpandedCloseSeconds, 0, 120),
        LowBatteryPercent = Math.Clamp(LowBatteryPercent, 5, 40),
        FocusWorkMinutes = Math.Clamp(FocusWorkMinutes, 1, 120),
        FocusBreakMinutes = Math.Clamp(FocusBreakMinutes, 1, 120),
        FocusLongBreakMinutes = Math.Clamp(FocusLongBreakMinutes, 1, 120),
        LastTimerSeconds = Math.Clamp(LastTimerSeconds, 1, 86_400),
        FavoriteOutputs = CleanIds(FavoriteOutputs, 8),
        HiddenAccessories = CleanIds(HiddenAccessories, 64),
        AccessoryLowPercent = Math.Clamp(AccessoryLowPercent, 5, 40),
        AccessoryNames = (AccessoryNames ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .Take(64).ToDictionary(x => x.Key, x => x.Value.Trim()[..Math.Min(40, x.Value.Trim().Length)]),
        DropBrowserPort = DropBrowserPort is >= 1024 and <= 65535 and not 53317 ? DropBrowserPort : DefaultDropPort,
        DropFolder = !string.IsNullOrWhiteSpace(DropFolder) && System.IO.Path.IsPathFullyQualified(DropFolder.Trim()) ? DropFolder.Trim() : "",
        TranslationTarget = TranslationLanguages.Find(TranslationTarget)?.Code ?? "",
        DropName = (DropName ?? "").Trim() is var name && name.Length > 40 ? name[..40] : name,
        ToggleShortcut = string.IsNullOrWhiteSpace(ToggleShortcut) ? "Ctrl+Alt+I" : ToggleShortcut.Trim()
    };

    public static string NormalizeMusicPlayer(string? value)
    {
        string player = value?.Trim() ?? "";
        if (player is "spotify" or "windows" or "apple" or "youtube") return player;
        // A browsed player must be an executable on a drive, never a command line, link or UNC path.
        if (player.Length > 7 && char.IsAsciiLetter(player[0]) && player[1] == ':' && player[2] == '\\'
            && player.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !player.AsSpan(3).ContainsAny("\"<>|:*?/\0") && !player.Any(char.IsControl)) return player;
        return "auto";
    }

    private static string[] CleanIds(string[]? ids, int limit) => (ids ?? Array.Empty<string>())
        .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();

    public bool ModuleEnabled(IslandModule module) => module switch
    {
        IslandModule.Media => MediaEnabled,
        IslandModule.Shelf => ShelfEnabled,
        IslandModule.Clipboard => ClipboardEnabled,
        IslandModule.Dictation => DictationEnabled,
        IslandModule.Weather => WeatherEnabled,
        IslandModule.Timers => TimersEnabled,
        IslandModule.Drop => DropEnabled,
        IslandModule.Controls => ControlsEnabled,
        IslandModule.Notes => true,
        _ => false
    };

    public const int MaxWeatherPlaces = 8;
    public static readonly string[] NamedAccents = { "Mint", "Sky", "Lilac", "Rose", "Amber" };
    /// <summary>Ways the accent can move. Chroma and Rainbow bring their own colors; the rest animate the accent.</summary>
    public static readonly string[] AccentAnimations = { "Static", "Breathing", "Heartbeat", "Shimmer", "Aurora", "Chroma", "Rainbow" };
    public const double MinAnimationSpeed = 0.25, MaxAnimationSpeed = 3;
    /// <summary>Outline lighting, like keyboard RGB modes. Music pulses with the output level.</summary>
    public static readonly string[] GlowEffects = { "None", "Breathing", "Chroma", "Wave", "Music" };
    /// <summary>A named accent, or a custom colour as #RRGGBB.</summary>
    private static string NormalizeAccent(string? accent)
    {
        var value = accent?.Trim() ?? "";
        if (Array.IndexOf(NamedAccents, value) >= 0) return value;
        return CleanHex(value) ?? "Mint";
    }
    /// <summary>#RRGGBB in upper case, or null for anything else.</summary>
    private static string? CleanHex(string? color)
    {
        var value = color?.Trim() ?? "";
        return value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit) ? value.ToUpperInvariant() : null;
    }
    /// <summary>Black or white text, whichever has more WCAG contrast on a #RRGGBB background.</summary>
    public static string TextOn(string hex)
    {
        double Channel(int start)
        {
            double c = Convert.ToInt32(hex.Substring(start, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
        return (luminance + 0.05) / 0.05 >= 1.05 / (luminance + 0.05) ? "#111111" : "#FFFFFF";
    }
    private static double FiniteClamp(double n, double min, double max, double fallback) =>
        double.IsFinite(n) ? Math.Clamp(n, min, max) : fallback;
}

public sealed record NotesSnapshot(string Text);
