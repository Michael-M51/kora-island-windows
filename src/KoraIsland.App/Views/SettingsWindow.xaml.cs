using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.App.Views.Voice;
using KoraIsland.Core;

namespace KoraIsland.App.Views;
public partial class SettingsWindow : Window
{
    private readonly AppController _app;
    private sealed record Choice(string Id, string Label);
    /// <summary>A surface theme as its preview tile draws it: the island's fill, rim and text.</summary>
    private sealed record ThemeChoice(string Id, string Label, Brush Pill, Brush Rim, Brush Ink);
    private sealed record AccentChoice(string Id, string Label, Brush Fill, string Glyph = "");
    /// <param name="Parent">For a deeper page such as Advanced colors, the page it opens from.</param>
    private sealed record IslandPage(FrameworkElement Section, string Title, string Subtitle, string? Parent = null);
    private const string CustomAccent = "Custom";
    private readonly Dictionary<string, IslandPage> _islandPages;
    private readonly Dictionary<string, VoicePage> _voicePages = new();
    private VoicePage? _currentVoice;
    /// <summary>The page Back returns to, when a deeper page shows.</summary>
    private string? _parentPage;
    /// <summary>A page is being checked in the sidebar from code; its Checked event must not open it again.</summary>
    private bool _navigating;
    /// <summary>The form is being filled; its change events must not repaint the previews for every control.</summary>
    private bool _populating;
    private bool _syncingAnimation;
    /// <summary>The window has the Windows 11 acrylic backdrop behind it (Liquid Glass).</summary>
    private bool _glass;
    private bool _engineConnected;

