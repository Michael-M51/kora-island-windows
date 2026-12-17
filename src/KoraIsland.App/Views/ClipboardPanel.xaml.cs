using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

public partial class ClipboardPanel : UserControl
{
    private readonly AppController _app;
    private readonly System.Collections.Generic.Dictionary<string, ClipRow> _rows = new(StringComparer.Ordinal);
    private string _renderKey = "";
    public ObservableCollection<ClipRow> Rows { get; } = new();

    internal ClipboardPanel(AppController app)
    {
        InitializeComponent(); _app = app; DataContext = this;
    }

    public void Refresh()
    {
        var kind = FilterBox.SelectedIndex switch { 1 => ClipKind.Text, 2 => ClipKind.Image, 3 => ClipKind.Files, _ => (ClipKind?)null };
        var query = SearchBox.Text ?? "";
        var pinned = _app.Clips.Pinned.Where(e => (kind is null || e.Kind == kind) && e.Matches(query.Trim())).ToArray();
        var recent = _app.Clips.Recent.Where(e => (kind is null || e.Kind == kind) && e.Matches(query.Trim())).ToArray();
        string key = $"{query}\u001f{FilterBox.SelectedIndex}\u001f{_app.ClipPinPromptVisible}\u001f{_app.Settings.KeepPinnedClips}\u001f{_app.TranslatorReady}\u001f"
            + $"{_app.TranslationTarget.Code}|{_app.Clips.Pinned.Count}:{_app.Clips.Recent.Count}|"
            + string.Join(",", pinned.Select(e => e.Id)) + "|" + string.Join(",", recent.Select(e => e.Id)) + "|"
            + string.Join(",", pinned.Concat(recent).Select(e => _app.TranslationFor(e.Id)).OfType<ClipTranslation>()
                .Select(t => $"{t.ClipId}:{t.Target}:{t.Status}:{t.Quality}:{t.Text.Length}"));
        if (_renderKey == key) return;
        _renderKey = key;
        SetRows(pinned.Concat(recent));
        var liveIds = pinned.Concat(recent).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _rows.Keys.Where(id => !liveIds.Contains(id)).ToArray()) _rows.Remove(id);
        PinPrompt.Visibility = _app.ClipPinPromptVisible ? Visibility.Visible : Visibility.Collapsed;
        FooterText.Text = $"{_app.Clips.Recent.Count} / {ClipStore.Capacity} · {_app.Clips.Pinned.Count} pinned · {(_app.Settings.KeepPinnedClips && !_app.PinsReadOnly ? "pins kept encrypted" : "memory only")}";
        ClearHistoryButton.IsEnabled = _app.Clips.Recent.Count > 0;
        ClearAllButton.IsEnabled = ClearHistoryButton.IsEnabled || _app.Clips.Pinned.Count > 0;
        EmptyText.Text = query.Trim().Length > 0 || FilterBox.SelectedIndex != 0
            ? "No matching clips."
            : "Copy something to see it here.";
        EmptyState.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }
    private void SetRows(System.Collections.Generic.IEnumerable<ClipEntry> entries)
    {
        Rows.Clear();
        foreach (var entry in entries)
        {
            if (!_rows.TryGetValue(entry.Id, out var row)) _rows[entry.Id] = row = new ClipRow(entry);
            row.Update(entry, _app.TranslationFor(entry.Id), _app.TranslatorReady, _app.TranslationTarget.Code);
            Rows.Add(row);
        }
    }
    private ClipEntry? Entry(object? sender) => sender is FrameworkElement { Tag: string id } ? _app.Clips.Get(id) : null;
    private void Panel_Loaded(object sender, RoutedEventArgs e) => Refresh();
    private void Filters_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        Refresh();
        if (ClipList.Template.FindName("HistoryScroll", ClipList) is ScrollViewer history) history.ScrollToTop();
    }

    private void History_Wheel(object sender, MouseWheelEventArgs e)
    {
        // WPF rounds even the smallest touchpad movement up to a full wheel notch.
        if (Math.Abs(e.Delta) >= Mouse.MouseWheelDeltaForOneLine) return;
        var history = (ScrollViewer)sender;
        int lines = SystemParameters.WheelScrollLines;
        double distance = lines < 0 ? history.ViewportHeight : 16.0 * lines;
        history.ScrollToVerticalOffset(history.VerticalOffset - distance * e.Delta / Mouse.MouseWheelDeltaForOneLine);
        e.Handled = true;
    }
    private void Paste_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _ = _app.GuardAsync(() => _app.PasteClipAsync(entry, false)); }
    private void Copy_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _app.CopyClip(entry, false); }
    private void Translate_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _app.TranslateClip(entry.Id); }
    private void CopyTranslation_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _app.CopyTranslation(entry.Id); }
    private void PasteTranslation_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _ = _app.GuardAsync(() => _app.PasteTranslationAsync(entry.Id)); }
    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (Entry(sender) is not { } entry) return;
        if (entry.Pinned) _app.UnpinClip(entry.Id); else _app.PinClip(entry.Id);
        Refresh();
    }
    private void Remove_Click(object sender, RoutedEventArgs e) { if (Entry(sender) is { } entry) _app.RemoveClip(entry.Id); Refresh(); }
    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (Entry(sender) is not { } entry) return;
        if (entry.Kind == ClipKind.Image && entry.Png is { } png) _app.ShowDropImageTargets(this, png);
        else _app.ShowDropTargets(this, entry.Files ?? Array.Empty<string>(), entry.Text);
    }
    private async void PinPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string choice } && bool.TryParse(choice, out var keep))
            await _app.GuardAsync(() => _app.ChooseKeepPinnedClipsAsync(keep));
        Refresh();
    }
    private void ClearHistory_Click(object sender, RoutedEventArgs e) => _app.ClearClipHistory(keepPins: true);
    private void ClearAll_Click(object sender, RoutedEventArgs e) => _app.ClearClipHistory(keepPins: false);

    private void Panel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (SearchBox.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down && Rows.Count > 0)
        {
            ClipList.SelectedIndex = e.Key == Key.Down ? 0 : Rows.Count - 1;
            ClipList.ScrollIntoView(ClipList.SelectedItem);
            if (ClipList.ItemContainerGenerator.ContainerFromIndex(ClipList.SelectedIndex) is ListBoxItem item) item.Focus();
            else ClipList.Focus();
            e.Handled = true;
            return;
        }
        // A selection can outlive focus. Never take editing keys from the search box or a row button.
        var row = e.OriginalSource switch
        {
            ListBoxItem { DataContext: ClipRow focused } => focused,
            ListBox { SelectedItem: ClipRow selected } => selected,
            _ => null
        };
        if (row is null || _app.Clips.Get(row.Id) is not { } entry) return;
        if (e.Key == Key.Enter)
        {
            _ = _app.GuardAsync(() => _app.PasteClipAsync(entry, Keyboard.Modifiers.HasFlag(ModifierKeys.Control))); e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.C) { _app.CopyClip(entry, false); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.P)
        { if (entry.Pinned) _app.UnpinClip(entry.Id); else _app.PinClip(entry.Id); Refresh(); e.Handled = true; }
        else if (e.Key == Key.Delete) { _app.RemoveClip(entry.Id); Refresh(); e.Handled = true; }
    }

    public sealed class ClipRow
    {
        private ClipEntry _entry;
        private ClipTranslation? _translation;
        private bool _canTranslate;
        private BitmapSource? _thumbnail;
        public string Id => _entry.Id;
        public string Section => _entry.Pinned ? "PINNED" : "RECENT";
        public ClipKind Kind => _entry.Kind;
        public string Preview => _entry.Kind switch
        {
            ClipKind.Text => _entry.Text ?? "",
            ClipKind.Image => $"Image · {_entry.Width} × {_entry.Height}",
            ClipKind.Files => _entry.Files is { Length: > 1 } files ? $"{System.IO.Path.GetFileName(files[0])} and {files.Length - 1} more" : System.IO.Path.GetFileName(_entry.Files?.FirstOrDefault() ?? "File"),
            _ => ""
        };
        public string PinLabel => _entry.Pinned ? "Unpin" : "Pin";
        public BitmapSource? Thumbnail
        {
            get
            {
                if (_entry.Kind != ClipKind.Image || _entry.Png is null) return null;
                return _thumbnail ??= ClipboardImages.Thumbnail(_entry.Png);
            }
        }
        public Visibility TranslateVisibility => _canTranslate ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TranslationVisibility => _translation is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility TranslationTextVisibility => _translation is { Status: TranslationStatus.Done } ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TranslationActionsVisibility => TranslationTextVisibility;
        public string TranslationText => _translation?.Text ?? "";
        /// <summary>From and to, such as "ES → EN"; the source is left out when the Translate button ran on unsure text.</summary>
        public string TranslationLabel => _translation is null ? "" :
            $"{(TranslationLanguages.Find(_translation.Source)?.Short is { } from ? from + " → " : "→ ")}{TranslationLanguages.Find(_translation.Target)?.Short}";
        public string TranslationNote => _translation switch
        {
            { Status: TranslationStatus.Working } => "Translating…",
            { Status: TranslationStatus.Failed, Error: var error } => error,
            { Quality: TranslationQuality.Check } => "Check this one: the translator wasn't sure.",
            { Quality: TranslationQuality.ShortPhrase } => "Short phrases can mean several things.",
            _ => "",
        };
        internal ClipRow(ClipEntry entry) => _entry = entry;
        internal void Update(ClipEntry entry, ClipTranslation? translation, bool translatorReady, string target)
        {
            _entry = entry;
            _translation = translation;
            _canTranslate = translatorReady && entry.Kind == ClipKind.Text &&
                (translation is null or { Status: TranslationStatus.Failed } ||
                 translation.Status == TranslationStatus.Done && translation.Target != target);
        }
    }
}
