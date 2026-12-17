using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace KoraIsland.App.Services;

internal sealed record MediaSource(string Id, string Label, GlobalSystemMediaTransportControlsSession? Session);
internal sealed record MediaSnapshot
{
    public bool Available { get; init; }
    public string Title { get; init; } = "Nothing playing";
    public string Artist { get; init; } = "Start playback in a compatible app.";
    public (string Title, string Artist)? LyricsTrack { get; private init; }
    public string Source { get; init; } = "Windows media sessions";
    public string SourceAppId { get; init; } = "";
    public string Status { get; init; } = "Play music or a video in a compatible app to control it here.";
    public bool Playing { get; init; }
    public bool CanToggle { get; init; }
    public bool CanPrevious { get; init; }
    public bool CanNext { get; init; }
    public bool CanSeek { get; init; }
    public double StartSeconds { get; init; }
    public double EndSeconds { get; init; }
    public double MinSeekSeconds { get; init; }
    public double MaxSeekSeconds { get; init; }
    public double PositionSeconds { get; init; }
    public double Rate { get; init; } = 1;
    public DateTimeOffset PositionUpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public ImageSource? Artwork { get; init; }
    public double EstimatedPosition => Math.Clamp(PositionSeconds + (Playing
        ? Math.Max(0, (DateTimeOffset.UtcNow - PositionUpdatedUtc).TotalSeconds) * Rate : 0), StartSeconds, Math.Max(StartSeconds, EndSeconds));

    // Display fallbacks must never turn an artistless browser title into an online lyric query.
    public MediaSnapshot WithMetadata(string? title, string? artist) => this with
    {
        Title = string.IsNullOrWhiteSpace(title) ? "Untitled media" : title,
        Artist = string.IsNullOrWhiteSpace(artist) ? Source : artist,
        LyricsTrack = !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(artist) ? (title, artist) : null,
        Artwork = null
    };
}

