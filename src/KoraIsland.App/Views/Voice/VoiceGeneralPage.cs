using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>Shortcuts, model and language, microphone and sounds.</summary>
internal sealed class VoiceGeneralPage : VoicePage
{
    private EngineShortcutBox _dictate = null!, _cancel = null!;
    private CheckBox _pushToTalk = null!, _smartMouse = null!, _translate = null!, _alwaysOn = null!, _mute = null!, _feedback = null!;
    private Slider _holdMs = null!, _gain = null!, _volume = null!;
    private ComboBox _model = null!, _language = null!, _microphone = null!, _channel = null!, _soundTheme = null!, _output = null!;
    private TextBox _stylePrompt = null!;
    private ComboBox _profile = null!;
    private SettingRow _profileRow = null!;
    private SettingRow _permission = null!;
    private List<VoiceModel> _models = new();

    private sealed record Profile(string Id, string Label, string Description, string Example);

    private static readonly Profile[] Profiles =
    {
        new("standard", "Standard", "Keep the model’s punctuation. A louder ending can add an exclamation mark.", "Yes, the file is ready."),
        new("formal", "Formal", "Finish plain sentences with a period, even if you speak louder.", "Yes, the file is ready."),
        new("business_casual", "Business casual", "Finish plain sentences with a period. A louder ending can add an exclamation mark.", "Yes, the file is ready!"),
        new("informal", "Informal", "Drop the final period. Keep capitals, commas and questions.", "Yes, the file is ready"),
        new("casual", "Casual", "Use lowercase and minimal punctuation. Keep questions and exclamations.", "yes the file is ready"),
    };

    public override string Title => "Voice";
    public override string Subtitle => "Your dictation shortcut, the model that listens, and your microphone. Changes apply right away.";

