using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>A request Kora Voice refused or could not answer. The message is fit to show.</summary>
internal sealed class VoiceEngineException(string message) : Exception(message);

/// <summary>
/// Kora → Kora Voice requests. Kora owns a second current-user-only pipe (<c>&lt;name&gt;-cmd</c>) that the engine
/// connects to and reads; replies come back on the event pipe and are matched here by id.
/// </summary>
internal sealed class VoiceChannel : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    /// <summary>However long a request may run, the engine must be reachable within this.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private readonly string _pipeName;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _gate = new();
    private TaskCompletionSource<StreamWriter> _ready = NewReady();
    private TaskCompletionSource? _lost;
    private CancellationTokenSource? _stop;
    private long _nextId;

    public VoiceChannel(string pipeName) => _pipeName = pipeName;

    public void Start()
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        _ = ServeAsync(_stop.Token);
    }

    public void Stop()
    {
        _stop?.Cancel(); _stop = null;
        Reset("Kora Voice is off.");
    }

    /// <summary>The engine went away: fail what is waiting and accept its reconnection.</summary>
    public void Disconnected() { lock (_gate) _lost?.TrySetResult(); }

    public void Complete(DictationMessage reply)
    {
        if (!_pending.TryRemove(reply.Id, out var waiting)) return;
        if (reply.Error is { } error) waiting.TrySetException(new VoiceEngineException(error));
        else waiting.TrySetResult(reply.Payload);
    }

    /// <param name="timeout">How long to wait for the answer; <see cref="Timeout.InfiniteTimeSpan"/> for work that reports through events.</param>
    public async Task<JsonElement> RequestAsync(string method, object? parameters, TimeSpan timeout, CancellationToken cancel = default)
    {
        long id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            StreamWriter writer;
            Task<StreamWriter> ready;
            lock (_gate) ready = _ready.Task;
            try { writer = await ready.WaitAsync(ConnectTimeout, cancel); }
            catch (TimeoutException) { throw new VoiceEngineException("Kora Voice isn't running. Check that voice dictation is on in Settings > Modules."); }
            await _writeGate.WaitAsync(cancel);
            try { await writer.WriteLineAsync(VoiceProtocol.Request(id, method, parameters).AsMemory(), cancel); }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                Disconnected();
                throw new VoiceEngineException("Kora Voice isn't reachable right now. Try again in a moment.");
            }
            finally { _writeGate.Release(); }
            try { return await answer.Task.WaitAsync(timeout, cancel); }
            catch (TimeoutException) { throw new VoiceEngineException("Kora Voice didn't answer in time."); }
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task ServeAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate) { _lost = lost; _ready.TrySetResult(writer); }
                await lost.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { /* The engine left mid-connect; wait for the next one. */ }
            catch (Exception e) { AppLog.Write("Voice.Requests", e); await Task.Delay(1000, CancellationToken.None); }
            finally
            {
                Reset("Kora Voice restarted. Try again.");
                pipe?.Dispose();
            }
        }
    }

    private void Reset(string reason)
    {
        lock (_gate)
        {
            _lost?.TrySetResult(); _lost = null;
            if (_ready.Task.IsCompleted) _ready = NewReady();
        }
        foreach (var id in _pending.Keys)
            if (_pending.TryRemove(id, out var waiting)) waiting.TrySetException(new VoiceEngineException(reason));
    }

    private static TaskCompletionSource<StreamWriter> NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() { Stop(); _writeGate.Dispose(); }
}
