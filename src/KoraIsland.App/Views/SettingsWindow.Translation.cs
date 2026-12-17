using System.Globalization;
using System.Linq;
using System.Windows;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>Island > Modules > Translation: the target language and the translator's download, live as it runs.</summary>
public partial class SettingsWindow
{
    private void InitializeTranslation()
    {
        var windows = TranslationLanguages.Resolve("", CultureInfo.CurrentUICulture);
        TranslationTargetSelect.ItemsSource = new[] { new Choice("", $"Windows language ({windows.Native})") }
            .Concat(TranslationLanguages.All.Select(l => new Choice(l.Code, l.Native == l.Name ? l.Name : $"{l.Native} · {l.Name}"))).ToArray();
        _app.TranslatorChanged += ShowTranslator;
        ShowTranslator();
    }

    /// <summary>What's installed and the one action that fits: download, cancel the download, or remove.</summary>
    private void ShowTranslator()
    {
        var keys = _app.TranslateShortcut;
        TranslateShortcutRow.Note = keys.Length > 0 ? keys : "No shortcut yet. Choose one under Shortcuts.";
        string size = TranslatorPackage.Gigabytes(TranslatorPackage.DownloadSize);
        if (_app.TranslatorDownload is { } download)
        {
            TranslatorRow.Description = $"{download.Stage} · {TranslatorPackage.Gigabytes(download.Done)} of {size} GB";
            TranslatorRow.Note = $"{download.Fraction:P0}";
            TranslatorButton.Content = "Cancel";
        }
        else if (_app.TranslatorInstalled)
        {
            TranslatorRow.Description = $"Downloaded, {size} GB on this PC.";
            TranslatorRow.Note = _app.Settings.TranslationEnabled ? "Ready" : "Turn on Translation to use it.";
            TranslatorButton.Content = "Remove";
        }
        else
        {
            TranslatorRow.Description = $"A {size} GB download, saved with Kora's data on this PC. You can stop it and pick up later.";
            TranslatorRow.Note = "";
            TranslatorButton.Content = "Download";
        }
    }

    private async void TranslatorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app.TranslatorDownload is not null) { _app.CancelTranslatorInstall(); return; }
        if (_app.TranslatorInstalled)
        {
            var answer = MessageBox.Show(this, "Remove the translator and free its space? You can download it again later.", "Remove translator",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.OK) await _app.GuardAsync(_app.RemoveTranslatorAsync);
            return;
        }
        // Downloading is a clear sign translation is wanted: switch it on now, with the usual shortcut if it's free,
        // leaving the rest of the form unsaved.
        TranslationCheck.IsChecked = true;
        var wanted = _app.Settings with { TranslationEnabled = true, Hotkeys = WithTranslateShortcut(_app.Settings.Hotkeys) };
        if (wanted != _app.Settings)
        {
            if (await _app.SaveSettingsAsync(wanted) is { } error)
                ErrorText.Text = await _app.SaveSettingsAsync(_app.Settings with { TranslationEnabled = true }) ?? error;
            if (_shortcutBoxes.TryGetValue(LiveTranslation.ShortcutAction, out var box)) box.Text = _app.TranslateShortcut;
        }
        ShowTranslator();
        await _app.GuardAsync(_app.InstallTranslatorAsync);
    }

    /// <summary>The hotkeys with Ctrl+Alt+T for translating, unless a shortcut is already set or the keys are taken.</summary>
    private static System.Collections.Generic.Dictionary<string, string> WithTranslateShortcut(System.Collections.Generic.Dictionary<string, string> hotkeys)
    {
        var keys = new System.Collections.Generic.Dictionary<string, string>(hotkeys);
        bool taken = keys.Values.Any(k => Shortcuts.Canonical(k) == Shortcuts.Canonical(LiveTranslation.DefaultShortcut));
        if (!keys.ContainsKey(LiveTranslation.ShortcutAction) && !taken) keys[LiveTranslation.ShortcutAction] = LiveTranslation.DefaultShortcut;
        return keys;
    }
}
