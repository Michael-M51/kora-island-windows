using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace KoraIsland.App.Views.Voice;

/// <summary>How text arrives in your app, how it is cleaned up, and what history keeps.</summary>
internal sealed class VoiceOutputPage : VoicePage
{
    private ComboBox _paste = null!, _clipboard = null!, _submit = null!, _retention = null!, _keyboard = null!;
    private TextBox _historyLimit = null!;
    private CheckBox _space = null!, _vad = null!, _fillers = null!, _lazyClose = null!, _experimental = null!;
    private Slider _preRoll = null!;
    private SettingRow _pasteRow = null!;
    private CustomWordsCard _dictionary = null!;

    public override string Title => "Output and text";
    public override string Subtitle => "Teach Kora your vocabulary and choose how it cleans up and pastes your dictation.";

    protected override void Build()
    {
        var f = Form;
        f.Section("Custom words");
        _dictionary = f.Add(new CustomWordsCard(
            words => TryAsync(() => Api.SetAsync("update_custom_words", new { words })),
            replacements => TryAsync(() => Api.SetAsync("update_word_replacements", new { replacements }))));
        f.Note("Say “plus or minus” for ±, “square root” for √ or “squared” for ². In a sentence, say “Alt code” before the name, like “Alt code pi” for π.");

        f.Section("Pasting");
        _paste = new ComboBox { Width = 260, DisplayMemberPath = nameof(Option.Label), SelectedValuePath = nameof(Option.Id) };
        _pasteRow = f.Row("Paste with", _paste);
        _paste.ItemsSource = VoiceForm.Options(("ctrl_v", "Ctrl+V (works almost everywhere)"), ("direct", "Typing the text"), ("shift_insert", "Shift+Insert"),
            ("ctrl_shift_v", "Ctrl+Shift+V (terminals)"), ("none", "Do not paste")).ToList();
        _paste.SelectionChanged += (_, _) =>
        {
            if (_paste.SelectedValue is not string method) return;
            ShowPasteOptions(method);
            Apply("change_paste_method_setting", new { method });
        };
        _clipboard = f.Choice("Clipboard", id => Apply("change_clipboard_handling_setting", new { handling = id }));
        _clipboard.ItemsSource = VoiceForm.Options(("dont_modify", "Keep previous contents"), ("copy_to_clipboard", "Copy dictated text")).ToList();
        _submit = f.Choice("Then press", id => _ = ChangeSubmitAsync(id), "Send the message as soon as Kora pastes it.");
        _submit.ItemsSource = VoiceForm.Options(("off", "Nothing"), ("enter", "Enter"), ("ctrl_enter", "Ctrl+Enter")).ToList();
        _space = f.Toggle("Add a space after the text", on => Apply("change_append_trailing_space_setting", new { enabled = on }),
            "So the next sentence doesn't run into this one.");

        f.Section("Cleaning up");
        _vad = f.Toggle("Skip silence", on => Apply("change_vad_enabled_setting", new { enabled = on }),
            "Voice activity detection drops the quiet parts before transcribing.");
        _fillers = f.Toggle("Remove filler words", on => Apply("change_filler_word_removal_enabled_setting", new { enabled = on }),
            "Um, uh, er and the like, in the language you spoke.");

        f.Section("History");
        _retention = f.Choice("Keep history and recordings", id =>
        {
            _historyLimit.IsEnabled = id == "preserve_limit";
            Apply("update_recording_retention_period", new { period = id });
        }, "Cleanup runs at startup or when you save a recording. Starred dictations are always kept.");
        _retention.ItemsSource = VoiceForm.Options(("never", "Keep indefinitely"), ("preserve_limit", "Use dictation limit"),
            ("days3", "For 3 days"), ("weeks2", "For 2 weeks"), ("months3", "For 3 months")).ToList();
        _historyLimit = f.Number("Dictation limit", text => _ = ChangeHistoryLimitAsync(text),
            "Only applies when you choose “Use dictation limit”. Keep the latest 0 to 1000 unstarred dictations.");

        f.Section("Advanced");
        _preRoll = f.Slider("Pre-roll", 0, 1000, 50, v => $"{v:0} ms", v => Apply("change_pre_roll_setting", new { ms = (long)v }),
            "Keep this much audio from just before you pressed the shortcut. Needs the microphone kept open (Voice > General).");
        _lazyClose = f.Toggle("Close the microphone lazily", on => Apply("change_lazy_stream_close_setting", new { enabled = on }),
            "Keeps the device open a moment after dictating, so quick follow-ups start faster.");
        _keyboard = f.Choice("Shortcut engine", id => _ = ChangeKeyboardAsync(id),
            "Kora keys supports side mouse buttons, modifier-only shortcuts and left or right modifiers. System shortcuts use Windows hotkeys.");
        _keyboard.ItemsSource = VoiceForm.Options(("kora_keys", "Kora keys (recommended)"), ("tauri", "System shortcuts")).ToList();
        _experimental = f.Toggle("Experimental features", on => Apply("change_experimental_enabled_setting", new { enabled = on }, reload: true));
    }