    protected override void Build()
    {
        var f = Form;
        f.Section("Shortcuts");
        _dictate = f.AddRow(new EngineShortcutBox(App, "transcribe", "Dictation shortcut", Report, "Starts and stops dictation from any app."));
        _pushToTalk = f.Toggle("Push to talk", on => Apply("change_ptt_setting", new { enabled = on }),
            "Hold the shortcut while you speak. Off: press once to start and again to stop.");
        _smartMouse = f.Toggle("Smart side mouse button", on => { Apply("change_smart_mouse_button_setting", new { enabled = on }); _holdMs.IsEnabled = on; },
            "When the shortcut is a side mouse button, a quick click still goes Back or Forward; holding it dictates.");
        _holdMs = f.Slider("Hold before recording", 100, 500, 10, v => $"{v:0} ms", v => Apply("change_smart_mouse_button_hold_ms_setting", new { holdMs = (long)v }),
            "How long the side button is held before dictation starts.");
        _cancel = f.AddRow(new EngineShortcutBox(App, "cancel", "Cancel shortcut", Report, "Only active while you dictate."));

        f.Section("Transcription");
        _model = f.Choice("Model", id => _ = ChangeModelAsync(id), "Download more models under Models.");
        _language = f.Choice("Language", id => Apply("change_selected_language_setting", new { language = id }));
        _translate = f.Toggle("Translate to English", on => Apply("change_translate_to_english_setting", new { enabled = on }),
            "Transcribe any supported language as English text.");

        f.Section("Writing style");
        _profile = new ComboBox { Width = 200, ItemsSource = Profiles, DisplayMemberPath = nameof(Profile.Label), SelectedValuePath = nameof(Profile.Id) };
        _profileRow = f.Row("Dictation profile", _profile);
        _profile.SelectionChanged += (_, _) =>
        {
            if (_profile.SelectedItem is not Profile profile) return;
            _profileRow.Description = profile.Description;
            _profileRow.Note = "“" + profile.Example + "”";
            Apply("change_dictation_profile_setting", new { profile = profile.Id });
        };
        _stylePrompt = f.Text("Style prompt", text => Apply("change_transcription_prompt_setting", new { prompt = text }),
            "Optional example in the language you dictate. Whisper follows its tone before the profile adjusts punctuation.", multiline: true);

        f.Section("Microphone");
        var privacy = new Button { Content = "Open privacy settings" };
        privacy.Click += (_, _) => Apply("open_microphone_privacy_settings");
        _permission = f.Row("Windows is blocking the microphone", privacy, "Desktop apps aren't allowed to use it, so dictation can't hear you.");
        _permission.Visibility = Visibility.Collapsed;
        _microphone = f.Choice("Microphone", id => _ = ChangeMicrophoneAsync(id));
        _channel = f.Choice("Channel", id => Apply("set_selected_channel", new { channel = id == "average" ? (int?)null : int.Parse(id, CultureInfo.InvariantCulture) }),
            "For interfaces with several inputs: listen to one channel instead of the average.");
        _gain = f.Slider("Input gain", -20, 30, 1, v => $"{v:+0;-0;0} dB", v => Apply("set_microphone_gain_db", new { gainDb = v }),
            "For microphones that stay quiet even at full Windows volume.");
        _alwaysOn = f.Toggle("Keep the microphone open", on => Apply("update_microphone_mode", new { alwaysOn = on }),
            "Starts faster and allows pre-roll, but Windows shows the microphone as in use the whole time.");
        _mute = f.Toggle("Mute other sound while dictating", on => Apply("change_mute_while_recording_setting", new { enabled = on }));

        f.Section("Sounds");
        _feedback = f.Toggle("Play a sound when dictation starts and stops", on => Apply("change_audio_feedback_setting", new { enabled = on }));
        _soundTheme = f.Choice("Sound", id => Apply("change_sound_theme_setting", new { theme = id }));
        _volume = f.Slider("Volume", 0, 100, 5, v => $"{v:0}%", v => Apply("change_audio_feedback_volume_setting", new { volume = v / 100 }));
        _output = f.Choice("Play sounds on", id => Apply("set_selected_output_device", new { deviceName = id }));
        var row = f.Buttons("Try the sounds");
        f.Button("Start", () => Apply("play_test_sound", new { soundType = "start" }), row);
        f.Button("Stop", () => Apply("play_test_sound", new { soundType = "stop" }), row);
    }

    protected override async Task FillAsync()
    {
        var s = Settings;
        bool engineKeys = s.KeyboardImplementation != "tauri";
        foreach (var box in new[] { _dictate, _cancel }) box.UsesEngineRecorder = engineKeys;
        _dictate.Show(Binding(s, "transcribe")); _cancel.Show(Binding(s, "cancel"));
        _pushToTalk.IsChecked = s.PushToTalk; _smartMouse.IsChecked = s.SmartMouseButton;
        VoiceForm.Quiet(_holdMs, Math.Clamp(s.SmartMouseButtonHoldMs, 100, 500)); _holdMs.IsEnabled = s.SmartMouseButton;
        _translate.IsChecked = s.TranslateToEnglish; _stylePrompt.Text = s.TranscriptionPrompt;
        _profile.SelectedValue = s.DictationProfile;
        _profile.IsEnabled = _profile.SelectedItem is not null;
        if (!_profile.IsEnabled)
        {
            _profileRow.Description = "Update Kora Voice to choose a dictation profile.";
            _profileRow.Note = "";
        }
        _alwaysOn.IsChecked = s.AlwaysOnMicrophone; _mute.IsChecked = s.MuteWhileRecording;
        VoiceForm.Quiet(_gain, Math.Clamp(s.MicrophoneGainDb, -20, 30));
        _feedback.IsChecked = s.AudioFeedback; VoiceForm.Quiet(_volume, Math.Round(s.AudioFeedbackVolume * 100));

        _models = await TryAsync(Api.ModelsAsync) ?? new();
        var downloaded = _models.Where(m => m.IsDownloaded).ToList();
        _model.ItemsSource = downloaded.Select(m => new Option(m.Id, m.Name)).ToList();
        _model.SelectedValue = s.SelectedModel;
        _model.IsEnabled = downloaded.Count > 0;
        FillLanguages(s);

        var permission = await TryAsync(Api.MicrophonePermissionAsync);
        bool denied = permission is { Supported: true, OverallAccess: "denied" };
        _permission.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;

        var microphones = await TryAsync(Api.MicrophonesAsync) ?? new();
        _microphone.ItemsSource = Devices(microphones);
        string mic = s.SelectedMicrophone ?? "Default";
        _microphone.SelectedValue = mic;
        await FillChannelsAsync(mic, s.SelectedChannel);

        var custom = await TryAsync(() => Api.GetAsync<CustomSounds>("check_custom_sounds"));
        var themes = new List<Option> { new("marimba", "Marimba"), new("pop", "Pop") };
        if (custom is { Start: true } or { Stop: true } || s.SoundTheme == "custom") themes.Add(new("custom", "Your own sounds"));
        _soundTheme.ItemsSource = themes; _soundTheme.SelectedValue = s.SoundTheme;
        var outputs = await TryAsync(Api.OutputDevicesAsync) ?? new();
        _output.ItemsSource = Devices(outputs); _output.SelectedValue = s.SelectedOutputDevice ?? "Default";
    }

