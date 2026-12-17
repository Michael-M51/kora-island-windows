using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

internal partial class CustomWordsCard : SettingsCard
{
    private const int PreviewCount = 12;
    private readonly Func<List<string>, Task<bool>> _saveWords;
    private readonly Func<List<WordReplacement>, Task<bool>> _saveRules;
    private List<string> _words = new();
    private List<WordReplacement> _rules = new();
    private string? _editing;
    private string _draft = "";
    private bool _expanded;

    public CustomWordsCard(Func<List<string>, Task<bool>> saveWords, Func<List<WordReplacement>, Task<bool>> saveRules)
    {
        _saveWords = saveWords;
        _saveRules = saveRules;
        InitializeComponent();
    }

    public void Load(VoiceSettings settings)
    {
        _words = settings.CustomWords.ToList();
        _rules = settings.WordReplacements.ToList();
        if (_editing != null && !_words.Contains(_editing)) SetEditing(null);
        DrawWords();
        DrawRules();
        IsEnabled = true;
    }

    private void Words_Changed(object sender, TextChangedEventArgs e)
    {
        WordsRow.Note = "";
        AddWords.IsEnabled = !string.IsNullOrWhiteSpace(Words.Text);
    }

    private void Words_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            if (AddWords.IsEnabled) AddWords_Click(sender, e);
        }
        else if (e.Key == Key.Escape && _editing != null) { e.Handled = true; Cancel_Click(sender, e); }
    }

    private void SetEditing(string? word)
    {
        if (word != null) _draft = Words.Text;
        _editing = word;
        Cancel.Visibility = word == null ? Visibility.Collapsed : Visibility.Visible;
        AddWords.Content = word == null ? "Add" : "Save";
        Words.Text = word ?? _draft;
        if (word == null) _draft = "";
        SavedWords.IsEnabled = word == null;
        if (word != null) Words.SelectAll();
        else Words.CaretIndex = Words.Text.Length;
        Words.Focus();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => SetEditing(null);

    private async void AddWords_Click(object sender, RoutedEventArgs e)
    {
        // A phrase being edited may itself contain commas. Only split lists on entry.
        var input = _editing == null ? Words.Text.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries) : new[] { Words.Text };
        var seen = new HashSet<string>(_words, StringComparer.OrdinalIgnoreCase);
        if (_editing != null) seen.Remove(_editing);
        var additions = new List<string>();
        bool skipped = false;
        foreach (var part in input)
        {
            var word = string.Join(" ", part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (word.Length == 0) continue;
            if (word.EnumerateRunes().Count() > 50 || word.Any(char.IsControl))
            {
                WordsRow.Note = "Use up to 50 characters per phrase and remove control characters.";
                return;
            }
            if (seen.Add(word)) additions.Add(word);
            else skipped = true;
        }
        if (additions.Count == 0)
        {
            WordsRow.Note = skipped ? "Already saved. Enter a different spelling or phrase." : "Enter a name or phrase.";
            Words.SelectAll();
            Words.Focus();
            return;
        }
        if (seen.Count > 200) { WordsRow.Note = "You can save up to 200 names and phrases. Shorten the list or remove a saved phrase."; return; }
        var next = _words.ToList();
        if (_editing != null) next[next.IndexOf(_editing)] = additions.Single();
        else next.AddRange(additions);
        if (!await CommitWordsAsync(next)) return;
        SetEditing(null);
        if (skipped) WordsRow.Note = "Saved new entries and skipped duplicates.";
    }

    private async Task<bool> CommitWordsAsync(List<string> next)
    {
        WordsRow.IsEnabled = false;
        try
        {
            if (!await _saveWords(next)) return false;
            _words = next;
            WordsRow.Note = "";
            DrawWords();
            return true;
        }
        finally { WordsRow.IsEnabled = true; }
    }

    private void Expand_Click(object sender, RoutedEventArgs e) { _expanded = !_expanded; DrawWords(); }

    private void DrawWords()
    {
        WordsRow.Header = $"Names and phrases  ·  {_words.Count}/200";
        SavedWords.Children.Clear();
        foreach (var word in _words.AsEnumerable().Reverse().Take(_expanded ? _words.Count : PreviewCount))
        {
            SavedWords.Children.Add(Entry(word, word, () => SetEditing(word),
                () => CommitWordsAsync(_words.Where(w => w != word).ToList()), chip: true));
        }
        Expand.Visibility = _words.Count > PreviewCount ? Visibility.Visible : Visibility.Collapsed;
        Expand.Content = _expanded ? "Show fewer" : $"Show all {_words.Count}";
    }

    private int RuleIndex => _rules.FindIndex(r => string.Equals(r.From, From.Text.Trim(), StringComparison.OrdinalIgnoreCase));

    private void Rule_Changed(object sender, TextChangedEventArgs e) => UpdateRuleButton();

    private void UpdateRuleButton()
    {
        RulesRow.Note = "";
        AddRule.IsEnabled = !string.IsNullOrWhiteSpace(From.Text);
        AddRule.Content = RuleIndex < 0 ? "Add" : "Update";
    }

    private void Rule_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender == From) To.Focus();
        else if (AddRule.IsEnabled) AddRule_Click(sender, e);
    }

    private async void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var rule = new WordReplacement(From.Text.Trim(), To.Text.Trim());
        if (rule.From.EnumerateRunes().Count() > 100 || rule.To.EnumerateRunes().Count() > 200)
        {
            RulesRow.Note = "Use up to 100 characters for the spoken phrase and 200 for its replacement.";
            return;
        }
        var next = _rules.ToList();
        if (RuleIndex >= 0) next[RuleIndex] = rule;
        else if (next.Count >= 100) { RulesRow.Note = "Remove a replacement before adding another."; return; }
        else next.Add(rule);
        if (!await CommitRulesAsync(next)) return;
        From.Text = To.Text = "";
        From.Focus();
    }

    private async Task<bool> CommitRulesAsync(List<WordReplacement> next)
    {
        RulesRow.IsEnabled = false;
        try
        {
            if (!await _saveRules(next)) return false;
            _rules = next;
            DrawRules();
            return true;
        }
        finally { RulesRow.IsEnabled = true; }
    }

    private void DrawRules()
    {
        RulesRow.Header = $"Replacements  ·  {_rules.Count}/100";
        SavedRules.Children.Clear();
        foreach (var rule in _rules.AsEnumerable().Reverse())
        {
            string label = $"{rule.From}  →  {(rule.To.Length == 0 ? "(remove)" : rule.To)}";
            SavedRules.Children.Add(Entry(label, "replacement for " + rule.From,
                () => { From.Text = rule.From; To.Text = rule.To; To.SelectAll(); To.Focus(); },
                () => CommitRulesAsync(_rules.Where(r => r != rule).ToList()), chip: false));
        }
        UpdateRuleButton();
    }

    private static Border Entry(string text, string name, Action edit, Func<Task> remove, bool chip)
    {
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        var open = new Button { Content = label, ToolTip = "Edit " + name, MinHeight = 28, Padding = new Thickness(10, 3, 4, 3) };
        var cross = new Button { Content = "×", ToolTip = "Remove " + name, MinHeight = 28, Width = 28, Padding = new Thickness(0), FontSize = 16 };
        VoiceForm.Use(open, "QuietButton");
        VoiceForm.Use(cross, "QuietButton");
        open.SetResourceReference(Control.ForegroundProperty, "Text");
        AutomationProperties.SetName(open, "Edit " + name);
        AutomationProperties.SetName(cross, "Remove " + name);
        open.Click += (_, _) => edit();
        cross.Click += async (_, _) => await remove();
        var row = new DockPanel();
        DockPanel.SetDock(cross, Dock.Right);
        row.Children.Add(cross);
        row.Children.Add(open);
        var entry = new Border { Child = row, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 7, chip ? 6 : 0, 0) };
        if (chip) entry.MaxWidth = 320;
        entry.SetResourceReference(BackgroundProperty, "IslandBackground");
        return entry;
    }
}
