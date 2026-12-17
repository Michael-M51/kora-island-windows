using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>
/// The island's Voice tab. Dictate binds to the island's view model; History and Meeting talk to Kora Voice
/// directly and follow its events, so a dictation made anywhere shows up here as soon as it's saved.
/// </summary>
public partial class VoicePanel : UserControl
{
    private const int PageSize = 50;
    private AppController _app = null!;
    private readonly List<HistoryItem> _entries = new();
    private readonly ObservableCollection<HistoryItem> _shown = new();
    private readonly MediaPlayer _player = new();
    private HistoryItem? _playing;
    private bool _historyLoaded, _hasMore, _loading, _meetingOn, _meetingBusy;

    public VoicePanel()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _shown;
        _player.MediaEnded += (_, _) => StopPlayback();
        _player.MediaFailed += (_, _) => { StopPlayback(); Status("That recording couldn't be played."); };
    }

    internal void Attach(AppController app)
    {
        _app = app;
        app.Dictation.EngineEvent += OnEngineEvent;
        app.Dictation.Changed += () =>
        {
            // A reconnected engine may have a different history (or none, if it was off).
            if (!app.Dictation.Connected) { _historyLoaded = false; return; }
            if (HistoryView.IsVisible && !_historyLoaded) _ = LoadHistoryAsync(reset: true);
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    private VoiceApi Api => _app.Dictation.Api;

    private void View_Checked(object sender, RoutedEventArgs e)
    {
        if (_app is null) return;
        DictateView.Visibility = DictateTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryView.Visibility = HistoryTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MeetingView.Visibility = MeetingTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void Refresh()
    {
        if (HistoryTab.IsChecked == true && !_historyLoaded) _ = LoadHistoryAsync(reset: true);
        if (MeetingTab.IsChecked == true) _ = SyncMeetingAsync();
    }

    // Dictate

    private void Toggle_Click(object sender, RoutedEventArgs e) => _app.ToggleDictation();
    private void Cancel_Click(object sender, RoutedEventArgs e) { _app.Collapse(); _app.Dictation.Cancel(); }
    private void Settings_Click(object sender, RoutedEventArgs e) { _app.Collapse(); _app.OpenSettings("VoiceGeneral"); }
    private void CopySession_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { Tag: string text }) { _app.CopyText(text); _app.Collapse(); } }
    private void RemoveSession_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { Tag: string text }) { _app.Dictation.Transcripts.Remove(text); _app.Refresh(dictation: true); } }

    // History

    private async Task LoadHistoryAsync(bool reset)
    {
        if (_loading || !_app.Dictation.Connected) { if (!_app.Dictation.Connected) Status("Kora Voice isn't connected."); return; }
        _loading = true;
        try
        {
            long? cursor = reset || _entries.Count == 0 ? null : _entries[^1].Entry.Id;
            var page = await Api.HistoryAsync(cursor, PageSize);
            if (reset) _entries.Clear();
            foreach (var entry in page.Entries.Where(e => _entries.All(x => x.Entry.Id != e.Id))) _entries.Add(new HistoryItem(entry));
            _hasMore = page.HasMore; _historyLoaded = true;
            Filter();
        }
        catch (VoiceEngineException e) { Status(e.Message); }
        finally { _loading = false; }
    }

    private void Filter()
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool starred = StarredOnly.IsChecked == true;
        var matches = _entries.Where(i => (!starred || i.Entry.Saved)
            && (query.Length == 0 || i.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _shown.Clear();
        foreach (var item in matches) _shown.Add(item);
        LoadMoreButton.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmpty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmpty.Text = _entries.Count == 0 ? "Nothing yet. Your dictations and meetings are saved here, with their recordings."
            : "No dictations match. Load more to search further back.";
        Status(query.Length > 0 || starred ? $"{matches.Count} of {_entries.Count} shown" : $"{_entries.Count} dictations{(_hasMore ? " (more to load)" : "")}");
    }

    private void Status(string text) => HistoryStatus.Text = text;
    private void Search_TextChanged(object sender, TextChangedEventArgs e) { if (_app is not null) Filter(); }
    private void StarredOnly_Changed(object sender, RoutedEventArgs e) { if (_app is not null) Filter(); }
    private async void LoadMore_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync(reset: false);

    private static HistoryItem? Item(object sender) => (sender as FrameworkElement)?.Tag as HistoryItem;

    private void CopyEntry_Click(object sender, RoutedEventArgs e) { if (Item(sender) is { } item) { _app.CopyText(item.Text); Status("Copied."); } }

    private async void Star_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        await Guard(() => Api.SetAsync("toggle_history_entry_saved", new { id = item.Entry.Id }));
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        Status("Transcribing again…");
        if (await Guard(() => Api.RetryAsync(item.Entry.Id))) Status("Transcribed again.");
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        if (_playing == item) StopPlayback();
        await Guard(() => Api.SetAsync("delete_history_entry", new { id = item.Entry.Id }));
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        bool same = _playing == item;
        StopPlayback();
        if (same) return;
        try
        {
            var path = await Api.AudioPathAsync(item.Entry.Id);
            if (!File.Exists(path)) { Status("This dictation's recording is no longer kept."); return; }
            _player.Open(new Uri(path)); _player.Play();
            _playing = item; item.Playing = true;
        }
        catch (VoiceEngineException error) { Status(error.Message); }
    }

    private void StopPlayback()
    {
        _player.Stop(); _player.Close();
        if (_playing is not null) _playing.Playing = false;
        _playing = null;
    }

    private async Task<bool> Guard(Func<Task> action)
    {
        try { await action(); return true; }
        catch (VoiceEngineException e) { Status(e.Message); return false; }
    }

    /// <summary>Keeps the loaded history in step with the engine without reloading it.</summary>
    private void OnHistoryUpdate(VoiceHistoryUpdate update)
    {
        if (!_historyLoaded) return;
        switch (update.Action)
        {
            case "added" when update.Entry is { } added:
                if (_entries.All(i => i.Entry.Id != added.Id)) _entries.Insert(0, new HistoryItem(added));
                break;
            case "updated" when update.Entry is { } changed:
                int at = _entries.FindIndex(i => i.Entry.Id == changed.Id);
                if (at >= 0) _entries[at] = new HistoryItem(changed);
                break;
            case "deleted" when update.Id is { } gone:
                _entries.RemoveAll(i => i.Entry.Id == gone);
                break;
            case "toggled" when update.Id is { } id:
                int index = _entries.FindIndex(i => i.Entry.Id == id);
                if (index >= 0) _entries[index] = new HistoryItem(_entries[index].Entry with { Saved = update.Saved ?? !_entries[index].Entry.Saved });
                break;
            default: return;
        }
        Filter();
    }

    // Meeting

    private async Task SyncMeetingAsync()
    {
        if (!_app.Dictation.Connected || _meetingBusy) return;
        try
        {
            var support = await Api.SystemAudioAsync();
            _meetingOn = await Api.FlagAsync("is_meeting_recording");
            if (!support.Supported && !_meetingOn)
                MeetingStatus.Text = "Meetings require PC audio. " + support.Detail;
            ShowMeeting();
        }
        catch (VoiceEngineException e) { MeetingStatus.Text = e.Message; }
    }

    private void ShowMeeting()
    {
        MeetingHeadline.Text = _meetingBusy ? (_meetingOn ? "Transcribing the meeting…" : "Starting the recording…")
            : _meetingOn ? "Recording" : "Record a meeting";
        MeetingButton.Content = _meetingOn ? "■  Stop and save" : "●  Start recording";
        MeetingButton.IsEnabled = !_meetingBusy && _app.Dictation.Connected;
        CopyMeetingButton.IsEnabled = MeetingText.Text.Length > 0;
    }

    private async void Meeting_Click(object sender, RoutedEventArgs e)
    {
        if (_meetingBusy) return;
        _meetingBusy = true;
        ShowMeeting();
        try
        {
            if (!_meetingOn)
            {
                await Api.StartMeetingAsync();
                _meetingOn = true; MeetingText.Text = "";
                MeetingStatus.Text = "Recording PC audio and your microphone if available. Stop to save it to History.";
            }
            else
            {
                var result = await Api.StopMeetingAsync();
                _meetingOn = false;
                MeetingText.Text = result.Transcript;
                MeetingStatus.Text = result.HistoryId is not null ? "Saved to History."
                    : result.Transcript.Length > 0 ? "Couldn't save to History. Copy the transcript before starting another meeting."
                    : "No recording was saved. Check the audio device and available disk space.";
            }
        }
        catch (VoiceEngineException error) { MeetingStatus.Text = error.Message; }
        finally { _meetingBusy = false; ShowMeeting(); }
    }

    private void CopyMeeting_Click(object sender, RoutedEventArgs e) => _app.CopyText(MeetingText.Text);

    private void OnEngineEvent(string name, JsonElement payload)
    {
        switch (name)
        {
            case "history-update-payload" when VoiceJson.Read<VoiceHistoryUpdate>(payload) is { } update:
                OnHistoryUpdate(update); break;
            case "meeting-transcript-event" when _meetingOn && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("text", out var text):
                MeetingText.Text = text.GetString() ?? "";
                MeetingText.ScrollToEnd();
                ShowMeeting(); break;
        }
    }

    /// <summary>One row in History: the entry plus what the row shows.</summary>
    public sealed class HistoryItem(VoiceHistoryEntry entry) : INotifyPropertyChanged
    {
        private static readonly Brush Starred = new SolidColorBrush(Color.FromRgb(0xF4, 0xCC, 0x89));
        private bool _playing;
        public VoiceHistoryEntry Entry { get; } = entry;
        public string Text => Entry.Text.Length > 0 ? Entry.Text : "(nothing was heard)";
        public string Meta => Entry.When.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            + (Entry.PostProcessedText is { Length: > 0 } ? " · edited" : "");
        public string StarGlyph => Entry.Saved ? "" : "";
        public Brush StarBrush => Entry.Saved ? Starred : (Brush)Application.Current.FindResource("Muted");
        public string PlayGlyph => _playing ? "" : "";
        public bool Playing
        {
            get => _playing;
            set { _playing = value; PropertyChanged?.Invoke(this, new(nameof(PlayGlyph))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