internal sealed class MediaService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session, _preferred;
    private bool _enabled, _disposed, _refreshing, _again, _metadataDirty;
    private int _epoch, _metadataVersion;
    public MediaSnapshot Current { get; private set; } = new();
    public IReadOnlyList<MediaSource> Sources { get; private set; } = Array.Empty<MediaSource>();
    public string SelectedId { get; private set; } = "auto";
    public event Action? Changed;
    public event Action<string>? Failed;
    public MediaService(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public async Task SetEnabledAsync(bool enabled)
    {
        if (_disposed || (_enabled == enabled && (!enabled || _manager is not null))) return;
        _enabled = enabled;
        int epoch = ++_epoch;
        Detach();
        if (!enabled)
        {
            Current = new() { Status = "Media module disabled" };
            Sources = Array.Empty<MediaSource>(); Changed?.Invoke(); return;
        }
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (!_enabled || _disposed || epoch != _epoch) return;
            _manager = manager;
            manager.SessionsChanged += SessionsChanged;
            manager.CurrentSessionChanged += CurrentChanged;
            await RefreshAsync(true);
        }
        catch (Exception e)
        {
            AppLog.Write("Media.Initialize", e);
            Current = new() { Status = "Windows media sessions are unavailable. Retry in Settings." };
            Changed?.Invoke();
        }
    }
    public async Task SelectAsync(MediaSource? source)
    {
        _preferred = source?.Session;
        await RefreshAsync(true);
    }
    private void SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => QueueRefresh(true);
    private void CurrentChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => QueueRefresh(true);
    private void PropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => QueueRefresh(true);
    private void PlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => QueueRefresh(false);
    private void TimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => QueueRefresh(false);
    private void QueueRefresh(bool metadata)
    {
        if (_disposed || !_enabled || _dispatcher.HasShutdownStarted) return;
        _dispatcher.InvokeAsync(async () => await RefreshAsync(metadata), DispatcherPriority.Background);
    }
    public async Task RefreshAsync(bool metadata = true)
    {
        if (metadata) _metadataVersion++;
        _again = true; _metadataDirty |= metadata;
        if (_refreshing || !_enabled || _disposed) return;
        _refreshing = true;
        try
        {
            do
            {
                _again = false;
                bool readMetadata = _metadataDirty; _metadataDirty = false;
                await RefreshOnceAsync(readMetadata);
            } while (_again && _enabled && !_disposed);
        }
        catch (Exception e)
        {
            AppLog.Write("Media.Refresh", e);
            Current = new() { Status = "The selected media session stopped responding." };
            Changed?.Invoke();
        }
        finally { _refreshing = false; }
    }
    private async Task RefreshOnceAsync(bool metadata)
    {
        var manager = _manager;
        if (manager is null) return;
        int epoch = _epoch;
        int metadataVersion = _metadataVersion;
        var sessions = manager.GetSessions().ToArray();
        var sources = new List<MediaSource> { new("auto", "Automatic · Windows selection", null) };
        for (int i = 0; i < sessions.Length; i++)
            sources.Add(new("session-" + i, FriendlySource(sessions[i].SourceAppUserModelId), sessions[i]));
        Sources = sources;
        if (_preferred is not null && !sessions.Any(s => s.Equals(_preferred))) _preferred = null;
        var session = _preferred ?? manager.GetCurrentSession() ?? sessions.FirstOrDefault();
        SelectedId = _preferred is null ? "auto" : sources.FirstOrDefault(s => s.Session?.Equals(_preferred) == true)?.Id ?? "auto";
        if (session is null)
        {
            DetachSession(); Current = new(); Changed?.Invoke(); return;
        }
        if (_session is null || !_session.Equals(session))
        {
            DetachSession(); _session = session;
            session.MediaPropertiesChanged += PropertiesChanged;
            session.PlaybackInfoChanged += PlaybackChanged;
            session.TimelinePropertiesChanged += TimelineChanged;
            Current = new() { Available = true }; metadata = true;
        }
        var previous = Current;
        var playback = session.GetPlaybackInfo();
        var controls = playback.Controls;
        var timeline = session.GetTimelineProperties();
        bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double start = timeline.StartTime.TotalSeconds;
        double end = Math.Max(start, timeline.EndTime.TotalSeconds);
        double rate = playback.PlaybackRate ?? 1;
        if (!double.IsFinite(rate)) rate = 1;
        var next = previous with
        {
            Available = true, Playing = playing,
            CanToggle = controls.IsPlayPauseToggleEnabled || (playing ? controls.IsPauseEnabled : controls.IsPlayEnabled),
            CanPrevious = controls.IsPreviousEnabled, CanNext = controls.IsNextEnabled,
            CanSeek = controls.IsPlaybackPositionEnabled && timeline.MaxSeekTime > timeline.MinSeekTime && end > start,
            StartSeconds = start, EndSeconds = end,
            MinSeekSeconds = Math.Max(start, timeline.MinSeekTime.TotalSeconds),
            MaxSeekSeconds = Math.Min(end, timeline.MaxSeekTime.TotalSeconds),
            PositionSeconds = Math.Clamp(timeline.Position.TotalSeconds, start, end),
            PositionUpdatedUtc = timeline.LastUpdatedTime.Year >= 2000 ? timeline.LastUpdatedTime : DateTimeOffset.UtcNow,
            Rate = rate,
            Source = FriendlySource(session.SourceAppUserModelId),
            SourceAppId = session.SourceAppUserModelId,
            Status = playing ? "Playing" : playback.PlaybackStatus.ToString()
        };
        // Commit transport state before awaiting artwork so controls never wait on image decoding.
        Current = next; Changed?.Invoke();
        if (metadata)
        {
            var properties = await session.TryGetMediaPropertiesAsync();
            if (_disposed || !_enabled || epoch != _epoch || metadataVersion != _metadataVersion || _session?.Equals(session) != true) return;
            Current = Current.WithMetadata(properties.Title, properties.Artist);
            Changed?.Invoke();
            ImageSource? artwork = await ReadArtworkAsync(properties.Thumbnail);
            if (_disposed || !_enabled || epoch != _epoch || metadataVersion != _metadataVersion || _session?.Equals(session) != true) return;
            Current = Current with { Artwork = artwork }; Changed?.Invoke();
        }
    }
    private static async Task<ImageSource?> ReadArtworkAsync(IRandomAccessStreamReference? reference)
    {
        if (reference is null) return null;
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 4 * 1024 * 1024) return null;
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            uint count = await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[count]; reader.ReadBytes(bytes);
            return await Task.Run<ImageSource?>(() =>
            {
                using var buffer = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 192; bitmap.StreamSource = buffer; bitmap.EndInit(); bitmap.Freeze();
                return bitmap;
            });
        }
        catch (Exception e) { AppLog.Write("Media.Artwork", e); return null; }
    }
    public async Task ControlAsync(string action, double seekSeconds = 0)
    {
        var session = _session;
        if (!_enabled || session is null) return;
        try
        {
            var state = session.GetPlaybackInfo();
            var c = state.Controls;
            bool result;
            switch (action)
            {
                case "toggle":
                    if (c.IsPlayPauseToggleEnabled) result = await session.TryTogglePlayPauseAsync();
                    else if (state.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && c.IsPauseEnabled)
                        result = await session.TryPauseAsync();
                    else if (c.IsPlayEnabled) result = await session.TryPlayAsync();
                    else { Failed?.Invoke("This player does not currently allow play or pause."); return; }
                    break;
                case "previous" when c.IsPreviousEnabled: result = await session.TrySkipPreviousAsync(); break;
                case "next" when c.IsNextEnabled: result = await session.TrySkipNextAsync(); break;
                case "seek" when c.IsPlaybackPositionEnabled && double.IsFinite(seekSeconds):
                    var timeline = session.GetTimelineProperties();
                    if (timeline.MaxSeekTime <= timeline.MinSeekTime) return;
                    var seconds = Math.Clamp(seekSeconds, timeline.MinSeekTime.TotalSeconds, timeline.MaxSeekTime.TotalSeconds);
                    result = await session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(seconds).Ticks); break;
                default: return;
            }
            if (!result) Failed?.Invoke("The player declined that command. Its controls may have changed.");
            await RefreshAsync(false);
        }
        catch (Exception e) { AppLog.Write("Media.Command", e); Failed?.Invoke("The media command failed. The player may have closed."); QueueRefresh(true); }
    }
    private static string FriendlySource(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "Media application";
        var name = source.Split('!')[0];
        if (name.Contains('_')) name = name.Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
        return name;
    }
    private void DetachSession()
    {
        if (_session is null) return;
        try
        {
            _session.MediaPropertiesChanged -= PropertiesChanged;
            _session.PlaybackInfoChanged -= PlaybackChanged;
            _session.TimelinePropertiesChanged -= TimelineChanged;
        }
        catch (Exception e) { AppLog.Write("Media.Unsubscribe", e); }
        _session = null;
    }
    private void Detach()
    {
        DetachSession();
        if (_manager is not null)
        {
            try { _manager.SessionsChanged -= SessionsChanged; _manager.CurrentSessionChanged -= CurrentChanged; }
            catch (Exception e) { AppLog.Write("Media.Stop", e); }
        }
        _manager = null; _preferred = null;
    }
    public void Dispose() { _disposed = true; _enabled = false; _epoch++; Detach(); }
}