    private static string Binding(VoiceSettings s, string id) => s.Bindings.TryGetValue(id, out var b) ? b.CurrentBinding : "";

    private static List<Option> Devices(IEnumerable<AudioDevice> devices) =>
        new[] { new Option("Default", "Windows default") }
            .Concat(devices.Where(d => d.Name != "Default").Select(d => new Option(d.Name, d.IsDefault ? d.Name + " (default)" : d.Name))).ToList();

    private void FillLanguages(VoiceSettings s)
    {
        var model = _models.FirstOrDefault(m => m.Id == s.SelectedModel);
        bool selectable = model is null || model.SupportsLanguageSelection;
        var codes = model?.SupportedLanguages.Count > 0 ? model.SupportedLanguages : new List<string> { "en" };
        var options = new List<Option> { new("auto", "Detect automatically") };
        options.AddRange(codes.Where(c => c != "auto").Select(c => new Option(c, LanguageName(c))).OrderBy(o => o.Label, StringComparer.CurrentCulture));
        _language.ItemsSource = options;
        _language.SelectedValue = s.SelectedLanguage;
        _language.IsEnabled = selectable;
        _translate.IsEnabled = model?.SupportsTranslation ?? false;
    }

    public static string LanguageName(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal) ? code : culture.EnglishName;
        }
        catch (CultureNotFoundException) { return code; }
    }

    private async Task FillChannelsAsync(string device, int? selected)
    {
        int count = 1;
        if (device != "Default")
        {
            try { count = await Api.ChannelsAsync(device); }
            catch (Services.VoiceEngineException) { count = 1; }
        }
        var options = new List<Option> { new("average", "All channels (average)") };
        options.AddRange(Enumerable.Range(0, Math.Max(0, count)).Select(i => new Option(i.ToString(CultureInfo.InvariantCulture), $"Channel {i + 1}")));
        _channel.ItemsSource = options;
        _channel.SelectedValue = selected is { } n ? n.ToString(CultureInfo.InvariantCulture) : "average";
        _channel.IsEnabled = count > 1;
    }

    private async Task ChangeMicrophoneAsync(string device)
    {
        if (Filling) return;
        if (await TryAsync(() => Api.SetAsync("set_selected_microphone", new { deviceName = device })))
            await ReloadAsync();
    }

    private async Task ChangeModelAsync(string id)
    {
        if (Filling || id == Settings.SelectedModel) return;
        Report("Loading the model…");
        if (await TryAsync(() => Api.SetActiveModelAsync(id))) await ReloadAsync();
    }

    private sealed record CustomSounds
    {
        public bool Start { get; init; }
        public bool Stop { get; init; }
    }
}
