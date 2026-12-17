using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.App.ViewModels;
using KoraIsland.App.Views;
using KoraIsland.Core;

namespace KoraIsland.App;
internal sealed partial class AppController : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pulse;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly AtomicJsonStore<AppSettings> _settingsStore;
    private readonly AtomicJsonStore<ShelfSnapshot> _shelfStore;
    private readonly AtomicJsonStore<NotesSnapshot> _notesStore;
    private bool _shelfReady;
    private readonly CancellationTokenSource _stop = new();
    private IslandWindow? _window;
    private SettingsWindow? _settingsWindow;
    private TrayService? _tray;
    private (IslandMode, IslandModule, int, bool, bool)? _lastLayout;
    private DateTimeOffset? _hiddenUntil;
    private DateTimeOffset _revealUntil, _errorUntil;
    private bool _livePreview, _refreshing, _autoReveal, _modelChecked;
    private bool _disposed, _exiting, _lowBatteryNotified, _batteryInitialized;
    public AppSettings Settings { get; private set; }
    public IslandState State { get; } = new();
    public AlertQueue Alerts { get; } = new();
    public FileShelf Shelf { get; } = new();
    public string Notes { get; set; } = "";
    public bool NotesReadOnly => _notesStore.IsReadOnly;
    public bool PinsReadOnly => _clipPinsStore is null or { IsReadOnly: true };
    public string StorageWarning => _settingsStore.IsReadOnly ? "Settings unavailable. Restart Kora to reload them."
        : State.Module switch
        {
            IslandModule.Notes when NotesReadOnly => "Notes unavailable. Restart Kora to reload them.",
            IslandModule.Shelf when _shelfStore.IsReadOnly => "Shelf changes are temporary. Restart Kora to reload.",
            IslandModule.Clipboard when PinsReadOnly => "Saved pins unavailable. Restart Kora to reload them.",
            IslandModule.Timers when _timerService?.IsReadOnly == true => "Timers are temporary. Restart Kora to reload.",
            IslandModule.Drop when Drop.IsReadOnly => "Pairing changes are temporary. Restart Kora to reload.",
            _ => ""
        };
    public AudioService Audio { get; }
    public MediaService Media { get; }
    public BatteryService Battery { get; }
    public DisplayService Displays { get; }
    public DictationService Dictation { get; }
    public CompanionService Companions { get; }
    public IslandViewModel ViewModel { get; }
    public string LastError { get; private set; } = "";
    public bool AlertsPaused => Alerts.Paused;
    public bool IsExiting => _exiting;
    public event Action? LayoutRequested;
    public AppController(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _settingsStore = new(Path.Combine(AppLog.DataDirectory, "settings.json"));
        _shelfStore = new(Path.Combine(AppLog.DataDirectory, "shelf.json"));
        _notesStore = new(Path.Combine(AppLog.DataDirectory, "notes.json"));
        Notes = _notesStore.Load(() => new("")).Value.Text ?? "";
        var config = _settingsStore.Load(() => new());
        Settings = config.Value.Normalize();
        if (config.Recovered) AppLog.Write("Settings.Recovered");
        Audio = new(dispatcher); Media = new(dispatcher); Battery = new(dispatcher);
        Displays = new(dispatcher); Dictation = new(dispatcher);
        // Read before anything saves settings: the older key is dropped on the next save.
        Dictation.ImportFrom = LegacyVoiceData.ImportFolder(Path.Combine(AppLog.DataDirectory, "settings.json"));
        ViewModel = new(this);
        Audio.Changed += OnAudio;
        Audio.Failed += ShowError;
        Media.Changed += () => Refresh(sources: true);
        Media.Failed += ShowError;
        Battery.Changed += OnBattery;
        Displays.ForegroundChanged += UpdateSuppression;
        Dictation.Changed += OnDictation;
        Dictation.EngineEvent += (name, payload) =>
        {
            // Older voice data that couldn't be brought over when Kora Voice moved to its own folder.
            if (name == "migration-failed")
                Alerts.Push("voice-migration", "Voice history wasn't brought over", payload.ValueKind == System.Text.Json.JsonValueKind.String
                    ? payload.GetString() ?? "" : "Kora Voice started fresh. Your earlier data is untouched.", "!", 85, TimeSpan.FromSeconds(10), IslandModule.Dictation);
        };
        Dictation.TextArrived += text =>
        {
            Alerts.Push("dictation", "Dictated", text, "✎", 45, TimeSpan.FromSeconds(3), IslandModule.Dictation);
            Refresh(dictation: true);
        };
        InitializeExtras(dispatcher);
        Companions = new CompanionService(this, dispatcher);
        _pulse = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), dispatcher);
        _pulse.Stop();
        InitializeClipboard();
        InitializeTranslator();
        InitializeControls(dispatcher);
        InitializeDrop(dispatcher);
    }
    public void Attach(IslandWindow window)
    {
        _window = window;
        Companions.AttachIsland(window);
        _tray = new TrayService(this);
    }
    public async Task InitializeAsync()
    {
        UpdateSuppression();
        InitializeTimers();
        Audio.SetEnabled(Settings.AudioEnabled); Battery.SetEnabled(Settings.BatteryEnabled);
        if (Settings.PersistShelf)
        {
            var saved = _shelfStore.Load(() => new(Array.Empty<string>()));
            try { await Shelf.AddAsync(saved.Value.Paths ?? Array.Empty<string>(), _stop.Token); }
            catch (OperationCanceledException) when (_exiting) { return; }
        }
        _shelfReady = true;
        await Media.SetEnabledAsync(Settings.MediaEnabled);
        if (_exiting) return;
        Dictation.Configure(Settings.DictationEnabled);
        StartExtras();
        ApplyControlsSettings();
        await Drop.ApplyAsync(Settings);
        if (_exiting) return;
        _pulse.Start();
        Tick(); Refresh(sources: true, shelf: true);
        _window?.ApplySettings();
    }
    private void Tick()
    {
        if (_disposed) return;
        if (_hiddenUntil is { } hidden && DateTimeOffset.UtcNow >= hidden)
        { _hiddenUntil = null; State.ManuallyHidden = false; }
        if (!string.IsNullOrEmpty(LastError) && DateTimeOffset.UtcNow >= _errorUntil) LastError = "";
        UpdateSuppression(); Drop.SaveDirty(); ExpireLive(); Refresh();
    }
    private void OnAudio(AudioSnapshot audio, bool alert)
    {
        if (alert)
            Alerts.Push("audio", audio.Muted ? "Sound muted" : $"Volume {Math.Round(audio.Volume)}%", audio.Device,
                "◖", 40, TimeSpan.FromSeconds(2.5), State.Module);
        Refresh();
    }
    private void OnDictation()
    {
        if (Dictation.Connected && !_modelChecked) { _modelChecked = true; _ = OfferModelAsync(); }
        UpdateLivePreview();
        if (Dictation.State == DictationState.Error)
            Alerts.Push("dictation", "Dictation failed", "The voice engine could not finish. Its history keeps the recording for a retry.", "!", 85, TimeSpan.FromSeconds(6), IslandModule.Dictation);
        Refresh(dictation: true);
    }
    /// <summary>
    /// While you dictate the island drops into the engine's recording pill, and while a translation runs or waits
    /// to be used, into its card. Either stays down until it's done, even when the pointer leaves.
    /// </summary>
    private void UpdateLivePreview()
    {
        bool live = (Dictation.Active || Live is not null) && !State.Expanded;
        if (live != _livePreview)
        {
            _livePreview = live;
            State.Preview = live;
        }
    }
    /// <summary>First run: with no speech model downloaded yet, open Settings at Voice > Models so one can be picked.</summary>
    private async Task OfferModelAsync()
    {
        try
        {
            var models = await Dictation.Api.ModelsAsync();
            if (!models.Any(m => m.IsDownloaded)) OpenSettings("VoiceModels");
        }
        catch (VoiceEngineException e) { AppLog.Write("Dictation.ModelCheck", e); _modelChecked = false; }
    }
    private void OnBattery(BatterySnapshot old, BatterySnapshot battery)
    {
        if (Settings.BatteryAlerts && battery.Present)
        {
            if (_batteryInitialized && old.Present && old.PluggedIn != battery.PluggedIn)
                Alerts.Push("battery", battery.PluggedIn ? "Power connected" : "On battery", battery.Summary, "▰", 50,
                    TimeSpan.FromSeconds(4), State.Module);
            if (!battery.PluggedIn && battery.Percent is { } level && level <= Settings.LowBatteryPercent && !_lowBatteryNotified)
            {
                _lowBatteryNotified = true;
                Alerts.Push("battery-low", "Low battery", battery.Summary, "▰", 80, TimeSpan.FromSeconds(8), State.Module);
            }
            if (battery.PluggedIn || battery.Percent > Settings.LowBatteryPercent + 5) _lowBatteryNotified = false;
        }
        _batteryInitialized = true; Refresh();
    }
    public void Refresh(bool sources = false, bool shelf = false, bool clips = false, bool dictation = false)
    {
        if (_disposed) return;
        if (_refreshing)
        {
            // Something reacted to this refresh by asking for another; run it next instead of nesting.
            _dispatcher.InvokeAsync(() => Refresh(sources, shelf, clips, dictation), DispatcherPriority.Background);
            return;
        }
        _refreshing = true;
        try { RefreshCore(sources, shelf, clips, dictation); }
        finally { _refreshing = false; }
    }
    private void RefreshCore(bool sources, bool shelf, bool clips, bool dictation)
    {
        if (!Settings.ModuleEnabled(State.Module)) State.Module = Settings.MediaEnabled ? IslandModule.Media : IslandModule.Notes;
        State.HasAlert = Alerts.Current is not null;
        State.PeekEnabled = Settings.FullscreenPeek;
        State.AlwaysPeek = Settings.AlwaysPeek;
        State.StayDown = Settings.AlwaysPeek && Settings.StayDown;
        // At rest as a notch, only dictation and important alerts (low battery, errors) drop it down.
        bool reveal = Dictation.Active || Live is not null || Alerts.Current is { Priority: >= 80 };
        if (reveal != _autoReveal)
        {
            _autoReveal = reveal;
            if (reveal) State.PeekRevealed = true;
            else if (!State.Expanded && !State.Preview && _window?.IsMouseOver != true) State.PeekRevealed = false;
        }
        State.HasActivity = Dictation.Active || CountdownTimer is not null || (Settings.MediaEnabled && Media.Current.Available);
        UpdateExtras();
        // About to swap what the island shows: let it keep a picture of what it shows now, to fade out.
        if (_lastLayout is { } shown && (shown.Item1, shown.Item2, shown.Item4) != (State.Mode, State.Module, State.Suppressed)) _window?.HoldOutgoing();
        ViewModel.Refresh(sources, shelf, clips, dictation);
        _window?.UpdateMeter();
        _window?.RefreshPanels();
        Companions.UpdateEnvironment();
        // The forecast can arrive after opening Weather. Preview content can also change without a mode switch.
        int layoutSize = State.Mode == IslandMode.Preview ? ViewModel.PreviewHeight
            : State.Mode == IslandMode.Expanded && State.Module == IslandModule.Weather ? ViewModel.WeatherHeight : 0;
        var layout = (State.Mode, State.Module, layoutSize, State.Suppressed, ShowCountdown);
        if (layout != _lastLayout) { _lastLayout = layout; LayoutRequested?.Invoke(); }
        else if (ViewModel.LiveCard) _window?.ResizeLiveCard();
        // No animation loop while static. The only idle fallback tick is once every 30 seconds.
        // Seconds tick while the playback position (and so the lyric line) is on screen.
        bool playbackVisible = State.Mode == IslandMode.Expanded && State.Module == IslandModule.Media
            || State.Mode == IslandMode.Preview && ViewModel.PreviewMedia && CurrentLyrics.Count > 0;
        var interval = State.HasAlert || TimerPulseRequired || Live is not null
            || playbackVisible && Media.Current.Playing || _hiddenUntil is not null || !string.IsNullOrEmpty(LastError)
            ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(30);
        if (_pulse.Interval != interval) _pulse.Interval = interval;
    }
    public void UpdateSuppression()
    {
        if (_disposed) return;
        var display = Displays.Select(Settings.MonitorId);
        bool suppress = Settings.SuppressFullscreen && DateTimeOffset.UtcNow > _revealUntil
            && display is not null && Displays.IsForegroundFullscreen(display);
        SetFullscreenSuppressed(suppress);
    }
    internal void SetFullscreenSuppressed(bool suppress)
    {
        if (State.Suppressed == suppress) return;
        State.Suppressed = suppress;
        if (suppress) State.Collapse();
        else if (!State.Expanded) RestoreActivityPreview();
        Refresh();
    }
    public void SetPreview(bool preview)
    {
        if (State.Expanded || State.ManuallyHidden) return;
        // Hovering the notch drops the island down; leaving collapses it back.
        if (State.NotchMode) State.PeekRevealed = preview || _autoReveal;
        // The recording pill and the translation card stay down whatever hovering does.
        State.Preview = (preview && Settings.HoverPreview) || _livePreview; Refresh();
    }
    public void Open(IslandModule module, bool activate = true)
    {
        if (!Settings.ModuleEnabled(module)) return;
        State.Open(module);
        _hiddenUntil = null;
        if (activate) { _revealUntil = DateTimeOffset.UtcNow.AddSeconds(30); State.Suppressed = false; }
        Refresh();
        if (activate) _window?.EnableInteraction();
    }
    public void OpenCurrent()
    {
        var module = Alerts.Current?.Module ?? (Dictation.Active ? IslandModule.Dictation : CountdownTimer is not null ? IslandModule.Timers : Settings.MediaEnabled && Media.Current.Available ? IslandModule.Media
            : State.Module);
        Open(module);
    }
    public void Collapse(bool restoreFocus = true)
    {
        // An explicit reveal over a fullscreen app lasts until the island is collapsed again.
        State.Collapse(); _revealUntil = default;
        RestoreActivityPreview();
        Refresh(); _window?.EndInteraction(restoreFocus);
    }
    private void RestoreActivityPreview()
    {
        // Collapse clears the visible state even when the recording, translation or important alert hasn't changed.
        if (_autoReveal) State.PeekRevealed = true;
        UpdateLivePreview();
        if (_livePreview) State.Preview = true;
    }
    /// <summary>Collapses first so focus returns to the app you were in; Kora Voice pastes into the foreground window.</summary>
    public void ToggleDictation() { Collapse(); Dictation.Toggle(); }
    public void CopyText(string text)
    {
        try { Clipboard.SetText(text); }
        catch (Exception e) { AppLog.Write("Clipboard.Copy", e); ShowError("The clipboard is busy. Try again."); }
    }
    public void NudgeVolume(int notches)
    {
        if (!Settings.AudioEnabled || !Settings.ScrollVolume || !Audio.Current.Available) return;
        Audio.Nudge(notches * 2);
    }
    public void Reveal()
    {
        State.ManuallyHidden = false; State.Suppressed = false; _hiddenUntil = null;
        _revealUntil = DateTimeOffset.UtcNow.AddSeconds(30);
        _window?.ApplySettings(); OpenCurrent();
    }
    public void ToggleVisibility()
    {
        if (State.Mode is IslandMode.Hidden or IslandMode.Peek) Reveal();
        else { State.Collapse(); State.ManuallyHidden = true; _hiddenUntil = null; Refresh(); _window?.EndInteraction(); }
    }
    /// <summary>Tucks the island into the notch, or brings it back down. Hovering the notch still drops it down meanwhile.</summary>
    public void ToggleMinimized()
    {
        State.Minimized = !State.Minimized;
        if (State.Minimized) Collapse(); else Refresh();
    }
    public void HideTemporarily()
    {
        State.Collapse(); State.ManuallyHidden = true; _hiddenUntil = DateTimeOffset.UtcNow.AddMinutes(15);
        Refresh(); _window?.EndInteraction();
    }
    public void ToggleAlerts()
    {
        Alerts.Paused = !Alerts.Paused;
        Alerts.Clear(); Refresh();
    }
    public async Task AddFilesAsync(string[] paths)
    {
        if (!Settings.ShelfEnabled) { ShowError("Enable the file shelf in Settings first."); return; }
        var result = await Shelf.AddAsync(paths, _stop.Token);
        Refresh(shelf: true);
        if (result.Invalid > 0 || result.LimitSkipped > 0)
            ShowError($"Added {result.Added}; skipped {result.Invalid} invalid paths and {result.LimitSkipped} over the shelf limit.");
        await PersistAsync();
    }
    public async Task RemoveFileAsync(string path)
    {
        Drop.Offers.RevokePath(path); Shelf.Remove(path); VisualService.ForgetThumbnail(path);
        Refresh(shelf: true); await PersistAsync();
    }
    public async Task ClearShelfAsync()
    {
        foreach (var entry in Shelf.Items) Drop.Offers.RevokePath(entry.Path);
        Shelf.Clear(); VisualService.ClearThumbnails();
        Refresh(shelf: true); await PersistAsync();
    }
    public async Task RefreshShelfAsync()
    {
        await Shelf.RefreshAsync(_stop.Token);
        VisualService.ClearThumbnails();
        Refresh(shelf: true);
    }
    /// <param name="page">A sidebar page such as <c>VoiceModels</c>; null keeps the window where it was.</param>
    public void OpenSettings(string? page = null)
    {
        if (_settingsWindow is null)
        {
            _window?.EnableInteraction();
            _settingsWindow = new SettingsWindow(this) { Owner = _window };
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; Collapse(); };
            _settingsWindow.Show();
        }
        else
        {
            // Activating a minimized window leaves it minimized; restoring returns it to normal or maximized, as it was.
            if (_settingsWindow.WindowState == WindowState.Minimized)
                Native.ShowWindow(new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle, Native.SwRestore);
            _settingsWindow.Activate();
        }
        if (page is not null) _settingsWindow.ShowPage(page);
    }
    public void NotifyTimer(string title, string detail) => _tray?.Notify(title, detail);
    public bool SettingsOpen => _settingsWindow is not null;
    public async Task<string?> SaveSettingsAsync(AppSettings settings)
    {
        if (_settingsStore.IsReadOnly) return StorageWarning;
        settings = settings.Normalize();
        var clashes = Shortcuts.Conflicts(HotkeyService.From(settings).ToDictionary(x => x.Label, x => x.Keys));
        if (clashes.Count > 0) return clashes[0];
        if (_window is not null && !_window.SetShortcuts(settings, out var error))
        {
            _window.SetShortcuts(Settings, out _); // keep the working set active
            return error;
        }
        try { await StartupService.SetAsync(settings.StartWithWindows); }
        catch (Exception e)
        {
            AppLog.Write("Startup.Save", e);
            _window?.SetShortcuts(Settings, out _);
            return "Windows could not change startup registration. Check Windows Settings > Apps > Startup and try again.";
        }
        var old = Settings;
        Settings = settings;
        ApplyExtrasSettings(old);
        ApplyClipboardSettings(old);
        ApplyTranslatorSettings(old);
        ApplyTimerSettings(old);
        ApplyControlsSettings();
        await Drop.ApplyAsync(Settings);
        ThemeManager.Apply(Settings);
        Audio.SetEnabled(Settings.AudioEnabled); Battery.SetEnabled(Settings.BatteryEnabled);
        await Media.SetEnabledAsync(Settings.MediaEnabled);
        Dictation.Configure(Settings.DictationEnabled);
        _window?.ApplySettings(); Refresh(sources: true, clips: true);
        try { await PersistAsync(); }
        catch (Exception e) { AppLog.Write("Settings.Save", e); return "The changes are active, but could not be saved to local storage."; }
        return null;
    }
    public Task PersistAsync() => PersistSnapshotAsync(notesOnly: false);
    public Task SaveNotesAsync() => PersistSnapshotAsync(notesOnly: true);
    private async Task PersistSnapshotAsync(bool notesOnly)
    {
        var settings = Settings;
        // An exit during startup must not replace a saved shelf with a partially inspected one.
        var shelf = !notesOnly && _shelfReady && !_shelfStore.IsReadOnly
            ? new ShelfSnapshot(settings.PersistShelf ? Shelf.Items.Select(x => x.Path).ToArray() : Array.Empty<string>()) : null;
        var notes = new NotesSnapshot(Notes);
        await _saveGate.WaitAsync();
        try
        {
            // Preserve write order across snapshots, but let independent files succeed if one is locked.
            await Task.WhenAll(
                notesOnly || _settingsStore.IsReadOnly ? Task.CompletedTask : Task.Run(() => _settingsStore.Save(settings)),
                shelf is null ? Task.CompletedTask : Task.Run(() => _shelfStore.Save(shelf)),
                NotesReadOnly ? Task.CompletedTask : Task.Run(() => _notesStore.Save(notes)));
        }
        finally { _saveGate.Release(); }
    }
    public void ShowError(string message)
    {
        LastError = message; _errorUntil = DateTimeOffset.UtcNow.AddSeconds(12);
        Alerts.Push("error", "Action unavailable", message, "!", 90, TimeSpan.FromSeconds(6), State.Module);
        Refresh();
    }
    public async Task GuardAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { AppLog.Write("Action.Failed", e); ShowError("The action could not finish. See the local log for its error code."); }
    }
    public async Task RestartAsync()
    {
        if (_exiting) return;
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The app's executable path is unavailable."))
        { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add("--restart-after");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var replacement = Process.Start(start) ?? throw new InvalidOperationException("The replacement app could not start.");
        await ExitAsync();
    }
    public async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true; _pulse.Stop(); _stop.Cancel();
        try { await PersistAsync(); } catch (Exception e) { AppLog.Write("Application.FinalSave", e); }
        await FlushTimersAsync();
        await FlushClipboardAsync();
        await Companions.FlushAsync();
        await Drop.DisposeAsync();
        _settingsWindow?.Close();
        Dispose(); _window?.Close(); Application.Current.Shutdown();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _pulse.Stop(); _stop.Cancel();
        DisposeTimers(); DisposeClipboard(); DisposeTranslator(); DisposeControls();
        Companions.Dispose(); _tray?.Dispose(); Dictation.Dispose(); DisposeExtras(); Media.Dispose(); Audio.Dispose(); Battery.Dispose(); Displays.Dispose();
        AppLog.Write("Application.Stopped");
    }
}
