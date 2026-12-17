using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;
using Windows.Devices.Geolocation;

namespace KoraIsland.App;

/// <summary>Mic indicator and mute, weather, lyrics and the album-art tint.</summary>
internal sealed partial class AppController
{
    private static readonly TimeSpan WeatherEvery = TimeSpan.FromMinutes(20);
    private DateTimeOffset _weatherAt;
    private (string Title, string Artist)? _lyricsTrack;
    private object? _tintedArt;
    private CancellationTokenSource? _lyricsFetch;
    private DateTimeOffset _lastSkip;
    private int _weatherGeneration;
    public MicMonitor Mic { get; private set; } = null!;
    /// <summary>Weather for each place in Settings, in order; the first is shown beside the clock.</summary>
    public IReadOnlyList<WeatherSnapshot> WeatherAll
    {
        get => _weatherAll;
        private set { _weatherAll = value; WeatherOthers = value.Skip(1).ToList(); }
    }
    private IReadOnlyList<WeatherSnapshot> _weatherAll = Array.Empty<WeatherSnapshot>();
    /// <summary>Every place after the first, kept as one list instance per fetch so bindings don't redraw each second.</summary>
    public IReadOnlyList<WeatherSnapshot> WeatherOthers { get; private set; } = Array.Empty<WeatherSnapshot>();
    public WeatherSnapshot? WeatherNow => WeatherAll.Count > 0 ? WeatherAll[0] : null;
    public string WeatherStatus { get; private set; } = "Weather is loading…";
    public IReadOnlyList<LyricLine> CurrentLyrics { get; private set; } = Array.Empty<LyricLine>();

    private void InitializeExtras(Dispatcher dispatcher)
    {
        Mic = new MicMonitor(dispatcher);
        Mic.Changed += started =>
        {
            if (started.Count > 0 && !Dictation.Active)
                Alerts.Push("mic", "Microphone on", string.Join(", ", started), "●", 35, TimeSpan.FromSeconds(3), State.Module);
            Refresh();
        };
        VisualService.ThumbnailReady += ThumbnailReady;
    }