    internal SettingsWindow(AppController app)
    {
        _app = app; InitializeComponent();
        _islandPages = new()
        {
            ["Appearance"] = new(AppearanceSection, "Appearance", "How the island looks. The preview shows your changes before you save."),
            ["AppearanceColors"] = new(AppearanceColorsSection, "Advanced colors", "Replace any of the surface's colors and tune the accent's animation.", "Appearance"),
            ["AppearanceAdvanced"] = new(AppearanceAdvancedSection, "Advanced appearance", "Effects, the clock format, and where the island sits.", "Appearance"),
            ["Behavior"] = new(BehaviorSection, "Behavior", "When the island opens, closes and gets out of the way."),
            ["BehaviorAdvanced"] = new(BehaviorAdvancedSection, "Advanced behavior", "Timings, the fullscreen notch, gestures and indicators.", "Behavior"),
            ["Shortcuts"] = new(ShortcutsSection, "Shortcuts", "Keys that work from any app."),
            ["Modules"] = new(ModulesSection, "Modules", "What the island shows. Everything runs on this PC unless noted."),
            ["ModulesAdvanced"] = new(ModulesAdvancedSection, "Module options", "Focus lengths, clipboard pins, sharing, device controls and battery alerts.", "Modules"),
            ["Weather"] = new(WeatherSection, "Weather", "Choose the city you want to see on the island. Add more places to compare forecasts."),
            ["Translation"] = new(TranslationSection, "Translation", "Translate text from other languages on this PC: select it anywhere and press the shortcut.", "Modules"),
        };
        // The mouse's back button goes up from a deeper page, as in a browser.
        MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && _parentPage is { } up) { ShowPage(up); e.Handled = true; } };
        _engineConnected = app.Dictation.Connected;
        app.Dictation.Changed += OnDictationChanged;
        app.Dictation.EngineEvent += OnEngineEvent;
        ThemeSelect.ItemsSource = new[]
        {
            new ThemeChoice("Dark", "Dark", Solid("#101114"), Solid("#30333B"), Solid("#F6F4EF")),
            new ThemeChoice("Oled", "OLED black", Solid("#000000"), Solid("#1A1A1D"), Solid("#F6F4EF")),
            new ThemeChoice("Transparent", "Transparent", Solid("#A8101114"), Solid("#50FFFFFF"), Solid("#F6F4EF")),
            new ThemeChoice("Glass", "Liquid Glass", Solid("#4DFFFFFF"), Solid("#B0FFFFFF"), Solid("#FFFFFF")),
            new ThemeChoice("Stone", "Stone", Solid("#F2EFE9"), Solid("#D4CDC2"), Solid("#252824")),
            new ThemeChoice("Pine", "Pine", Solid("#101E1B"), Solid("#365348"), Solid("#F6F4E9")),
            new ThemeChoice("Paper", "Paper", Solid("#F8F6EC"), Solid("#D0D6C9"), Solid("#19342B")),
        };
        LandscapeSelect.ItemsSource = new[] { new Choice("Auto", "Follow local time"), new Choice("Day", "Daylight"),
            new Choice("Night", "Moonlight") };
        AccentSelect.ItemsSource = AppSettings.NamedAccents.Select(id => new AccentChoice(id, id, Solid(Palette.AccentColor(id, "Dark"))))
            .Append(new AccentChoice(CustomAccent, "Custom color", Rainbow(), "\uE790")).ToArray();
        var animations = new[]
        {
            new Choice("Static", "Off \u00B7 a still color"), new Choice("Breathing", "Breathing \u00B7 a slow pulse"), new Choice("Heartbeat", "Heartbeat \u00B7 a double beat"),
            new Choice("Shimmer", "Shimmer \u00B7 a glint sweeps by"), new Choice("Aurora", "Aurora \u00B7 drifts around your color"),
            new Choice("Chroma", "Chroma \u00B7 cycles every color"), new Choice("Rainbow", "Rainbow \u00B7 RGB wave"),
        };
        AnimationSelect.ItemsSource = animations; AnimationSelect2.ItemsSource = animations;
        GlowSelect.ItemsSource = new[] { new Choice("None", "Off"), new Choice("Breathing", "Breathing"), new Choice("Chroma", "Chroma · color cycle"),
            new Choice("Wave", "Wave · spectrum around the rim"), new Choice("Music", "Music · pulses with the sound") };
        MonitorSelect.ItemsSource = new[] { new Choice("", "Primary display (automatic)") }
            .Concat(app.Displays.GetDisplays().Select(x => new Choice(x.Id, x.Label))).ToArray();
        BuildColorRows();
        InitializeTranslation();
        Populate(app.Settings);
    }
    /// <summary>
    /// Rounded corners and a frame that matches the theme. With Liquid Glass the window is real glass on Windows 11:
    /// the system's acrylic blur behind a lighter tint of the island's color. Anywhere that can't, and every other
    /// theme, gets a solid background, since a see-through color on a plain window only shows black behind it.
    /// </summary>
    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = Native.DwmwcpRound, acrylic = Native.DwmsbtTransientWindow;
        Native.DwmSetWindowAttribute(hwnd, Native.DwmwaWindowCornerPreference, ref round, sizeof(int));
        _glass = ThemeManager.GlassActive && Environment.OSVersion.Version.Build >= 22621 && Translucent() is not null
            && Native.DwmSetWindowAttribute(hwnd, Native.DwmwaSystemBackdropType, ref acrylic, sizeof(int)) == 0;
        if (_glass)
        {
            WindowChrome.GetWindowChrome(this).GlassFrameThickness = new Thickness(-1);
            // On glass Windows draws its title bar color and caption buttons under Kora's; without a caption color
            // or a system menu it has neither to draw. Kora's own buttons minimize and close.
            int noCaption = Native.DwmColorNone;
            Native.DwmSetWindowAttribute(hwnd, Native.DwmwaCaptionColor, ref noCaption, sizeof(int));
            Native.SetWindowLongPtr(hwnd, Native.GwlStyle, new IntPtr((long)Native.GetWindowLongPtr(hwnd, Native.GwlStyle) & ~Native.WsSysMenu));
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        }
        ApplyBackground();
    }

    /// <summary>The island's color for the window: as it is when solid, a lighter tint over glass, flattened otherwise.</summary>
    private void ApplyBackground()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Light title-bar text on a dark island, dark on a light one, whatever colors were picked.
        int dark = TryFindResource("IslandBackground") is SolidColorBrush fill && Palette.IsLight(fill.Color.ToString()) ? 0 : 1;
        if (hwnd != IntPtr.Zero) Native.DwmSetWindowAttribute(hwnd, Native.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        SetResourceReference(BackgroundProperty, "IslandBackground");
        if (Translucent() is not { } tint) return;
        Background = Solid(_glass ? Color.FromArgb(0x80, tint.R, tint.G, tint.B)
            : Color.FromRgb((byte)(tint.R * tint.A / 255), (byte)(tint.G * tint.A / 255), (byte)(tint.B * tint.A / 255)));
    }

    private Color? Translucent() => TryFindResource("IslandBackground") is SolidColorBrush { Color: { A: < 255 } tint } ? tint : null;

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // The accent moves in here even while the island is hidden.
        ThemeManager.Pause(false);
        _ = RefreshDebugNavAsync();
        try { StartupCheck.IsChecked = await StartupService.IsEnabledAsync(); StartupRow.Note = ""; }
        catch (Exception error) { AppLog.Write("Settings.StartupRead", error); StartupRow.Note = "Could not read Windows startup registration."; }
    }
    private void Populate(AppSettings s)
    {
        _populating = true;
        ThemeSelect.SelectedValue = s.Theme;
        LandscapeCheck.IsChecked = s.Landscape != "Off";
        LandscapeSelect.SelectedValue = s.Landscape == "Off" ? "Auto" : s.Landscape;
        bool custom = s.Accent.StartsWith('#');
        AccentSelect.SelectedValue = custom ? CustomAccent : s.Accent;
        AccentHexBox.Text = custom ? s.Accent : "";
        AnimationSelect.SelectedValue = AnimationSelect2.SelectedValue = s.AccentAnimation;
        SpeedSlider.Value = s.AnimationSpeed; StrengthSlider.Value = s.AnimationIntensity;
        _colorDefaults = ColorDefaults(s);
        _colorEdited.Clear(); _colorEdited.UnionWith(s.CustomColors.Keys);
        foreach (var name in _colorBoxes.Keys) SetColorBox(name, s.CustomColors.TryGetValue(name, out var color) ? color : _colorDefaults[name]);
        GlowSelect.SelectedValue = s.GlowEffect;
        EqualizerCheck.IsChecked = s.Equalizer;
        EqualizerThemeRadio.IsChecked = s.EqualizerColors == "Theme"; EqualizerArtRadio.IsChecked = s.EqualizerColors == "Art"; EqualizerCustomRadio.IsChecked = s.EqualizerColors == "Custom";
        EqualizerStartBox.Text = s.EqualizerStart; EqualizerEndBox.Text = s.EqualizerEnd; EqualizerLengthSlider.Value = s.EqualizerLength; ShowEqualizerLength();
        MonitorSelect.SelectedValue = s.MonitorId;
        if (MonitorSelect.SelectedItem is null) MonitorSelect.SelectedValue = "";
        TopBox.Text = F(s.TopOffset); HorizontalBox.Text = F(s.HorizontalOffset);
        CompactBox.Text = F(s.CompactWidth); ExpandedBox.Text = F(s.ExpandedWidth);
        HoverBox.Text = F(s.HoverDelayMs); CollapseBox.Text = F(s.CollapseDelayMs); ExpandedCloseBox.Text = F(s.ExpandedCloseSeconds);
        LowBatteryBox.Text = F(s.LowBatteryPercent); BuildShortcutRows(s);
        HoverCheck.IsChecked = s.HoverPreview; FullscreenCheck.IsChecked = s.SuppressFullscreen;
        DictationCheck.IsChecked = s.DictationEnabled;
        DictationRow.Note = _app.Dictation.Status;
        PeekCheck.IsChecked = s.FullscreenPeek; AlwaysPeekCheck.IsChecked = s.AlwaysPeek; StayDownCheck.IsChecked = s.StayDown;
        ArtTintCheck.IsChecked = s.ArtTint; SwipeCheck.IsChecked = s.SwipeSkip; MicDotCheck.IsChecked = s.MicIndicator;
        LyricsCheck.IsChecked = s.LyricsEnabled; WeatherCheck.IsChecked = s.WeatherEnabled; _ = Picker.LoadAsync(s.WeatherLocations, s.WeatherPlaces); Picker.Here = s.WeatherHere; FahrenheitRadio.IsChecked = s.WeatherFahrenheit; CelsiusRadio.IsChecked = !s.WeatherFahrenheit; ScrollCheck.IsChecked = s.ScrollVolume; ClipboardCheck.IsChecked = s.ClipboardEnabled;
        ClockCheck.IsChecked = s.ShowClock; Clock12Radio.IsChecked = !s.Clock24Hour; Clock24Radio.IsChecked = s.Clock24Hour; MotionCheck.IsChecked = s.ReducedMotion; StartupCheck.IsChecked = s.StartWithWindows;
        MediaCheck.IsChecked = s.MediaEnabled; AudioCheck.IsChecked = s.AudioEnabled;
        SelectPlayer(s.MusicPlayer);
        ShelfCheck.IsChecked = s.ShelfEnabled; PersistShelfCheck.IsChecked = s.PersistShelf;
        BatteryCheck.IsChecked = s.BatteryEnabled; BatteryAlertsCheck.IsChecked = s.BatteryAlerts;
        TimersCheck.IsChecked = s.TimersEnabled; TimerSoundCheck.IsChecked = s.TimerSound;
        FocusWorkBox.Text = F(s.FocusWorkMinutes); FocusBreakBox.Text = F(s.FocusBreakMinutes); FocusLongBreakBox.Text = F(s.FocusLongBreakMinutes);
        TranslationCheck.IsChecked = s.TranslationEnabled; TranslationAutoCheck.IsChecked = s.TranslationAuto; TranslationTargetSelect.SelectedValue = s.TranslationTarget;
        ClipboardImagesCheck.IsChecked = s.ClipboardImages; ClipboardFilesCheck.IsChecked = s.ClipboardFiles; KeepPinnedClipsCheck.IsChecked = s.KeepPinnedClips;
        ControlsCheck.IsChecked = s.ControlsEnabled; AudioMixerCheck.IsChecked = s.AudioMixerEnabled; AudioSwitchCallsCheck.IsChecked = s.AudioSwitchCalls;
        BrightnessCheck.IsChecked = s.BrightnessEnabled; BrightnessLinkedCheck.IsChecked = s.BrightnessLinked;
        AccessoriesCheck.IsChecked = s.AccessoriesEnabled; AccessoryAlertsCheck.IsChecked = s.AccessoryAlerts; AccessoryLowBox.Text = F(s.AccessoryLowPercent);
        DropCheck.IsChecked = s.DropEnabled; DropLocalSendCheck.IsChecked = s.DropLocalSend; DropTailscaleCheck.IsChecked = s.DropTailscale;
        DropTailscaleRow.Visibility = NetworkScope.Eligible(true).Any(a => a.Tailscale) ? Visibility.Visible : Visibility.Collapsed;
        DropCopyTextCheck.IsChecked = s.DropCopyText; DropNameBox.Text = s.DropName; DropFolderBox.Text = s.DropFolder; DropPortBox.Text = F(s.DropBrowserPort);
        _populating = false;
        ShowAnimationOptions(); RefreshPreview();
    }
    private static string F(double n) => n.ToString(CultureInfo.CurrentCulture);
    private void ControlFeature_Checked(object sender, RoutedEventArgs e)
    {
        if (_populating || !IsLoaded) return;
        ControlsCheck.IsChecked = true;
        if (ReferenceEquals(sender, AudioMixerCheck)) AudioCheck.IsChecked = true;
    }
    private static Brush Solid(string color) => Solid((Color)ColorConverter.ConvertFromString(color));
    private static Brush Solid(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private static Brush Rainbow()
    {
        var brush = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(0xFF, 0x6B, 0x8B), 0), new(Color.FromRgb(0x7B, 0x8C, 0xFF), 0.5), new(Color.FromRgb(0x5F, 0xD6, 0xB4), 1)
        }, 45);
        brush.Freeze();
        return brush;
    }
    private static bool Yes(CheckBox c) => c.IsChecked == true;
    /// <param name="keep">The saved value, kept when the box is greyed out by the setting above it and can't be fixed.</param>
    private static double Number(TextBox input, string label, double min, double max, double keep)
    {
        if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value)
            && double.IsFinite(value) && value >= min && value <= max) return value;
        if (!input.IsEnabled) return keep;
        throw new FieldError(input, $"{label} must be between {min} and {max}.");
    }
    /// <summary>A value the form can't save, with the box it came from so the window can show it.</summary>
    private sealed class FieldError(Control field, string message) : FormatException(message)
    {
        public Control Field { get; } = field;
    }
    private AppSettings ReadForm() => _app.Settings with
    {
        Theme = ThemeSelect.SelectedValue as string ?? "Dark",
        Landscape = SelectedLandscape,
        Accent = ReadAccent(),
        AccentAnimation = AnimationSelect.SelectedValue as string ?? "Static",
        AnimationSpeed = SpeedSlider.Value, AnimationIntensity = StrengthSlider.Value,
        CustomColors = ReadColors(),
        GlowEffect = GlowSelect.SelectedValue as string ?? "None",
        Equalizer = Yes(EqualizerCheck), EqualizerColors = EqualizerCustomRadio.IsChecked == true ? "Custom" : EqualizerArtRadio.IsChecked == true ? "Art" : "Theme",
        EqualizerStart = ReadEqualizerColor(EqualizerStartBox, "left", _app.Settings.EqualizerStart),
        EqualizerEnd = ReadEqualizerColor(EqualizerEndBox, "right", _app.Settings.EqualizerEnd),
        EqualizerLength = (int)Math.Round(EqualizerLengthSlider.Value),
        MonitorId = MonitorSelect.SelectedValue as string ?? "",
        TopOffset = Number(TopBox, "Distance from the top", 0, 1000, _app.Settings.TopOffset),
        HorizontalOffset = Number(HorizontalBox, "Horizontal offset", -4000, 4000, _app.Settings.HorizontalOffset),
        CompactWidth = Number(CompactBox, "Collapsed width", 180, 300, _app.Settings.CompactWidth),
        ExpandedWidth = Number(ExpandedBox, "Opened width", 380, 520, _app.Settings.ExpandedWidth),
        HoverDelayMs = (int)Number(HoverBox, "Hover delay", 100, 2000, _app.Settings.HoverDelayMs),
        CollapseDelayMs = (int)Number(CollapseBox, "Close the preview after", 150, 2500, _app.Settings.CollapseDelayMs),
        ExpandedCloseSeconds = (int)Number(ExpandedCloseBox, "Close the opened island after", 0, 120, _app.Settings.ExpandedCloseSeconds),
        LowBatteryPercent = (int)Number(LowBatteryBox, "Low battery at", 5, 40, _app.Settings.LowBatteryPercent),
        ToggleShortcut = ReadShortcut(HotkeyService.ToggleIsland),
        Hotkeys = Shortcuts.Catalog.ToDictionary(x => x.Action, x => ReadShortcut(x.Action)),
        HoverPreview = Yes(HoverCheck), SuppressFullscreen = Yes(FullscreenCheck), ShowClock = Yes(ClockCheck), Clock24Hour = Clock24Radio.IsChecked == true,
        DictationEnabled = Yes(DictationCheck),
        FullscreenPeek = Yes(PeekCheck), AlwaysPeek = Yes(AlwaysPeekCheck), StayDown = Yes(StayDownCheck),
        ArtTint = Yes(ArtTintCheck), SwipeSkip = Yes(SwipeCheck), MicIndicator = Yes(MicDotCheck),
        LyricsEnabled = Yes(LyricsCheck), WeatherEnabled = Yes(WeatherCheck), WeatherLocations = Picker.Places.ToArray(), WeatherPlaces = Array.Empty<string>(), WeatherHere = Picker.Here, WeatherFahrenheit = FahrenheitRadio.IsChecked == true, ScrollVolume = Yes(ScrollCheck), ClipboardEnabled = Yes(ClipboardCheck),
        ReducedMotion = Yes(MotionCheck), StartWithWindows = Yes(StartupCheck),
        MediaEnabled = Yes(MediaCheck), AudioEnabled = Yes(AudioCheck),
        MusicPlayer = PlayerSelect.SelectedValue as string ?? "auto",
        ShelfEnabled = Yes(ShelfCheck), PersistShelf = Yes(PersistShelfCheck),
        TimersEnabled = Yes(TimersCheck), TimerSound = Yes(TimerSoundCheck),
        FocusWorkMinutes = (int)Number(FocusWorkBox, "Focus session", 1, 120, _app.Settings.FocusWorkMinutes),
        FocusBreakMinutes = (int)Number(FocusBreakBox, "Short break", 1, 120, _app.Settings.FocusBreakMinutes),
        FocusLongBreakMinutes = (int)Number(FocusLongBreakBox, "Long break", 1, 120, _app.Settings.FocusLongBreakMinutes),
        TranslationEnabled = Yes(TranslationCheck), TranslationAuto = Yes(TranslationAutoCheck), TranslationTarget = TranslationTargetSelect.SelectedValue as string ?? "",
        ClipboardImages = Yes(ClipboardImagesCheck), ClipboardFiles = Yes(ClipboardFilesCheck), KeepPinnedClips = Yes(KeepPinnedClipsCheck),
        AskedKeepPins = _app.Settings.AskedKeepPins || Yes(KeepPinnedClipsCheck),
        ControlsEnabled = Yes(ControlsCheck), AudioMixerEnabled = Yes(AudioMixerCheck), AudioSwitchCalls = Yes(AudioSwitchCallsCheck),
        BrightnessEnabled = Yes(BrightnessCheck), BrightnessLinked = Yes(BrightnessLinkedCheck),
        AccessoriesEnabled = Yes(AccessoriesCheck), AccessoryAlerts = Yes(AccessoryAlertsCheck),
        AccessoryLowPercent = (int)Number(AccessoryLowBox, "Accessory reminder level", 5, 40, _app.Settings.AccessoryLowPercent),
        DropEnabled = Yes(DropCheck), DropLocalSend = Yes(DropLocalSendCheck), DropTailscale = Yes(DropTailscaleCheck), DropCopyText = Yes(DropCopyTextCheck),
        DropFolder = ReadDropFolder(), DropName = DropNameBox.Text.Trim(), DropBrowserPort = ReadDropPort(),
        BatteryEnabled = Yes(BatteryCheck), BatteryAlerts = Yes(BatteryAlertsCheck)
    };
    private void PreviewTimerChime_Click(object sender, RoutedEventArgs e) => _app.PlayTimerChime();

    private void SelectPlayer(string player)
    {
        var choices = MusicPlayer.Choices.Select(item => new Choice(item.Id, item.Label)).ToList();
        if (Path.IsPathFullyQualified(player)) choices.Add(new(player, Path.GetFileName(player)));
        PlayerSelect.ItemsSource = choices;
        PlayerSelect.SelectedValue = player;
    }
    private void BrowsePlayer_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "Choose a music player", Filter = "Applications (*.exe)|*.exe" };
        if (picker.ShowDialog(this) != true) return;
        if (AppSettings.NormalizeMusicPlayer(picker.FileName) == "auto")
        {
            ErrorText.Text = "Choose a player installed on a local drive.";
            return;
        }
        ErrorText.Text = "";
        SelectPlayer(picker.FileName);
    }
    private string ReadDropFolder()
    {
        var path = DropFolderBox.Text.Trim();
        if (path.Length > 0 && !Path.IsPathFullyQualified(path)) throw new FieldError(DropFolderBox, "Choose a full path for received files.");
        return path;
    }
    private int ReadDropPort()
    {
        var port = (int)Number(DropPortBox, "Browser port", 1024, 65535, _app.Settings.DropBrowserPort);
        if (port == 53317) throw new FieldError(DropPortBox, "Port 53317 is reserved for LocalSend.");
        return port;
    }
    private void DropFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Receive files in" };
        if (picker.ShowDialog(this) == true) DropFolderBox.Text = picker.FolderName;
    }
    private void ForgetDrop_Click(object sender, RoutedEventArgs e) => _app.Drop.ForgetAll();
    private readonly Dictionary<string, TextBox> _shortcutBoxes = new();

    private void BuildShortcutRows(AppSettings s)
    {
        ShortcutRows.Children.Clear(); _shortcutBoxes.Clear();
        var style = (Style)FindResource("ShortcutBox");
        foreach (var (action, label, keys) in HotkeyService.From(s))
        {
            var box = new TextBox { Text = keys, Style = style };
            box.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, label + " shortcut");
            box.PreviewKeyDown += RecordShortcut;
            // Kora's own shortcuts would swallow the keys while one is being recorded.
            box.GotKeyboardFocus += (_, _) => _app.SuspendShortcuts(true);
            box.LostKeyboardFocus += (_, _) => _app.SuspendShortcuts(false);
            ShortcutRows.Children.Add(new SettingRow { Header = label, Content = box });
            _shortcutBoxes[action] = box;
        }
    }

    private void RecordShortcut(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Tab && modifiers == ModifierKeys.None) return; // keep keyboard navigation working
        e.Handled = true;
        if (modifiers == ModifierKeys.None && key is Key.Back or Key.Delete or Key.Escape) { box.Text = ""; return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        box.Text = Shortcuts.Format(modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Shift), modifiers.HasFlag(ModifierKeys.Windows), new KeyConverter().ConvertToString(key) ?? key.ToString());
    }

    private string ReadShortcut(string action) => _shortcutBoxes.TryGetValue(action, out var box) ? box.Text.Trim() : "";

    private string ReadAccent()
    {
        if (AccentSelect.SelectedValue as string != CustomAccent) return AccentSelect.SelectedValue as string ?? "Mint";
        var hex = AccentHexBox.Text.Trim();
        if (TryColor(hex) is null) throw new FieldError(AccentHexBox, "Custom accent must be a color like #FF5577.");
        return hex;
    }
    /// <summary>Only checked while custom colors are in use; otherwise a half-typed color is just not saved.</summary>
    private string ReadEqualizerColor(TextBox box, string side, string keep)
    {
        var hex = box.Text.Trim();
        if (TryColor(hex) is not null) return hex.ToUpperInvariant();
        if (EqualizerCustomRadio.IsChecked == true && Yes(EqualizerCheck))
            throw new FieldError(box, $"The equalizer's {side} color must be a color like #FF5577.");
        return keep;
    }
    private void EqualizerLength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ShowEqualizerLength();
    private void ShowEqualizerLength()
    {
        if (EqualizerLengthText is null) return; // the slider reports while the window is still being built
        EqualizerLengthText.Text = Math.Round(EqualizerLengthSlider.Value).ToString(CultureInfo.CurrentCulture) + " px";
    }
    private void EqualizerColors_Changed(object sender, RoutedEventArgs e)
    {
        if (EqualizerCustomRow is null) return; // radios report while the window is still being built
        EqualizerCustomRow.Visibility = EqualizerCustomRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
    private void EqualizerHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        var (box, swatch) = sender == EqualizerStartBox ? (EqualizerStartBox, EqualizerStartSwatch) : (EqualizerEndBox, EqualizerEndSwatch);
        if (swatch is null) return;
        swatch.Background = TryColor(box.Text.Trim()) is { } color ? new SolidColorBrush(color) : Brushes.Transparent;
    }
    private void EqualizerSwatch_Click(object sender, RoutedEventArgs e)
    {
        var box = (sender as FrameworkElement)?.Tag as string == "Start" ? EqualizerStartBox : EqualizerEndBox;
        if (PickColor(TryColor(box.Text.Trim())) is { } picked) box.Text = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
    }
    private static Color? TryColor(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#' || !hex.Skip(1).All(Uri.IsHexDigit)) return null;
        return (Color)ColorConverter.ConvertFromString(hex);
    }
    private void Accent_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CustomAccentRow.Visibility = AccentSelect.SelectedValue as string == CustomAccent ? Visibility.Visible : Visibility.Collapsed;
        FollowColorDefaults();
    }
    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GlassNote.Visibility = ThemeSelect.SelectedValue as string == "Glass" ? Visibility.Visible : Visibility.Collapsed;
        if (_glassTintRow is { } row) row.Visibility = GlassNote.Visibility;
        TransparentNote.Visibility = ThemeSelect.SelectedValue as string == "Transparent" ? Visibility.Visible : Visibility.Collapsed;
        FollowColorDefaults();
    }
    internal string SelectedLandscape => Yes(LandscapeCheck) ? LandscapeSelect.SelectedValue as string ?? "Auto" : "Off";
    private void Landscape_Changed(object sender, RoutedEventArgs e) => RefreshPreview();
    private void AccentHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        AccentSwatch.Background = TryColor(AccentHexBox.Text.Trim()) is { } color ? new SolidColorBrush(color) : Brushes.Transparent;
        FollowColorDefaults();
    }
    private void PickAccent_Click(object sender, RoutedEventArgs e)
    {
        if (PickColor(TryColor(AccentHexBox.Text.Trim())) is not { } picked) return;
        AccentSelect.SelectedValue = CustomAccent;
        AccentHexBox.Text = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
    }
    /// <summary>Windows' color picker, starting at <paramref name="current"/>. Null when cancelled. It has no alpha; callers keep theirs.</summary>
    private static Color? PickColor(Color? current)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
        if (current is { } start) dialog.Color = System.Drawing.Color.FromArgb(start.R, start.G, start.B);
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
        return Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
    }

    // ---- Accent animation ----

    /// <summary>The two animation boxes (Appearance and Advanced colors) are one setting.</summary>
    private void Animation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingAnimation || sender is not ComboBox { SelectedValue: string animation } box) return;
        _syncingAnimation = true;
        (box == AnimationSelect ? AnimationSelect2 : AnimationSelect).SelectedValue = animation;
        _syncingAnimation = false;
        ShowAnimationOptions(); RefreshPreview();
    }
    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { ShowAnimationOptions(); RefreshPreview(); }
    private void Preview_Changed(object sender, RoutedEventArgs e) { ShowAnimationOptions(); RefreshPreview(); }
    private void Glow_Changed(object sender, SelectionChangedEventArgs e) => RefreshPreview();

    /// <summary>Speed and strength only mean something for a moving accent; Chroma has no strength.</summary>
    private void ShowAnimationOptions()
    {
        // Sliders report their first value while the window is still being built.
        if (AnimationRow is null || SpeedText is null || StrengthText is null) return;
        var animation = AnimationSelect.SelectedValue as string ?? "Static";
        SpeedRow.IsEnabled = animation != "Static";
        StrengthRow.IsEnabled = animation is not ("Static" or "Chroma");
        SpeedText.Text = SpeedSlider.Value.ToString("0.##", CultureInfo.CurrentCulture) + "×";
        StrengthText.Text = (StrengthSlider.Value * 100).ToString("0", CultureInfo.CurrentCulture) + "%";
        AnimationRow.Note = animation != "Static" && Yes(MotionCheck) ? "Reduce motion is on, so the accent stays still." : "";
    }

    // ---- Previews ----

    /// <summary>The form as it would look, without throwing on half-typed colors: those are just left out.</summary>
    private AppSettings PreviewSettings()
    {
        string accent = AccentSelect.SelectedValue as string == CustomAccent
            ? TryColor(AccentHexBox.Text.Trim()) is not null ? AccentHexBox.Text.Trim().ToUpperInvariant() : _app.Settings.Accent
            : AccentSelect.SelectedValue as string ?? "Mint";
        var colors = new Dictionary<string, string>();
        foreach (var (name, box) in _colorBoxes)
            if (Palette.Clean(box.Text) is { } color && _colorDefaults.GetValueOrDefault(name) != color) colors[name] = color;
        return _app.Settings with
        {
            Theme = ThemeSelect.SelectedValue as string ?? "Dark", Accent = accent,
            Landscape = SelectedLandscape,
            AccentAnimation = AnimationSelect.SelectedValue as string ?? "Static",
            AnimationSpeed = SpeedSlider.Value, AnimationIntensity = StrengthSlider.Value,
            ReducedMotion = Yes(MotionCheck), CustomColors = colors, GlowEffect = GlowSelect.SelectedValue as string ?? "None",
        };
    }

    private void RefreshPreview()
    {
        if (_populating || _colorBoxes.Count == 0) return;
        var settings = PreviewSettings();
        bool landscape = settings.Landscape != "Off";
        LandscapeRow.Visibility = landscape ? Visibility.Visible : Visibility.Collapsed;
        BrandLake.Visibility = landscape ? Visibility.Visible : Visibility.Collapsed;
        BrandPill.Visibility = landscape ? Visibility.Collapsed : Visibility.Visible;
        if (landscape) BrandLake.Background = IslandLandscape.Artwork(IslandLandscape.IsNight(settings.Landscape, DateTime.Now.Hour));
        AppearancePreview.Show(settings); ColorsPreview.Show(settings);
    }

    // ---- Advanced colors ----

    private static readonly (string Name, string Label, string Hint)[] ColorLabels =
    {
        ("IslandBackground", "Background", "The island's base color, and this window."),
        ("GlassTint", "Glass tint", "Color mixed into the Liquid Glass backdrop. A lower alpha gives a lighter tint."),
        ("Surface", "Cards", "Album art, panels and these cards."),
        ("SurfaceHover", "Hover", "Buttons and rows under the pointer."),
        ("Stroke", "Outline", "The island's edge and the lines between rows."),
        ("Text", "Text", "Titles, the clock and the song."),
        ("Muted", "Secondary text", "Descriptions, times and icons."),
        ("OnAccent", "Text on the accent", "Button text and switch knobs. Starts black or white, whichever reads better."),
    };
    private readonly Dictionary<string, TextBox> _colorBoxes = new();
    private SettingRow? _glassTintRow;
    /// <summary>The colors the boxes start from for the form's current surface and accent.</summary>
    private Dictionary<string, string> _colorDefaults = new();
    /// <summary>Boxes you changed. They keep their color when the surface or accent changes; the others follow it.</summary>
    private readonly HashSet<string> _colorEdited = new();
    /// <summary>A box is being filled from code, not typed in.</summary>
    private bool _settingColor;

    private void SetColorBox(string name, string color)
    {
        _settingColor = true;
        _colorBoxes[name].Text = color;
        _settingColor = false;
    }

    private void BuildColorRows()
    {
        foreach (var (name, label, hint) in ColorLabels)
        {
            var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            var pick = new Button { Content = swatch, Padding = new Thickness(5), MinWidth = 0, ToolTip = "Pick a color" };
            pick.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Pick the " + label.ToLowerInvariant() + " color");
            var box = new TextBox { Width = 112, MaxLength = 9, Margin = new Thickness(8, 0, 0, 0), ToolTip = "#RRGGBB, or #AARRGGBB to see through" };
            box.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, label + " color");
            var reset = new Button { Content = "", FontFamily = (FontFamily)FindResource("Glyphs"), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Back to the surface's color" };
            reset.SetResourceReference(StyleProperty, "QuietButton");
            reset.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Reset the " + label.ToLowerInvariant() + " color");
            box.TextChanged += (_, _) =>
            {
                swatch.Background = Palette.Clean(box.Text) is { } color ? new SolidColorBrush(ThemeManager.Parse(color)) : Brushes.Transparent;
                // Typing the surface's own color back counts as undoing the change.
                if (!_settingColor && Palette.Clean(box.Text) == _colorDefaults.GetValueOrDefault(name)) _colorEdited.Remove(name);
                else if (!_settingColor) _colorEdited.Add(name);
                reset.Visibility = _colorEdited.Contains(name) ? Visibility.Visible : Visibility.Hidden;
                RefreshPreview();
            };
            pick.Click += (_, _) =>
            {
                var current = Palette.Clean(box.Text) is { } hex ? ThemeManager.Parse(hex) : (Color?)null;
                if (PickColor(current) is not { } picked) return;
                // The picker has no alpha: a see-through color stays as see-through.
                box.Text = current is { A: < 255 } seeThrough ? $"#{seeThrough.A:X2}{picked.R:X2}{picked.G:X2}{picked.B:X2}" : $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
            };
            reset.Click += (_, _) => { _colorEdited.Remove(name); SetColorBox(name, _colorDefaults.GetValueOrDefault(name, "")); };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(pick); controls.Children.Add(box); controls.Children.Add(reset);
            var row = new SettingRow { Header = label, Description = hint, Content = controls };
            if (name == "GlassTint")
            {
                _glassTintRow = row;
                row.Visibility = Visibility.Collapsed;
            }
            ColorRows.Children.Add(row);
            _colorBoxes[name] = box;
        }
    }

    private static Dictionary<string, string> ColorDefaults(AppSettings s) =>
        Palette.Resolve(s with { CustomColors = new() }, s.Theme == "Glass" && ThemeManager.TransparencyEnabled());

    /// <summary>A new surface or accent brings new starting colors. Boxes you haven't changed follow; yours stay.</summary>
    private void FollowColorDefaults()
    {
        if (_populating || _colorBoxes.Count == 0) return;
        _colorDefaults = ColorDefaults(PreviewSettings());
        foreach (var name in _colorBoxes.Keys) if (!_colorEdited.Contains(name)) SetColorBox(name, _colorDefaults[name]);
        RefreshPreview();
    }

    /// <summary>Only colors that differ from the surface's own are saved, so a new theme can still bring its colors.</summary>
    private Dictionary<string, string> ReadColors()
    {
        var colors = new Dictionary<string, string>();
        foreach (var (name, label, _) in ColorLabels)
        {
            var text = _colorBoxes[name].Text.Trim();
            if (text.Length == 0) continue;
            var color = Palette.Clean(text) ?? throw new FieldError(_colorBoxes[name], $"{label} must be a color like #1B1D23, or #801B1D23 to see through it.");
            if (color != _colorDefaults.GetValueOrDefault(name)) colors[name] = color;
        }
        return colors;
    }

    private void ResetColors_Click(object sender, RoutedEventArgs e)
    {
        _colorEdited.Clear();
        foreach (var name in _colorBoxes.Keys) SetColorBox(name, _colorDefaults.GetValueOrDefault(name, ""));
    }
    private async Task<bool> SaveAsync()
    {
        ErrorText.Text = ""; SaveButton.IsEnabled = false;
        try
        {
            var error = await _app.SaveSettingsAsync(ReadForm());
            if (error is not null) { ErrorText.Text = error; return false; }
            return true;
        }
        catch (FieldError error)
        {
            // The box may be on a page that isn't showing, such as Advanced behavior.
            if (_islandPages.FirstOrDefault(p => p.Value.Section.IsAncestorOf(error.Field)).Key is { } page) ShowPage(page);
            error.Field.Focus();
            ErrorText.Text = error.Message; return false;
        }
        catch (FormatException error) { ErrorText.Text = error.Message; return false; }
        catch (Exception error) { AppLog.Write("Settings.Apply", error); ErrorText.Text = "The changes could not be applied. See the local log for the error code."; return false; }
        // A save that fails part way may already have switched the theme, and this window stays open.
        finally { SaveButton.IsEnabled = true; ApplyBackground(); }
    }
    private async void Save_Click(object sender, RoutedEventArgs e) { if (await SaveAsync()) Close(); }
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        await _app.GuardAsync(async () =>
        {
            _app.Audio.SetEnabled(false); _app.Audio.SetEnabled(_app.Settings.AudioEnabled);
            await _app.Media.SetEnabledAsync(false); await _app.Media.SetEnabledAsync(_app.Settings.MediaEnabled);
            _app.Battery.Refresh();
        });
    }
    private void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.DataDirectory);
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true };
            start.ArgumentList.Add(AppLog.DataDirectory); Process.Start(start);
        }
        catch (Exception error) { AppLog.Write("Settings.DataFolder", error); ErrorText.Text = "The local data folder could not be opened."; }
    }
    private void Reset_Click(object sender, RoutedEventArgs e)
    { Populate(new AppSettings()); ErrorText.Text = "Defaults loaded. Save to apply them. Your shelf and notes are not deleted."; }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    /// <summary>A link or a drill-in row: its Tag names the page.</summary>
    private void PageLink_Click(object sender, RoutedEventArgs e)
    {
        var link = ((sender as FrameworkContentElement)?.Tag ?? (sender as FrameworkElement)?.Tag) as string;
        if (link is not null) ShowPage(link);
    }
    private void Back_Click(object sender, RoutedEventArgs e) { if (_parentPage is { } up) ShowPage(up); }

    /// <summary>
    /// With Kora's own title bar a maximized window reaches past the work area by the frame Windows hides;
    /// pad the content back in by exactly that much.
    /// </summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        Root.Margin = default;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (WindowState != WindowState.Maximized || hwnd == IntPtr.Zero) return;
        var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>(), Device = "" };
        if (!Native.GetWindowRect(hwnd, out var window) || !Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, Native.MonitorDefaultToNearest), ref info)) return;
        double scale = Math.Max(96, Native.GetDpiForWindow(hwnd)) / 96.0;
        var work = info.Work;
        Root.Margin = new Thickness(Math.Max(0, work.Left - window.Left) / scale, Math.Max(0, work.Top - window.Top) / scale,
            Math.Max(0, window.Right - work.Right) / scale, Math.Max(0, window.Bottom - work.Bottom) / scale);
    }
    private void Window_Closed(object? sender, EventArgs e)
    {
        _app.Dictation.Changed -= OnDictationChanged;
        _app.Dictation.EngineEvent -= OnEngineEvent;
        _app.TranslatorChanged -= ShowTranslator;
        _app.SuspendShortcuts(false);
        AppearancePreview.Stop(); ColorsPreview.Stop();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        // The first page is checked while the window is still being built.
        if (_islandPages is null || _navigating || sender is not RadioButton { Tag: string page }) return;
        ShowPage(page);
    }

    /// <summary>On a deeper page its sidebar item is already checked, so only a click can take it back up.</summary>
    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string page } && _parentPage == page) ShowPage(page);
    }

    /// <summary>
    /// Opens a page by its tag, such as <c>VoiceModels</c> for first-run model picking or <c>AppearanceColors</c>.
    /// A deeper page keeps its parent lit in the sidebar and shows the way back above its title.
    /// </summary>
    public void ShowPage(string page)
    {
        _islandPages.TryGetValue(page, out var island);
        if (Nav(island?.Parent ?? page) is { IsChecked: false } nav) { _navigating = true; nav.IsChecked = true; _navigating = false; }
        ErrorText.Text = "";
        _parentPage = island?.Parent;
        BackButton.Visibility = _parentPage is null ? Visibility.Collapsed : Visibility.Visible;
        BackText.Text = _parentPage is null ? "" : _islandPages[_parentPage].Title;
        if (island is not null)
        {
            foreach (var other in _islandPages.Values) other.Section.Visibility = other == island ? Visibility.Visible : Visibility.Collapsed;
            IslandScroller.Visibility = Visibility.Visible; VoiceScroller.Visibility = Visibility.Collapsed;
            PageTitle.Text = island.Title; PageSubtitle.Text = island.Subtitle;
            FooterHint.Text = ""; SaveButton.IsDefault = true; _currentVoice = null;
            IslandScroller.ScrollToTop();
            FadeIn(IslandPages);
            return;
        }
        var voice = VoicePageFor(page);
        _currentVoice = voice;
        VoiceHost.Content = voice;
        IslandScroller.Visibility = Visibility.Collapsed; VoiceScroller.Visibility = Visibility.Visible;
        PageTitle.Text = voice.Title; PageSubtitle.Text = voice.Subtitle;
        FooterHint.Text = "Voice settings apply as you change them. Save changes covers the Island pages.";
        // Enter in a voice text box must not save the Island pages.
        SaveButton.IsDefault = false;
        VoiceScroller.ScrollToTop();
        FadeIn(VoiceHost);
        _ = voice.ReloadAsync();
    }

    private RadioButton? Nav(string page) => page switch
    {
        "Appearance" => NavAppearance, "Behavior" => NavBehavior, "Shortcuts" => NavShortcuts, "Modules" => NavModules, "Weather" => NavWeather,
        "VoiceGeneral" => NavVoiceGeneral, "VoiceModels" => NavVoiceModels, "VoiceOutput" => NavVoiceOutput,
        "VoiceDebug" => NavVoiceDebug, "VoiceAbout" => NavVoiceAbout, _ => null
    };

    /// <summary>A new page rises into place, like the island's own tabs; instant with reduced motion.</summary>
    private void FadeIn(UIElement page)
    {
        if (_app.Settings.ReducedMotion || !SystemParameters.ClientAreaAnimation) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var shift = new TranslateTransform();
        page.RenderTransform = shift;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private VoicePage VoicePageFor(string tag)
    {
        if (_voicePages.TryGetValue(tag, out var existing)) return existing;
        VoicePage page = tag switch
        {
            "VoiceModels" => new VoiceModelsPage(),
            "VoiceOutput" => new VoiceOutputPage(),
            "VoiceDebug" => new VoiceDebugPage(),
            "VoiceAbout" => new VoiceAboutPage(),
            _ => new VoiceGeneralPage(),
        };
        page.Attach(_app, message => ErrorText.Text = message);
        if (page is VoiceAboutPage about) about.DebugModeChanged += on => NavVoiceDebug.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        return _voicePages[tag] = page;
    }

    private async Task RefreshDebugNavAsync()
    {
        if (!_app.Dictation.Connected) return;
        try { NavVoiceDebug.Visibility = (await _app.Dictation.Api.SettingsAsync()).DebugMode ? Visibility.Visible : Visibility.Collapsed; }
        catch (VoiceEngineException) { /* The page shows the engine's state when opened. */ }
    }

    /// <summary>The engine connecting or leaving changes what every voice page can show.</summary>
    private void OnDictationChanged()
    {
        DictationRow.Note = _app.Dictation.Status;
        if (_app.Dictation.Connected == _engineConnected) return;
        _engineConnected = _app.Dictation.Connected;
        _ = RefreshDebugNavAsync();
        if (_currentVoice is not null) _ = _currentVoice.ReloadAsync();
    }

    private void OnEngineEvent(string name, System.Text.Json.JsonElement payload)
    {
        foreach (var page in _voicePages.Values) page.OnEngineEvent(name, payload);
    }
}
