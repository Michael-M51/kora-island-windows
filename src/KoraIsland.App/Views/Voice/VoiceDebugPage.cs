using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>Troubleshooting: logging, paste timing, recording buffers and a live log. Shown while debug mode is on.</summary>
internal sealed class VoiceDebugPage : VoicePage
{
    private const int LogLines = 300;
    private readonly ObservableCollection<string> _log = new();
    private ComboBox _level = null!, _lidMic = null!;
    private Slider _threshold = null!, _pasteDelay = null!, _pasteAfter = null!, _buffer = null!;
    private CheckBox _reliable = null!;
    private Panel _lidRow = null!;

    public override string Title => "Debug";
    public override string Subtitle => "Settings for tracking down problems. Most people never need these.";

    protected override void Build()
    {
        var f = Form;
        f.Section("Logging");
        _level = f.Choice("Log detail", id => Apply("set_log_level", new { level = id }), "More detail makes the log larger. Transcripts are never written at Info or above.");
        _level.ItemsSource = VoiceForm.Options(("error", "Errors only"), ("warn", "Warnings"), ("info", "Info"), ("debug", "Debug"), ("trace", "Everything")).ToList();
        f.Button("Open log folder", () => Apply("open_log_dir"), f.Buttons("Log folder"));

        f.Section("Text");
        _threshold = f.Slider("Word correction strictness", 0, 1, 0.05, v => $"{v:0.00}",
            v => Apply("change_word_correction_threshold_setting", new { threshold = Math.Round(v, 2) }),
            "How close a heard word must be to one of your words to be corrected. Lower corrects more.");

        f.Section("Pasting");
        _pasteDelay = f.Slider("Wait before pasting", 10, 500, 10, v => $"{v:0} ms", v => Apply("change_paste_delay_ms_setting", new { ms = (long)v }));
        _pasteAfter = f.Slider("Wait after pasting", 10, 500, 10, v => $"{v:0} ms", v => Apply("change_paste_delay_after_ms_setting", new { ms = (long)v }),
            "Before the clipboard is put back. Raise it if an app sometimes pastes the old clipboard.");
        _reliable = f.Toggle("Put the clipboard back only after the app has read it", on => Apply("change_reliable_paste_setting", new { enabled = on }), "Beta.");

        f.Section("Recording");
        _buffer = f.Slider("Keep recording after you stop", 0, 1500, 50, v => $"{v:0} ms", v => Apply("change_extra_recording_buffer_setting", new { ms = (long)v }),
            "So the last word isn't cut off.");
        var lid = f.Group();
        _lidRow = lid.Panel;
        _lidRow.Visibility = Visibility.Collapsed;
        _lidMic = lid.Choice("Microphone with the lid closed", id => Apply("set_clamshell_microphone", new { deviceName = id }),
            "Used instead of the built-in microphone while the laptop is closed and docked.");

        f.Section("Live log");
        var list = new ListBox { ItemsSource = _log, Height = 240, FontFamily = new FontFamily("Consolas"), FontSize = 11, Padding = new Thickness(4) };
        list.SetResourceReference(BackgroundProperty, "IslandBackground");
        list.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Live log");
        list.ItemContainerStyle = new Style(typeof(ListBoxItem)) { Setters = { new Setter(MarginProperty, new Thickness(6, 1, 6, 1)) } };
        var clear = new Button { Content = "Clear", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        clear.Click += (_, _) => _log.Clear();
        var log = new StackPanel();
        log.Children.Add(new Border { Child = list, CornerRadius = new CornerRadius(8), ClipToBounds = true });
        log.Children.Add(clear);
        f.Row("Engine log", log, "The newest lines from Kora Voice, as they're written.", stacked: true);
    }

    protected override async Task FillAsync()
    {
        var s = Settings;
        _level.SelectedValue = s.LogLevel;
        VoiceForm.Quiet(_threshold, Math.Clamp(s.WordCorrectionThreshold, 0, 1));
        VoiceForm.Quiet(_pasteDelay, Math.Clamp(s.PasteDelayMs, 10, 500));
        VoiceForm.Quiet(_pasteAfter, Math.Clamp(s.PasteDelayAfterMs, 10, 500));
        _reliable.IsChecked = s.ReliablePaste;
        VoiceForm.Quiet(_buffer, Math.Clamp(s.ExtraRecordingBufferMs, 0, 1500));
        bool laptop = await TryAsync(async () => (object)await Api.FlagAsync("is_laptop")) is true;
        _lidRow.Visibility = laptop ? Visibility.Visible : Visibility.Collapsed;
        if (laptop)
        {
            var microphones = await TryAsync(Api.MicrophonesAsync) ?? new();
            _lidMic.ItemsSource = new[] { new Option("Default", "Windows default") }.Concat(microphones.Select(m => new Option(m.Name, m.Name))).ToList();
            _lidMic.SelectedValue = s.ClamshellMicrophone ?? "Default";
        }
    }

    public override void OnEngineEvent(string name, JsonElement payload)
    {
        if (name != "log://log" || payload.ValueKind != JsonValueKind.Object) return;
        string message = payload.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        int level = payload.TryGetProperty("level", out var l) && l.TryGetInt32(out var n) ? n : 0;
        string tag = level switch { 1 => "TRACE", 2 => "DEBUG", 3 => "INFO ", 4 => "WARN ", 5 => "ERROR", _ => "     " };
        _log.Add($"{DateTime.Now:HH:mm:ss} {tag} {message}");
        while (_log.Count > LogLines) _log.RemoveAt(0);
    }
}