    protected override Task FillAsync()
    {
        var s = Settings;
        _paste.SelectedValue = s.PasteMethod;
        ShowPasteOptions(s.PasteMethod);
        _clipboard.SelectedValue = s.ClipboardHandling;
        _submit.SelectedValue = s.AutoSubmit ? s.AutoSubmitKey : "off";
        _space.IsChecked = s.AppendTrailingSpace;
        _vad.IsChecked = s.VadEnabled; _fillers.IsChecked = s.FillerWordRemovalEnabled;
        _dictionary.Load(s);
        _historyLimit.Text = s.HistoryLimit.ToString(CultureInfo.CurrentCulture);
        _historyLimit.IsEnabled = s.RecordingRetentionPeriod == "preserve_limit";
        // The store may spell the periods with an underscore before the number; the setter takes them without.
        _retention.SelectedValue = s.RecordingRetentionPeriod switch { "days_3" => "days3", "weeks_2" => "weeks2", "months_3" => "months3", var period => period };
        VoiceForm.Quiet(_preRoll, Math.Clamp(s.PreRollMs, 0, 1000)); _preRoll.IsEnabled = s.AlwaysOnMicrophone;
        _lazyClose.IsChecked = s.LazyStreamClose;
        _keyboard.SelectedValue = s.KeyboardImplementation;
        _experimental.IsChecked = s.ExperimentalEnabled;
        return Task.CompletedTask;
    }

    private void ShowPasteOptions(string method)
    {
        _pasteRow.Note = method == "external_script" ? "Scripts aren't supported on Windows. Choose another paste method." : "";
        _submit.IsEnabled = method is not ("none" or "external_script");
    }

    private async Task ChangeSubmitAsync(string id)
    {
        if (Filling) return;
        bool on = id != "off";
        if (on && !await TryAsync(() => Api.SetAsync("change_auto_submit_key_setting", new { key = id })))
        {
            await ReloadAsync();
            return;
        }
        await TryAsync(() => Api.SetAsync("change_auto_submit_setting", new { enabled = on }));
    }

    private async Task ChangeHistoryLimitAsync(string text)
    {
        if (Filling) return;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int limit) || limit is < 0 or > 1000)
        {
            Report("The dictation limit must be a whole number from 0 to 1000.");
            _historyLimit.Text = Settings.HistoryLimit.ToString(CultureInfo.CurrentCulture);
            return;
        }
        await TryAsync(() => Api.SetAsync("update_history_limit", new { limit }));
    }

    private async Task ChangeKeyboardAsync(string id)
    {
        if (Filling) return;
        var result = await TryAsync(() => Api.GetAsync<ImplementationChange>("change_keyboard_implementation_setting", new { implementation = id }));
        if (result is { ResetBindings.Count: > 0 })
            Report("Some shortcuts didn't work with this engine and were reset: " + string.Join(", ", result.ResetBindings) + ".");
        await ReloadAsync();
    }

    private sealed record ImplementationChange
    {
        public bool Success { get; init; }
        public List<string> ResetBindings { get; init; } = new();
    }
}