    private int _thumbnailRefreshPending;
    private void ThumbnailReady()
    {
        if (Interlocked.Exchange(ref _thumbnailRefreshPending, 1) != 0) return;
        _dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref _thumbnailRefreshPending, 0);
            if (!_disposed) ViewModel.RefreshShelf();
        }, DispatcherPriority.Background);
    }

    private void StartExtras() => Mic.SetEnabled(Settings.MicIndicator);

    private void ApplyExtrasSettings(AppSettings old)
    {
        Mic.SetEnabled(Settings.MicIndicator);
        if (!Settings.ArtTint) { _tintedArt = null; ThemeManager.SetGlow(null); }
        if (!Settings.LyricsEnabled || !Settings.MediaEnabled) ClearLyrics();
        if (!old.WeatherPlaces.SequenceEqual(Settings.WeatherPlaces) || !old.WeatherLocations.SequenceEqual(Settings.WeatherLocations)
            || old.WeatherHere != Settings.WeatherHere || old.WeatherFahrenheit != Settings.WeatherFahrenheit || old.WeatherEnabled != Settings.WeatherEnabled)
            QueueWeather();
    }

    public void RunShortcut(string action)
    {
        switch (action)
        {
            case HotkeyService.ToggleIsland: ToggleVisibility(); break;
            case "OpenIsland": if (State.Expanded) Collapse(); else Reveal(); break;
            case "MinimizeIsland": ToggleMinimized(); break;
            case "PlayPause": _ = GuardAsync(() => Media.ControlAsync("toggle")); break;
            case "NextTrack": _ = GuardAsync(() => Media.ControlAsync("next")); break;
            case "PreviousTrack": _ = GuardAsync(() => Media.ControlAsync("previous")); break;
            case "MuteMic": ToggleMicMute(); break;
            // Focus stays in the app you are typing in, which is where the text will be pasted.
            case "Dictation": Dictation.Toggle(); break;
            case "Clipboard": Open(IslandModule.Clipboard); _window?.FocusClipboardSearch(); break;
            // Focus stays in the app with the selection, which is where Replace pastes.
            case LiveTranslation.ShortcutAction: _ = GuardAsync(TranslateSelectionAsync); break;
            case "OpenTimers": Open(IslandModule.Timers); break;
            case "StartTimer":
                if (Settings.TimersEnabled && StartTimer(TimeSpan.FromSeconds(Settings.LastTimerSeconds)) is null)
                    ShowError("Remove a timer to make room for another.");
                break;
            case "OpenDrop": Open(IslandModule.Drop); break;
            case "OpenSound": Open(IslandModule.Controls); break;
            case "NextOutput": CycleOutput(); break;
            case "BrightnessUp": NudgeBrightness(10); break;
            case "BrightnessDown": NudgeBrightness(-10); break;
        }
    }

    public void SuspendShortcuts(bool suspend) => _window?.SuspendShortcuts(suspend);

    /// <summary>Cheap per-refresh upkeep. Must never call Refresh itself.</summary>
    private void UpdateExtras()
    {
        var art = Media.Current.Artwork;
        if (Settings.ArtTint && !ReferenceEquals(art, _tintedArt))
        {
            _tintedArt = art;
            ThemeManager.SetGlow(Settings.MediaEnabled && Media.Current.Available ? VisualService.Tint(art) : null);
        }
        if (Settings.LyricsEnabled && Settings.MediaEnabled) FetchLyricsIfNewTrack();
        if (Settings.WeatherEnabled && DateTimeOffset.UtcNow - _weatherAt > WeatherEvery) QueueWeather();
        UpdateControls();
    }

    public void ToggleMicMute()
    {
        if (SoundControlService.MicMuted() is not { } muted) { ShowError("Couldn't read the microphone state."); return; }
        if (!SoundControlService.SetMicMuted(!muted))
        {
            ShowError("Couldn't change every microphone. Check your input devices.");
            return;
        }
        Alerts.Push("mic-mute", muted ? "Microphone on" : "Microphone muted", "All apps", muted ? "●" : "○", 40, TimeSpan.FromSeconds(2.5), State.Module);
        Refresh();
    }

    /// <summary>Swipe or shift-scroll sideways over the collapsed island to change track.</summary>
    public void Skip(int direction)
    {
        if (!Settings.SwipeSkip || !Settings.MediaEnabled || !Media.Current.Available) return;
        if (DateTimeOffset.UtcNow - _lastSkip < TimeSpan.FromMilliseconds(400)) return;
        _lastSkip = DateTimeOffset.UtcNow;
        _ = GuardAsync(() => Media.ControlAsync(direction > 0 ? "next" : "previous"));
    }

    private void ClearLyrics()
    {
        _lyricsTrack = null;
        _lyricsFetch?.Cancel();
        CurrentLyrics = Array.Empty<LyricLine>();
    }

    private void FetchLyricsIfNewTrack()
    {
        var media = Media.Current;
        if (media.LyricsTrack == _lyricsTrack) return;
        ClearLyrics();
        if (media.LyricsTrack is not { } track) return;
        _lyricsTrack = track;
        _ = FetchLyricsAsync(track.Title, track.Artist, media.EndSeconds - media.StartSeconds);
    }

    private async Task FetchLyricsAsync(string title, string artist, double duration)
    {
        using var fetch = _lyricsFetch = new CancellationTokenSource();
        try
        {
            var lines = await Task.Run(() => OnlineService.LyricsAsync(title, artist, duration, fetch.Token), fetch.Token);
            if (fetch.IsCancellationRequested) return;
            CurrentLyrics = lines;
            Refresh();
        }
        catch (Exception e) when (e is OperationCanceledException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException) { }
        catch (Exception e) { AppLog.Write("Lyrics.Fetch", e); }
        finally { if (ReferenceEquals(_lyricsFetch, fetch)) _lyricsFetch = null; }
    }

    /// <summary>Always runs after the current refresh, and only the newest request's result is kept.</summary>
    private void QueueWeather()
    {
        _weatherAt = DateTimeOffset.UtcNow;
        _dispatcher.InvokeAsync(() => _ = RefreshWeatherAsync(++_weatherGeneration), DispatcherPriority.Background);
    }

    private async Task RefreshWeatherAsync(int generation)
    {
        if (!Settings.WeatherEnabled) { WeatherAll = Array.Empty<WeatherSnapshot>(); WeatherStatus = "Weather is off"; Refresh(); return; }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            bool fahrenheit = Settings.WeatherFahrenheit;
            var saved = Settings.WeatherLocations;
            // Older settings kept plain names; those are still looked up by name until re-saved from the picker.
            var names = saved.Length == 0 ? Settings.WeatherPlaces : Array.Empty<string>();
            // The first saved city supplies the clock. Windows location is an optional extra.
            var lookups = saved.Select(p => ForecastAsync(p, fahrenheit, timeout.Token))
                .Concat(names.Select(name => LookUpAsync(name, fahrenheit, timeout.Token))).ToList();
            if (Settings.WeatherHere) lookups.Add(HereAsync(fahrenheit, timeout.Token));
            var results = await Task.WhenAll(lookups);
            if (generation != _weatherGeneration || !Settings.WeatherEnabled) return;
            WeatherAll = results.OfType<WeatherSnapshot>().ToList();
            var missing = names.Where((name, i) => results[i] is null).ToList();
            WeatherStatus = missing.Count > 0 ? $"Not found: {string.Join(", ", missing)}. Check the spelling in Settings."
                : lookups.Count == 0 ? "Add a city in Weather settings."
                : WeatherAll.Count == 0 ? "Add a place in Settings, or allow location for desktop apps in Windows."
                : "Updated " + DateTime.Now.ToString("t") + " · Open-Meteo";
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (generation != _weatherGeneration) return;
            WeatherStatus = "Weather is unavailable right now. Kora will try again.";
            _weatherAt = DateTimeOffset.UtcNow - WeatherEvery + TimeSpan.FromMinutes(2);
        }
        catch (Exception e) { AppLog.Write("Weather.Refresh", e); WeatherStatus = "Weather is unavailable right now."; }
        Refresh();
        // The Weather tab grows once there is a forecast to show.
        if (State.Module == IslandModule.Weather) LayoutRequested?.Invoke();
    }

    private static async Task<WeatherSnapshot?> ForecastAsync(SavedPlace place, bool fahrenheit, CancellationToken token) =>
        await OnlineService.WeatherAsync(place.Latitude, place.Longitude, place.Name, fahrenheit, token);

    private static async Task<WeatherSnapshot?> LookUpAsync(string name, bool fahrenheit, CancellationToken token) =>
        await OnlineService.FindPlaceAsync(name, token) is { } place
            ? await OnlineService.WeatherAsync(place.Lat, place.Lon, place.Name, fahrenheit, token) : null;

    private static async Task<WeatherSnapshot?> HereAsync(bool fahrenheit, CancellationToken token) =>
        await WindowsLocationAsync() is { } here ? await OnlineService.WeatherAsync(here.Item1, here.Item2, here.Item3, fahrenheit, token) : null;

    private static async Task<(double, double, string)?> WindowsLocationAsync()
    {
        try
        {
            if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
            // About 1 km: plenty for a forecast, and all that ever leaves this PC.
            var point = position.Coordinate.Point.Position;
            return (Math.Round(point.Latitude, 2), Math.Round(point.Longitude, 2), "Your location");
        }
        catch (Exception e) { AppLog.Write("Weather.Location", e); return null; }
    }

    private void DisposeExtras()
    {
        VisualService.ThumbnailReady -= ThumbnailReady;
        Mic.Dispose(); ClearLyrics();
    }
}
