using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KoraIsland.App.Views.Voice;
using KoraIsland.Core;

namespace KoraIsland.App.Tests;

internal static class CustomWordsTests
{
    public static void Run(Action<bool, string> check)
    {
        var words = new List<string>();
        var rules = new List<WordReplacement>();
        bool online = true;
        int writes = 0;
        var card = new CustomWordsCard(next =>
        {
            writes++;
            if (online) words = next;
            return Task.FromResult(online);
        }, next => { rules = next; return Task.FromResult(true); });
        card.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/KoraIsland;component/Themes/Settings.xaml")
        });
        card.Load(new VoiceSettings { CustomWords = ["Kora"], WordReplacements = [new("slash", "/")] });
        card.Measure(new Size(440, double.PositiveInfinity));
        card.Arrange(new Rect(card.DesiredSize));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Add(string text) { card.Words.Text = text; Click(card.AddWords); }
        check(writes == 0 && card.SavedWords.Children.Count == 1 && card.SavedRules.Children.Count == 1,
            "Vocabulary loads existing words and rules without writing settings");
        Add("kora, New  York\r\nZoë, new york, ");
        check(writes == 1 && words.SequenceEqual(["Kora", "New York", "Zoë"]) && card.Words.Text == "",
            "Pasted vocabulary is normalized and merged in one save");
        Add("ZOË");
        check(writes == 1 && card.WordsRow.Note.Length > 0, "Duplicate spellings give feedback without writing");
        Add("Keep, " + new string('x', 51));
        check(writes == 1 && card.Words.Text.StartsWith("Keep"), "Invalid batches preserve input for correction");
        online = false;
        Add("Retry");
        check(card.Words.Text == "Retry" && card.SavedWords.Children.Count == 3, "Engine refusal keeps the unsaved draft");
        online = true;
        Add(string.Concat(Enumerable.Repeat("🦊", 50)));
        check(words.Count == 4, "Phrase length uses Unicode characters like the voice engine");
        Button First(int index) => (Button)((DockPanel)((Border)card.SavedWords.Children[0]).Child).Children[index];
        card.Words.Text = "Draft";
        Click(First(1));
        Click(card.Cancel);
        check(card.Words.Text == "Draft", "Canceling an edit restores unfinished input");
        Click(First(1));
        Add("Fox");
        check(words.Count == 4 && words.Last() == "Fox", "Editing changes the selected spelling in place");
        Click(First(0));
        check(words.SequenceEqual(["Kora", "New York", "Zoë"]), "Remove deletes only the selected word");
        card.From.Text = "Slash";
        card.To.Text = "";
        Click(card.AddRule);
        check(rules.SequenceEqual([new WordReplacement("Slash", "")]), "Replacement updates ignore case and support deletion rules");
        card.Load(new VoiceSettings { CustomWords = Enumerable.Range(1, 200).Select(i => $"word{i}").ToList() });
        int before = writes;
        Add("Overflow");
        check(writes == before && card.Expand.Visibility == Visibility.Visible, "A full dictionary blocks overflow and offers expansion");
        Click(card.Expand);
        check(card.SavedWords.Children.Count == 200, "All saved words remain accessible");
    }
}
