using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>How text arrives in your app, how it is cleaned up, and what history keeps.</summary>
internal sealed class VoiceOutputPage : VoicePage
{
    private ComboBox _paste = null!, _clipboard = null!, _submit = null!, _retention = null!, _keyboard = null!;
    private TextBox _script = null!, _historyLimit = null!, _newWord = null!, _from = null!, _to = null!;
    private CheckBox _stdin = null!, _space = null!, _vad = null!, _fillers = null!, _lazyClose = null!, _experimental = null!;
    private Slider _preRoll = null!;
    private Panel _scriptRow = null!;
    private StackPanel _replacements = null!;
    private WrapPanel _words = null!;
    private List<string> _customWords = new();
    private List<WordReplacement> _wordReplacements = new();

    public override string Title => "Output and text";
    public override string Subtitle => "How dictated text reaches the app you're typing in, and how it is tidied first.";

    protected override void Build()
    {
        var f = Form;
        f.Section("Pasting");
        _paste = f.Choice("Paste with", id => { Apply("change_paste_method_setting", new { method = id }); ShowScript(id); });
        _paste.ItemsSource = VoiceForm.Options(("ctrl_v", "Ctrl+V (works almost everywhere)"), ("direct", "Typing the text"), ("shift_insert", "Shift+Insert"),
            ("ctrl_shift_v", "Ctrl+Shift+V (terminals)"), ("external_script", "A script of your own"), ("none", "Nothing: leave it on the clipboard")).ToList();
        var script = f.Group();
        _scriptRow = script.Panel;
        _script = script.Text("Script", path => Apply("change_external_script_path_setting", new { path = path.Length == 0 ? null : path }),
            "Full path to a program that receives the text and types it.");
        _stdin = script.Toggle("Send the text on standard input", on => Apply("change_external_script_uses_stdin_setting", new { enabled = on }),
            "Safer: other programs can't read it from the command line.");
        _clipboard = f.Choice("Afterwards", id => Apply("change_clipboard_handling_setting", new { handling = id }));
        _clipboard.ItemsSource = VoiceForm.Options(("dont_modify", "Put back what was on the clipboard"), ("copy_to_clipboard", "Keep the dictated text on the clipboard")).ToList();
        _submit = f.Choice("Then press", id => _ = ChangeSubmitAsync(id), "Useful in chat boxes: sends the message as soon as it is pasted.");
        _submit.ItemsSource = VoiceForm.Options(("off", "Nothing"), ("enter", "Enter"), ("ctrl_enter", "Ctrl+Enter")).ToList();
        _space = f.Toggle("Add a space after the text", on => Apply("change_append_trailing_space_setting", new { enabled = on }),
            "So the next sentence doesn't run into this one.");

        f.Section("Cleaning up");
        _vad = f.Toggle("Skip silence", on => Apply("change_vad_enabled_setting", new { enabled = on }),
            "Voice activity detection drops the quiet parts before transcribing.");
        _fillers = f.Toggle("Remove filler words", on => Apply("change_filler_word_removal_enabled_setting", new { enabled = on }),
            "Um, uh, er and the like, in the language you spoke.");

        var words = new StackPanel();
        var addWord = new Grid();
        addWord.ColumnDefinitions.Add(new ColumnDefinition()); addWord.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _newWord = new TextBox();
        _newWord.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "New word to recognize");
        _newWord.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { AddWord(); e.Handled = true; } };
        var add = new Button { Content = "Add", Margin = new Thickness(8, 0, 0, 0) };
        add.Click += (_, _) => AddWord();
        Grid.SetColumn(add, 1);
        addWord.Children.Add(_newWord); addWord.Children.Add(add);
        words.Children.Add(addWord);
        _words = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        words.Children.Add(_words);
        f.Row("Words to recognize", words, "Names and terms the model tends to miss. Close misspellings are corrected to these.", stacked: true);

        var replacements = new StackPanel();
        var addReplacement = new Grid();
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            addReplacement.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _from = new TextBox(); _to = new TextBox();
        _from.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Replace this");
        _to.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "With this");
        var arrow = new TextBlock { Text = "\uE72A", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var addRule = new Button { Content = "Add", Margin = new Thickness(8, 0, 0, 0) };
        addRule.Click += (_, _) => AddReplacement();
        _to.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { AddReplacement(); e.Handled = true; } };
        Grid.SetColumn(arrow, 1); Grid.SetColumn(_to, 2); Grid.SetColumn(addRule, 3);
        foreach (var child in new UIElement[] { _from, arrow, _to, addRule }) addReplacement.Children.Add(child);
        replacements.Children.Add(addReplacement);
        _replacements = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        replacements.Children.Add(_replacements);
        f.Row("Replacements", replacements, "Always write one word or phrase as another. Leave the second box empty to remove it.", stacked: true);

        f.Section("History");
        _historyLimit = f.Number("Dictations to keep", text => _ = ChangeHistoryLimitAsync(text), "From 0 to 1000. Older ones are removed first; starred dictations are always kept.");
        _retention = f.Choice("Keep recordings", id => Apply("update_recording_retention_period", new { period = id }),
            "The audio behind each dictation, used for replay and retry.");
        _retention.ItemsSource = VoiceForm.Options(("never", "Don't keep recordings"), ("preserve_limit", "As long as their dictation"),
            ("days3", "For 3 days"), ("weeks2", "For 2 weeks"), ("months3", "For 3 months")).ToList();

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
        _paste.SelectedValue = s.PasteMethod; ShowScript(s.PasteMethod);
        _script.Text = s.ExternalScriptPath ?? ""; _stdin.IsChecked = s.ExternalScriptUsesStdin;
        _clipboard.SelectedValue = s.ClipboardHandling;
        _submit.SelectedValue = s.AutoSubmit ? s.AutoSubmitKey : "off";
        _space.IsChecked = s.AppendTrailingSpace;
        _vad.IsChecked = s.VadEnabled; _fillers.IsChecked = s.FillerWordRemovalEnabled;
        _customWords = s.CustomWords.ToList(); DrawWords();
        _wordReplacements = s.WordReplacements.ToList(); DrawReplacements();
        _historyLimit.Text = s.HistoryLimit.ToString(CultureInfo.CurrentCulture);
        // The store may spell the periods with an underscore before the number; the setter takes them without.
        _retention.SelectedValue = s.RecordingRetentionPeriod switch { "days_3" => "days3", "weeks_2" => "weeks2", "months_3" => "months3", var period => period };
        VoiceForm.Quiet(_preRoll, Math.Clamp(s.PreRollMs, 0, 1000)); _preRoll.IsEnabled = s.AlwaysOnMicrophone;
        _lazyClose.IsChecked = s.LazyStreamClose;
        _keyboard.SelectedValue = s.KeyboardImplementation;
        _experimental.IsChecked = s.ExperimentalEnabled;
        return Task.CompletedTask;
    }

    private void ShowScript(string method) => _scriptRow.Visibility = method == "external_script" ? Visibility.Visible : Visibility.Collapsed;

    private async Task ChangeSubmitAsync(string id)
    {
        if (Filling) return;
        bool on = id != "off";
        if (on) await TryAsync(() => Api.SetAsync("change_auto_submit_key_setting", new { key = id }));
        await TryAsync(() => Api.SetAsync("change_auto_submit_setting", new { enabled = on }));
    }

    private async Task ChangeHistoryLimitAsync(string text)
    {
        if (Filling) return;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int limit) || limit is < 0 or > 1000)
        {
            Report("Dictations to keep must be a whole number from 0 to 1000.");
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

    private void AddWord()
    {
        var word = _newWord.Text.Trim();
        if (word.Length == 0 || _customWords.Contains(word, StringComparer.OrdinalIgnoreCase)) return;
        _customWords = _customWords.Append(word).ToList();
        _newWord.Text = "";
        SaveWords();
    }

    private void SaveWords() { DrawWords(); Apply("update_custom_words", new { words = _customWords }); }

    private void DrawWords()
    {
        _words.Children.Clear();
        foreach (var word in _customWords)
        {
            var chip = new Button { Content = word + "  ×", Margin = new Thickness(0, 0, 6, 6), ToolTip = "Remove" };
            VoiceForm.Use(chip, "SmallButton");
            chip.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Remove " + word);
            chip.Click += (_, _) => { _customWords = _customWords.Where(w => w != word).ToList(); SaveWords(); };
            _words.Children.Add(chip);
        }
    }

    private void AddReplacement()
    {
        var from = _from.Text.Trim();
        if (from.Length == 0) return;
        _wordReplacements = _wordReplacements.Where(r => !r.From.Equals(from, StringComparison.OrdinalIgnoreCase))
            .Append(new WordReplacement(from, _to.Text.Trim())).ToList();
        _from.Text = _to.Text = "";
        SaveReplacements();
    }

    private void SaveReplacements() { DrawReplacements(); Apply("update_word_replacements", new { replacements = _wordReplacements }); }

    private void DrawReplacements()
    {
        _replacements.Children.Clear();
        foreach (var rule in _wordReplacements)
        {
            var row = new DockPanel();
            var remove = new Button { Content = "×", Style = (Style)Application.Current.FindResource("QuietButton"), Padding = new Thickness(8, 2, 8, 2), MinHeight = 0 };
            remove.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Remove replacement for " + rule.From);
            remove.Click += (_, _) => { _wordReplacements = _wordReplacements.Where(r => r != rule).ToList(); SaveReplacements(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{rule.From}  →  {(rule.To.Length == 0 ? "(removed)" : rule.To)}", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var line = new Border { Child = row, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 2, 3), Margin = new Thickness(0, 6, 0, 0) };
            line.SetResourceReference(Border.BackgroundProperty, "IslandBackground");
            _replacements.Children.Add(line);
        }
    }

    private sealed record ImplementationChange
    {
        public bool Success { get; init; }
        public List<string> ResetBindings { get; init; } = new();
    }
}
