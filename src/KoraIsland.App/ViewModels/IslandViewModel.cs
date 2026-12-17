using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.ViewModels;
internal sealed partial class IslandViewModel(AppController app) : INotifyPropertyChanged
{
    private AppController App => app;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Synchronizing { get; private set; }
    public bool Seeking { get; set; }
    private double _position;
    private IslandAlert? Alert => app.Alerts.Current;
    private bool Playing => app.Settings.MediaEnabled && app.Media.Current.Available;
    private bool Dictating => app.Dictation.Active;
    private bool Timing => !Dictating && app.CountdownTimer is not null;
    public string DictationLabel => app.Dictation.State switch
    {
        DictationState.Listening => "Listening…",
        DictationState.Transcribing => "Transcribing…",
        _ => "Ready to dictate"
    };
    public string CompactSymbol => Alert?.Symbol ?? (Dictating ? "●" : Timing ? "◷" : Playing ? "♫" : "●");
    public string CompactTitle => Alert?.Title ?? (Dictating ? (app.Dictation.LiveText.Length > 0 && !LiveWords ? DictationMessage.Tail(app.Dictation.LiveText, 40) : DictationLabel) : Timing ? app.TimerTitle : Playing ? app.Media.Current.Title : "Kora Island");
    public bool MotionEnabled => !app.Settings.ReducedMotion && SystemParameters.ClientAreaAnimation;
    public bool CompactTitleScrollingEnabled => MotionEnabled && Alert is null && !Dictating && !Timing && Playing;
    public string CompactTail => Alert is not null || !app.Settings.ShowClock ? "" : CornerClock ? WeatherShort
        : WeatherPrefix + DateTime.Now.ToString(app.Settings.Clock24Hour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
    private bool ShowArt => Alert is null && !Dictating && !Timing && Playing && Artwork is not null;
    public Visibility CompactArtVisibility => ShowArt ? Visibility.Visible : Visibility.Collapsed;
    internal bool LakeMark => HasLandscape && !app.State.HasAlert && !Dictating && !Timing && !Playing && app.Live is null;
    public Visibility CompactSymbolVisibility => ShowArt || LakeMark ? Visibility.Collapsed : Visibility.Visible;
    // Live output bars replace the clock while media is the current activity.
    // The recording pill has its own big spectrum, so the header stays clean while it shows.
    // Opened, the header's right side becomes its Close label instead.
    private bool IsOpen => app.State.Mode == IslandMode.Expanded;
    public Visibility CloseVisibility => IsOpen ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BarsVisibility => Alert is null && !HudShown && !IsOpen && !Timing && (Dictating || Playing) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TailVisibility => BarsVisibility == Visibility.Visible || HudShown || IsOpen ? Visibility.Collapsed : Visibility.Visible;
    public string PreviewTitle => Alert?.Title ?? (Dictating ? DictationLabel : Timing ? app.TimerTitle : Playing ? app.Media.Current.Title : "A little space for everything.");
    public string PreviewBody
    {
        get
        {
            if (Alert is { } alert) return alert.Detail;
            if (Dictating) return app.Dictation.LiveText.Length > 0
                ? DictationMessage.Tail(app.Dictation.LiveText, 70) : "Speak naturally. Click to stop or cancel.";
            if (app.CountdownTimer is { } timer)
            {
                var time = TimerInput.Format(timer.RemainingAt(DateTimeOffset.UtcNow));
                return timer.State == TimerState.Paused ? $"{time} · Paused" : $"{time} remaining";
            }
            if (Playing) return MediaArtist == app.Media.Current.Source ? MediaArtist : $"{MediaArtist} · {app.Media.Current.Source}";
            return "Music, files and notes, one click away.";
        }
    }
    public Visibility PreviewVisibility => app.State.Mode == IslandMode.Preview ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ExpandedVisibility => app.State.Mode == IslandMode.Expanded ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Panel(IslandModule module) => app.State.Module == module ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MediaVisibility => Panel(IslandModule.Media);
    public Visibility ShelfVisibility => Panel(IslandModule.Shelf);
    public Visibility ClipboardVisibility => Panel(IslandModule.Clipboard);
    public Visibility NotesVisibility => Panel(IslandModule.Notes);
    public Visibility DictationVisibility => Panel(IslandModule.Dictation);
    private static readonly IslandModule[] Modules = Enum.GetValues<IslandModule>();
    public int ModuleTabColumns => Modules.Count(app.Settings.ModuleEnabled);
    public double ModuleTabWidth => ModuleTabColumns * 34;
    private Visibility Tab(IslandModule module) => app.Settings.ModuleEnabled(module) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MediaTabVisibility => Tab(IslandModule.Media);
    public Visibility ShelfTabVisibility => Tab(IslandModule.Shelf);
    public Visibility ClipboardTabVisibility => Tab(IslandModule.Clipboard);
    public Visibility DictationTabVisibility => Tab(IslandModule.Dictation);
    public Visibility WeatherTabVisibility => Tab(IslandModule.Weather);
    public Visibility TimersTabVisibility => Tab(IslandModule.Timers);
    public Visibility DropTabVisibility => Tab(IslandModule.Drop);
    public Visibility ControlsTabVisibility => Tab(IslandModule.Controls);
    public Visibility TimersVisibility => Panel(IslandModule.Timers);
    public Visibility DropVisibility => Panel(IslandModule.Drop);
    public Visibility ControlsVisibility => Panel(IslandModule.Controls);
    public bool TimersSelected => app.State.Module == IslandModule.Timers;
    public bool DropSelected => app.State.Module == IslandModule.Drop;
    public bool ControlsSelected => app.State.Module == IslandModule.Controls;
    public bool DictationSelected => app.State.Module == IslandModule.Dictation;
    public bool DictationEnabled => app.Settings.DictationEnabled;
    public bool DictationReady => app.Dictation.Connected;
    public string DictationStatus => app.Dictation.Status;
    public string DictationButton => app.Dictation.State == DictationState.Listening ? "■  Stop & transcribe" : "●  Start dictation";
    public bool CanCancelDictation => Dictating;
    public string DictationHeadline => app.Dictation.Connected ? DictationLabel : "Voice engine not connected";
    public IReadOnlyList<string> TranscriptItems => app.Dictation.Transcripts.Items.ToArray();
    public Visibility EmptyTranscriptsVisibility => app.Dictation.Transcripts.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool ClipboardSelected => app.State.Module == IslandModule.Clipboard;
    public bool NotesSelected => app.State.Module == IslandModule.Notes;
    public bool ClipboardEnabled => app.Settings.ClipboardEnabled;
    public bool MediaSelected => app.State.Module == IslandModule.Media;
    public bool ShelfSelected => app.State.Module == IslandModule.Shelf;
    public bool MediaEnabled => app.Settings.MediaEnabled;
    public bool ShelfEnabled => app.Settings.ShelfEnabled;
    public string Footer => app.LastError.Length > 0 ? app.LastError
        : app.StorageWarning is { Length: > 0 } warning ? warning
        : app.Settings.BatteryEnabled && app.Battery.Current.Present ? app.Battery.Current.Summary : "";
    public Visibility FooterVisibility => string.IsNullOrEmpty(Footer) ? Visibility.Collapsed : Visibility.Visible;
    public string MediaTitle => app.Media.Current.Title;
    public string MediaArtist => app.Media.Current.Artist;
    public string OpenPlayerLabel => MusicPlayer.OpenLabel(app.Settings.MusicPlayer);
    public string OpenPlayerTip => $"{OpenPlayerLabel}\n{MediaTitle} · {MediaArtist}";
    public Visibility PlayerVisibility => Show(Playing);
    public Visibility EmptyPlayerVisibility => Show(!Playing && !HasLandscape);
    public string MediaStatus => app.Media.Current.Status;
    public string PlaybackLabel => app.Media.Current.Playing ? "NOW PLAYING" : MediaStatus.ToUpperInvariant();
    public string MediaSourceLabel => app.Media.Current.Source == MediaArtist ? "" : app.Media.Current.Source;
    public ImageSource? Artwork => app.Media.Current.Artwork;
    public Visibility ArtworkFallback => Artwork is null ? Visibility.Visible : Visibility.Collapsed;
    public bool CanToggle => app.Media.Current.CanToggle;
    public bool CanPrevious => app.Media.Current.CanPrevious;
    public bool CanNext => app.Media.Current.CanNext;
    public bool CanSeek => app.Media.Current.CanSeek;
    public string PlaySymbol => app.Media.Current.Playing ? "\uE769" : "\uE768";
    public string PlayLabel => app.Media.Current.Playing ? "Pause" : "Play";
    public IReadOnlyList<MediaSource> MediaSources => app.Media.Sources;
    public string SelectedMediaId => app.Media.SelectedId;
    public double MediaMinimum => app.Media.Current.StartSeconds;
    public double MediaMaximum => Math.Max(MediaMinimum + 1, app.Media.Current.EndSeconds);
    public double MediaPosition => _position;
    public string MediaElapsed => app.Media.Current.EndSeconds > MediaMinimum ? HudFormat.Elapsed(TimeSpan.FromSeconds(Math.Max(0, _position - MediaMinimum))) : "—";
    public string MediaDuration => app.Media.Current.EndSeconds > MediaMinimum ? HudFormat.Elapsed(TimeSpan.FromSeconds(app.Media.Current.EndSeconds - MediaMinimum)) : "No timeline";
    public IReadOnlyList<ShelfEntry> ShelfItems => app.Shelf.Items;
    public string ShelfCount => $"{app.Shelf.Count} / {FileShelf.Capacity} items";
    public Visibility EmptyShelfVisibility => Show(!HasShelfItems);
    public bool HasShelfItems => app.Shelf.Count > 0;

    // The property set is fixed. Reuse the same notifications for each tick and integration update.
    private static readonly PropertyChangedEventArgs[] DisplayChanges = typeof(IslandViewModel).GetProperties()
        .Where(p => p.Name is not (nameof(MediaSources) or nameof(SelectedMediaId) or nameof(ShelfItems)
            or nameof(TranscriptItems) or nameof(Synchronizing) or nameof(Seeking)))
        .Select(p => new PropertyChangedEventArgs(p.Name)).ToArray();
    private static readonly PropertyChangedEventArgs SourcesChanged = new(nameof(MediaSources));
    private static readonly PropertyChangedEventArgs SelectionChanged = new(nameof(SelectedMediaId));
    private static readonly PropertyChangedEventArgs ShelfChanged = new(nameof(ShelfItems));
    private static readonly PropertyChangedEventArgs TranscriptsChanged = new(nameof(TranscriptItems));
    public void RefreshShelf() => PropertyChanged?.Invoke(this, ShelfChanged);

    public void Refresh(bool sources = false, bool shelf = false, bool clips = false, bool dictation = false)
    {
        Synchronizing = true;
        try
        {
            if (!Seeking) _position = app.Media.Current.EstimatedPosition;
            // The collections are explicitly refreshed only when their integration changes.
            foreach (var change in DisplayChanges)
                if (!Seeking || change.PropertyName != nameof(MediaPosition)) PropertyChanged?.Invoke(this, change);
            if (sources) { PropertyChanged?.Invoke(this, SourcesChanged); PropertyChanged?.Invoke(this, SelectionChanged); }
            if (shelf) RefreshShelf();
            if (dictation) PropertyChanged?.Invoke(this, TranscriptsChanged);
        }
        finally { Synchronizing = false; }
    }
}
