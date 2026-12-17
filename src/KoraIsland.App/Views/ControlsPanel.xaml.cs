using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>The Sound, Displays, and Devices controls hosted by the island.</summary>
internal sealed class ControlsPanel : UserControl
{
    private readonly AppController _app;
    private readonly StackPanel _content = new();
    private readonly System.Collections.Generic.Dictionary<string, (ProgressBar Meter, Button Mute, Slider Volume)> _mixerRows = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshing;
    public ControlsPanel(AppController app)
    {
        _app = app;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _content };
        Refresh();
    }

    public void Refresh()
    {
        _app.UpdateControlsVisibility();
        if (FocusedSlider()) return;
        _refreshing = true;
        _mixerRows.Clear();
        _content.Children.Clear();
        if (_app.Settings.AudioEnabled) AddSound();
        if (_app.Settings.BrightnessEnabled) AddDisplays();
        if (_app.Settings.AccessoriesEnabled) AddDevices();
        if (_content.Children.Count == 0) _content.Children.Add(new TextBlock { Text = "Turn on a Controls feature in Settings.", Margin = new Thickness(14), Opacity = 0.7 });
        _refreshing = false;
    }

    public void UpdateMixer()
    {
        var apps = _app.Mixer.Apps;
        if (!_app.Settings.AudioMixerEnabled || !_app.Settings.AudioEnabled || !_app.Audio.Current.Available) return;
        if (apps.Count != _mixerRows.Count || apps.Any(a => !_mixerRows.ContainsKey(a.Key))) { Refresh(); return; }
        _refreshing = true;
        foreach (var app in apps)
        {
            if (!_mixerRows.TryGetValue(app.Key, out var row)) continue;
            row.Meter.Value = Math.Clamp(app.Peak, 0, 1);
            row.Mute.Tag = app;
            row.Mute.Content = app.Muted ? "Unmute" : "Mute";
            if (!row.Volume.IsMouseCaptureWithin && Keyboard.FocusedElement != row.Volume)
                row.Volume.Value = Math.Clamp(app.Volume * 100, 0, 100);
        }
        _refreshing = false;
    }

    private bool FocusedSlider() => Keyboard.FocusedElement is TextBox || Descendants(_content).OfType<Slider>().Any(s => s.IsMouseCaptureWithin) ||
        Descendants(_content).OfType<ComboBox>().Any(c => c.IsDropDownOpen);
    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        yield return parent;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }
    private void AddSound()
    {
        Header("Sound");
        var snapshot = _app.Audio.Current;
        if (!snapshot.Available) { AddNote(snapshot.Status); return; }
        AddPicker("Output", snapshot.Outputs, snapshot.OutputId, id => _app.Audio.SetDefault(id, _app.Settings.AudioSwitchCalls), true);
        var calls = new CheckBox { Content = "Also for calls", IsChecked = _app.Settings.AudioSwitchCalls, Margin = new Thickness(86, 0, 8, 5) };
        calls.Checked += (_, _) => { if (!_refreshing) _app.SetAudioSwitchCalls(true); };
        calls.Unchecked += (_, _) => { if (!_refreshing) _app.SetAudioSwitchCalls(false); };
        _content.Children.Add(calls);
        AddLevel("Master", snapshot.Volume, "Output volume", value => _app.Audio.SetVolume(value));
        AddButton(snapshot.Muted ? "Unmute output" : "Mute output", _app.Audio.ToggleMute);
        AddPicker("Input", snapshot.Inputs, snapshot.InputId, id => _app.Audio.SetDefaultInput(id), false);
        if (snapshot.Inputs.Count > 0)
        {
            AddLevel("Microphone", snapshot.InputVolume, "Microphone level", value => _app.Audio.SetInputVolume(value));
            AddButton(SoundControlService.MicMuted() == true ? "Unmute microphone" : "Mute microphone",
                () => SoundControlService.SetMicMuted(SoundControlService.MicMuted() != true));
            var note = new TextBlock { Margin = new Thickness(12, 3, 12, 8), FontSize = 10, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
            note.Inlines.Add("Kora Voice uses its own microphone setting. ");
            var voiceSettings = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Voice settings"));
            voiceSettings.Click += (_, e) => { e.Handled = true; _app.OpenSettings("VoiceGeneral"); };
            note.Inlines.Add(voiceSettings);
            _content.Children.Add(note);
        }
        if (!_app.Settings.AudioMixerEnabled) return;
        Header("Apps");
        foreach (var app in _app.Mixer.Apps)
        {
            var row = new StackPanel { Margin = new Thickness(8, 3, 8, 5) };
            var line = new DockPanel();
            var mute = new Button { Tag = app, Content = app.Muted ? "Unmute" : "Mute", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(6, 0, 0, 0) };
            mute.Click += (_, _) => { if (mute.Tag is AudioApp current) _app.Mixer.SetMute(current, !current.Muted); };
            DockPanel.SetDock(mute, Dock.Right); line.Children.Add(mute);
            line.Children.Add(AppIcon(app));
            line.Children.Add(new TextBlock { Text = app.Name, ToolTip = app.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(line);
            if (app.Mixed) row.Children.Add(new TextBlock { Text = "Mixed volume · showing the highest level", FontSize = 10, Opacity = 0.65 });
            if (app.OtherDevice is { } other) row.Children.Add(new TextBlock { Text = "On " + (snapshot.Outputs.Concat(snapshot.Inputs).FirstOrDefault(d => d.Id == other)?.Name ?? "another device"), FontSize = 10, Opacity = 0.65 });
            var meter = new ProgressBar { Minimum = 0, Maximum = 1, Value = Math.Clamp(app.Peak, 0, 1), Height = 3, Margin = new Thickness(0, 4, 0, 1) };
            AutomationProperties.SetName(meter, app.Name + " audio level"); row.Children.Add(meter);
            var volume = LevelSlider(app.Volume * 100, app.Name + " volume", value => _app.Mixer.SetVolume(app, (float)(value / 100)));
            row.Children.Add(volume);
            _mixerRows[app.Key] = (meter, mute, volume);
            _content.Children.Add(row);
        }
        if (_app.Mixer.Apps.Count == 0) AddNote("Apps appear here while they are playing audio.");
    }

    private void AddDisplays()
    {
        Header("Displays");
        var header = new DockPanel { Margin = new Thickness(8, 0, 8, 6) };
        var refresh = new Button { Content = "Refresh", Padding = new Thickness(8, 2, 8, 2) };
        refresh.Click += async (_, _) => await _app.Brightness.RefreshAsync(force: true);
        DockPanel.SetDock(refresh, Dock.Right); header.Children.Add(refresh);
        int controllableCount = _app.Brightness.Displays.Count(d => d.Range is not null);
        if (controllableCount > 1)
        {
            var linked = new CheckBox { Content = "Link screens", IsChecked = _app.Settings.BrightnessLinked, VerticalAlignment = VerticalAlignment.Center };
            linked.Checked += (_, _) => _app.SetBrightnessLinked(true); linked.Unchecked += (_, _) => _app.SetBrightnessLinked(false);
            header.Children.Add(linked);
        }
        _content.Children.Add(header);
        if (controllableCount > 1) AddNote("Linked screens use the same percentage; panels may look different at the same level.");
        if (!string.IsNullOrWhiteSpace(_app.Brightness.Status)) AddNote(_app.Brightness.Status);
        foreach (var display in _app.Brightness.Displays)
        {
            var row = new StackPanel { Margin = new Thickness(8, 3, 8, 5) };
            var heading = new DockPanel();
            var identify = new Button { Content = "Identify", Padding = new Thickness(6, 1, 6, 1) };
            identify.Click += (_, _) => DisplayIdentifyWindow.Show(display);
            DockPanel.SetDock(identify, Dock.Right); heading.Children.Add(identify);
            heading.Children.Add(new TextBlock { Text = display.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(heading);
            if (display.Percent is { } percent)
                row.Children.Add(LevelSlider(percent, display.Name + " brightness", value => _app.Brightness.Set(display.Id, (int)value, _app.Settings.BrightnessLinked)));
            if (display.Problem is { } problem) row.Children.Add(new TextBlock { Text = problem, FontSize = 10, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
            _content.Children.Add(row);
        }
        if (_app.Brightness.Displays.Count == 0)
            AddNote(string.IsNullOrWhiteSpace(_app.Brightness.Status) ? "Reading displays…" : _app.Brightness.Status);
    }

    private void AddDevices()
    {
        Header("Devices");
        var hiddenDevices = _app.Accessories.Devices.Where(d => _app.Settings.HiddenAccessories.Contains(d.Id, StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var device in _app.Accessories.Devices)
        {
            if (_app.Settings.HiddenAccessories.Contains(device.Id, StringComparer.OrdinalIgnoreCase)) continue;
            var row = new StackPanel { Margin = new Thickness(8, 4, 8, 6) };
            var name = _app.Settings.AccessoryNames.TryGetValue(device.Id, out var custom) ? custom : device.Name;
            var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            heading.Children.Add(new TextBlock { Text = AccessoryIcon(device.Kind), Width = 20, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            heading.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(heading);
            var detail = device.Percent is { } percent ? percent + "%" + (device.Charging == true ? "  ⚡" : "") : "Battery not reported";
            detail += device.Connected ? " · connected" : " · last seen";
            if (!device.Connected && device.ReadAtUtc is { } readAt)
            {
                var age = DateTimeOffset.UtcNow - readAt;
                detail += age.TotalMinutes < 1 ? " just now" : $" {Math.Max(1, (int)age.TotalMinutes)} min ago";
            }
            row.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = device.Connected ? 0.75 : 0.45 });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            var rename = new TextBox { Text = name, Width = 180, Padding = new Thickness(5, 2, 5, 2) };
            AutomationProperties.SetName(rename, "Rename " + name);
            var save = new Button { Content = "Save name", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1) };
            save.Click += (_, _) => _app.RenameAccessory(device.Id, rename.Text);
            var hide = new Button { Content = "Hide", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 1) };
            hide.Click += (_, _) => _app.SetAccessoryHidden(device.Id, true);
            actions.Children.Add(rename); actions.Children.Add(save); actions.Children.Add(hide); row.Children.Add(actions);
            _content.Children.Add(row);
        }
        if (_app.Accessories.Devices.All(d => _app.Settings.HiddenAccessories.Contains(d.Id, StringComparer.OrdinalIgnoreCase)))
            AddNote("No visible accessories. Hidden devices can be restored in Settings.");
        if (hiddenDevices.Length > 0)
        {
            var show = new Button { Content = "Show hidden devices", Margin = new Thickness(8, 2, 8, 6), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left };
            show.Click += (_, _) =>
            {
                foreach (var hidden in hiddenDevices) _app.SetAccessoryHidden(hidden.Id, false);
            };
            _content.Children.Add(show);
        }
        AddNote($"Low battery reminder at {_app.Settings.AccessoryLowPercent}%.");
    }

    private void AddPicker(string label, System.Collections.Generic.IReadOnlyList<AudioEndpoint> devices, string? selected,
        Action<string> choose, bool favorite)
    {
        if (devices.Count == 0)
        {
            AddNote($"No {label.ToLowerInvariant()} devices available");
            return;
        }
        var row = new DockPanel { Margin = new Thickness(8, 2, 8, 4) };
        row.Children.Add(new TextBlock { Text = label, Width = 78, VerticalAlignment = VerticalAlignment.Center });
        var picker = new ComboBox { ItemsSource = devices, DisplayMemberPath = nameof(AudioEndpoint.Name), SelectedValuePath = nameof(AudioEndpoint.Id), SelectedValue = selected,
            MinWidth = 0 };
        AutomationProperties.SetName(picker, label + " device");
        picker.SelectionChanged += (_, _) => { if (!_refreshing && picker.SelectedValue is string id) choose(id); };
        if (favorite && picker.SelectedValue is string current)
        {
            bool starred = _app.Settings.FavoriteOutputs.Contains(current, StringComparer.OrdinalIgnoreCase);
            var star = new Button { Content = starred ? "★" : "☆", ToolTip = "Favorite output", Padding = new Thickness(5, 1, 5, 1), Width = 32, Margin = new Thickness(6, 0, 0, 0) };
            AutomationProperties.SetName(star, starred ? "Remove from favorite outputs" : "Add to favorite outputs");
            DockPanel.SetDock(star, Dock.Right);
            star.Click += (_, _) => _app.ToggleFavoriteOutput(current); row.Children.Add(star);
        }
        row.Children.Add(picker);
        _content.Children.Add(row);
    }

    private void AddLevel(string label, double value, string automation, Action<double> change)
    {
        var row = new StackPanel { Margin = new Thickness(8, 3, 8, 6) };
        row.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
        row.Children.Add(LevelSlider(value, automation, change));
        _content.Children.Add(row);
    }
    private Slider LevelSlider(double value, string automation, Action<double> change)
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = Math.Clamp(value, 0, 100), TickFrequency = 2, SmallChange = 2,
            IsMoveToPointEnabled = true, Margin = new Thickness(0, 1, 0, 0) };
        AutomationProperties.SetName(slider, automation);
        slider.ValueChanged += (_, e) => { if (!_refreshing) change(e.NewValue); };
        return slider;
    }
    private void Header(string text) => _content.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), Margin = new Thickness(8, 8, 8, 4), FontSize = 11, FontWeight = FontWeights.SemiBold, Opacity = 0.75 });
    private void AddNote(string text)
    {
        var note = new TextBlock { Text = text, Margin = new Thickness(8, 3, 8, 8), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(ForegroundProperty, "Muted"); _content.Children.Add(note);
    }
    private void AddButton(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(8, 2, 8, 5), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 3, 8, 3) };
        button.Click += (_, _) => action(); _content.Children.Add(button);
    }

    private static FrameworkElement AppIcon(AudioApp app)
    {
        if (!app.IsSystem && !string.IsNullOrWhiteSpace(app.ExePath) && File.Exists(app.ExePath))
        {
            try
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(app.ExePath);
                if (icon is not null)
                {
                    var image = new Image
                    {
                        Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(20, 20)),
                        Width = 20, Height = 20, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
                    };
                    return image;
                }
            }
            catch { }
        }
        return new TextBlock
        {
            Text = app.IsSystem ? "♫" : "◉", Width = 20, Height = 20, Margin = new Thickness(0, 0, 6, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static string AccessoryIcon(AccessoryKind kind) => kind switch
    {
        AccessoryKind.Headphones => "♫",
        AccessoryKind.Mouse => "◉",
        AccessoryKind.Keyboard => "⌨",
        AccessoryKind.Controller => "▣",
        _ => "•"
    };
}

internal sealed class DisplayIdentifyWindow : Window
{
    private readonly DisplayBrightness _display;
    private DisplayIdentifyWindow(DisplayBrightness display)
    {
        _display = display;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false;
        Topmost = true; Width = 300; Height = 86; Content = new Border
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 18, 24, 32)),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(18), Child = new TextBlock
            { Text = display.Name, FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center }
        };
        Loaded += (_, _) => Place();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Close(), Dispatcher);
        timer.Start(); Closed += (_, _) => timer.Stop();
    }
    public static void Show(DisplayBrightness display) => new DisplayIdentifyWindow(display).Show();
    private void Place()
    {
        var monitor = MonitorTopology.Read().FirstOrDefault(m => string.Equals(m.Id, _display.Id, StringComparison.OrdinalIgnoreCase));
        if (monitor is null) { Close(); return; }
        var hwnd = new WindowInteropHelper(this).Handle;
        long style = Native.GetWindowLongPtr(hwnd, Native.GwlExStyle).ToInt64();
        Native.SetWindowLongPtr(hwnd, Native.GwlExStyle, new IntPtr(style | Native.WsExToolWindow | Native.WsExNoActivate | 0x20));
        uint dpi = 96;
        try { if (Native.GetDpiForMonitor(monitor.Handle, 0, out var x, out _) == 0) dpi = x; } catch { }
        int scale(int value) => (int)Math.Round(value * dpi / 96.0);
        int width = scale(300), height = scale(86);
        int xPos = _display.Bounds.Left + (_display.Bounds.Width - width) / 2;
        int yPos = _display.Bounds.Top + (_display.Bounds.Height - height) / 2;
        Native.SetWindowPos(hwnd, Native.HwndTopmost, xPos, yPos, width, height, Native.SwpNoActivate);
    }
}
