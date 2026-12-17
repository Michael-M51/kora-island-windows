using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// Hosts Kora Voice, the dictation engine. Kora owns two current-user-only pipes with a random name and
/// announces them with <c>--kora-pipe NAME</c>; a running engine receives that through its single-instance
/// forwarding, otherwise the command starts it hidden. The engine streams state, mic levels, final text,
/// replies and events on <c>NAME</c> and reads Kora's requests from <c>NAME-cmd</c> (<see cref="VoiceChannel"/>).
/// </summary>
internal sealed class DictationService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly string _pipeName = DictationMessage.NewPipeName();
    private readonly DispatcherTimer _watchdog;
    private readonly VoiceChannel _channel;
    private CancellationTokenSource? _stop;
    private DateTimeOffset _lastAnnounce;
    public DictationState State { get; private set; }
    public double[] Levels { get; private set; } = new double[DictationMessage.Bars];
    public bool Connected { get; private set; }
    /// <summary>The engine's version from its hello; null until it connects.</summary>
    public string? EngineVersion { get; private set; }
    public bool Enabled { get; private set; }
    /// <summary>Kora Voice ships in Kora's own folder; null when this install is missing it.</summary>
    public string? EnginePath { get; private set; }
    /// <summary>An older portable install's data folder for the engine to import on its first start; null uses its default.</summary>
    public string? ImportFrom { get; set; }
    public ClipboardHistory Transcripts { get; } = new();
    /// <summary>Words so far while a streaming model is listening; empty otherwise.</summary>
    public string LiveText { get; private set; } = "";
    /// <summary>Productivity totals from the engine's history; null until the engine reports them.</summary>
    public DictationStats? Stats { get; private set; }
    /// <summary>The recording pill's mic meter, fed by every level message.</summary>
    public CaptureMeter Meter { get; } = new();
    public DateTimeOffset ListeningSince { get; private set; }
    public bool Active => Connected && State is DictationState.Listening or DictationState.Transcribing;
    public string Status => !Enabled ? "Voice dictation is off" : EnginePath is null ? "Kora Voice is missing from this install. Reinstall Kora Island to restore it."
        : Connected ? "Kora Voice is ready" : "Starting Kora Voice…";
    public event Action? Changed;
    public event Action<string>? TextArrived;
    /// <summary>Forwarded engine events (downloads, history, meetings, key capture), raised on the UI thread.</summary>
    public event Action<string, JsonElement>? EngineEvent;
    /// <summary>Typed requests to the engine for the voice pages and the Voice tab.</summary>
    public VoiceApi Api { get; }

    public DictationService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _channel = new VoiceChannel(VoiceProtocol.CommandPipe(_pipeName));
        Api = new VoiceApi(_channel);
        // Re-announce while disconnected: covers the engine restarting on its own or starting after Kora.
        _watchdog = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, (_, _) => { if (Enabled && !Connected) Announce(); }, dispatcher);
        _watchdog.Stop();
    }

    public void Configure(bool enabled)
    {
        EnginePath = File.Exists(BundledEngine) ? BundledEngine : null;
        if (enabled == Enabled) { if (enabled && !Connected) Announce(); Changed?.Invoke(); return; }
        Enabled = enabled;
        if (enabled)
        {
            _stop = new CancellationTokenSource();
            _channel.Start();
            _ = ServeAsync(_stop.Token);
            _watchdog.Start(); Announce();
        }
        else
        {
            _watchdog.Stop(); _stop?.Cancel(); _stop = null; _channel.Stop();
            Connected = false; State = DictationState.Idle;
        }
        Changed?.Invoke();
    }

    private static readonly string BundledEngine = Path.Combine(AppContext.BaseDirectory, "voice", "KoraVoice.exe");

    private void Announce()
    {
        if (DateTimeOffset.UtcNow - _lastAnnounce < TimeSpan.FromSeconds(5)) return;
        _lastAnnounce = DateTimeOffset.UtcNow;
        if (ImportFrom is { } folder) Run("--kora-pipe", _pipeName, "--import-from", folder);
        else Run("--kora-pipe", _pipeName);
    }
    public void Toggle() => Send("toggle_transcription", "--toggle-transcription");
    public void Cancel() => Send("cancel_operation", "--cancel");

    /// <summary>Over the request pipe while connected; the command line reaches a running engine either way.</summary>
    private void Send(string method, string flag)
    {
        if (!Connected) { Run(flag); return; }
        _ = SendAsync();
        async Task SendAsync()
        {
            try { await Api.CallAsync(method, timeout: TimeSpan.FromSeconds(3)); }
            catch (VoiceEngineException e) { AppLog.Write("Dictation." + method, e); Run(flag); }
        }
    }

    private void Run(params string[] args)
    {
        if (!Enabled) return;
        if (EnginePath is null) { Changed?.Invoke(); return; }
        try
        {
            var start = new ProcessStartInfo(EnginePath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(EnginePath)! };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) { AppLog.Write("Dictation.Launch", e); }
    }

    private async Task ServeAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var reader = new StreamReader(pipe);
                while (await reader.ReadLineAsync(token) is { } line)
                {
                    if (DictationMessage.Parse(line) is not { } message) continue;
                    // Replies go straight to whoever is waiting; everything else is UI state.
                    if (message.Kind == DictationMessageKind.Reply) _channel.Complete(message);
                    else Post(message);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { /* The engine went away mid-line; wait for it to reconnect. */ }
            catch (Exception e) { AppLog.Write("Dictation.Pipe", e); await Task.Delay(1000, token).ConfigureAwait(false); }
            finally { _channel.Disconnected(); Post(null); }
        }
    }

    private void Post(DictationMessage? message) => _dispatcher.InvokeAsync(() =>
    {
        if (!Enabled) return;
        if (message is null)
        {
            if (Connected) AppLog.Write("Dictation.Disconnected");
            Connected = false; State = DictationState.Idle; LiveText = ""; Changed?.Invoke(); return;
        }
        bool wasConnected = Connected;
        if (!wasConnected) AppLog.Write("Dictation.Connected");
        Connected = true;
        switch (message.Kind)
        {
            case DictationMessageKind.State:
                if (message.State == DictationState.Idle) Levels = new double[DictationMessage.Bars];
                // A new recording starts with a clean slate; the words stay visible through transcribing.
                if (message.State is DictationState.Idle or DictationState.Error || State is DictationState.Idle or DictationState.Error) LiveText = "";
                if (message.State == DictationState.Listening && State != DictationState.Listening) { Meter.Reset(); ListeningSince = DateTimeOffset.UtcNow; }
                State = message.State; break;
            case DictationMessageKind.Live:
                LiveText = message.Text; break;
            case DictationMessageKind.Stats:
                Stats = message.Stats; break;
            case DictationMessageKind.Hello:
                EngineVersion = message.Text.Length > 0 ? message.Text : EngineVersion; break;
            case DictationMessageKind.Event:
                EngineEvent?.Invoke(message.Name, message.Payload);
                if (wasConnected) return;
                break;
            case DictationMessageKind.Level:
                Levels = message.Levels; Meter.Update(message.Bands);
                return; // High rate: the island's meter timer reads it; no full refresh.
            case DictationMessageKind.Text:
                if (Transcripts.Add(message.Text)) TextArrived?.Invoke(message.Text);
                break;
            default:
                if (wasConnected) return;
                break;
        }
        Changed?.Invoke();
    }, DispatcherPriority.Background);

    public void Dispose() { _watchdog.Stop(); _stop?.Cancel(); _channel.Dispose(); Enabled = false; }
}
