using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KoraIsland.App.Services;

namespace KoraIsland.App.Views.Voice;

/// <summary>Versions, where Kora Voice keeps its files, debug mode and the open-source notices.</summary>
internal sealed class VoiceAboutPage : VoicePage
{
    private TextBlock _islandVersion = null!, _voiceVersion = null!;
    private SettingRow _folder = null!;
    private CheckBox _debug = null!;

    /// <summary>Raised after debug mode changes so the Settings window can show or hide the Debug page.</summary>
    public event Action<bool>? DebugModeChanged;

    public override string Title => "About";
    public override string Subtitle => "Kora Island with Kora Voice: dictation that runs entirely on this PC.";

    protected override void Build()
    {
        var f = Form;
        f.Section("Versions");
        _islandVersion = Value(f.Row("Kora Island"));
        _voiceVersion = Value(f.Row("Kora Voice"));
        f.Section("Your files");
        _folder = f.Row("Voice data", Open(() => Apply("open_app_data_dir")));
        f.Row("Recordings", Open(() => Apply("open_recordings_folder")), "The audio behind each dictation. How long it is kept is under Output and text.");
        f.Row("Logs", Open(() => Apply("open_log_dir")));
        f.Note("Models are kept in the shared Hugging Face cache, so other tools on this PC can reuse them.");
        f.Section("Troubleshooting");
        _debug = f.Toggle("Show debug settings", on => { Apply("change_debug_mode_setting", new { enabled = on }); DebugModeChanged?.Invoke(on); },
            "Adds the Debug page: log detail, paste timing and a live log.");
        f.Section("License");
        f.Row("Open-source notices", Open(OpenNotices), "Kora Island and Kora Voice are free software under the MIT license. Kora Voice includes code by other authors under the MIT license, and its speech engines and runtimes carry their own licenses.");
    }

    private static Button Open(Action click)
    {
        var button = new Button { Content = "Open" };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A read-only value on the right of a row.</summary>
    private static TextBlock Value(SettingRow row)
    {
        var value = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Content = value;
        return value;
    }

    protected override async Task FillAsync()
    {
        var island = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";
        _islandVersion.Text = island;
        _voiceVersion.Text = App.Dictation.EngineVersion ?? "Not connected";
        _folder.Description = await TryAsync(() => Api.TextAsync("get_app_dir_path")) is { Length: > 0 } dir ? "Settings, history and recordings in " + dir : "";
        _debug.IsChecked = Settings.DebugMode;
    }

    private void OpenNotices()
    {
        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md");
        if (!File.Exists(notices)) { Report("The notices file is missing from this install."); return; }
        // Notepad, because .md files often have no app associated with them.
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe")) { UseShellExecute = false };
            start.ArgumentList.Add(notices);
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) { AppLog.Write("Voice.Notices", e); Report("The notices couldn't be opened."); }
    }
}
