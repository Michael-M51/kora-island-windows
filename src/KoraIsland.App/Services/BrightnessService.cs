using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Forms;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal sealed record DisplayBrightness(string Id, string Name, PixelRect Bounds, string Backend, BrightnessRange? Range, int? Percent, string? Problem);

/// <summary>Serializes monitor access on a background thread so DDC calls cannot stall the island.</summary>
internal sealed class BrightnessService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly object _workerLock = new();
    private Worker? _worker;
    private readonly BrightnessQueue _writes = new();
    private readonly Dictionary<string, DisplayBrightness> _displays = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed, _visible, _pumpRunning, _stale = true, _stoppedByHang;
    private int _generation;
    private int _abandonments;
    public string Status { get; private set; } = "";
    public IReadOnlyList<DisplayBrightness> Displays => _displays.Values.ToArray();
    public event Action? Changed;
    public BrightnessService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }
    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (!visible) _stale = true;
        if (visible && _stale) _ = RefreshAsync();
    }
    public async Task RefreshAsync(bool force = false)
    {
        if (_disposed || (!_visible && !force)) return;
        int generation = ++_generation;
        try
        {
            var snapshot = await RunAsync(() => ReadDisplays(), TimeSpan.FromSeconds(8));
            if (generation != _generation || _disposed) return;
            await _dispatcher.InvokeAsync(() =>
            {
                if (generation != _generation || _disposed) return;
                _displays.Clear(); foreach (var display in snapshot) _displays[display.Id] = display;
                Status = snapshot.Count == 0 ? "No active displays were found." : "";
                _stale = false;
                Changed?.Invoke();
            }, DispatcherPriority.Background);
        }
        catch (Exception e)
        {
            AppLog.Write("Brightness.Refresh", e);
            if (generation == _generation && !_disposed)
            {
                Status = e is TimeoutException ? "Display brightness is taking too long to respond." : "Display brightness could not be read.";
                _ = _dispatcher.InvokeAsync(() => Changed?.Invoke(), DispatcherPriority.Background);
            }
        }
    }
    public void Invalidate()
    {
        _stale = true;
        if (_visible) _ = RefreshAsync();
        else _generation++;
    }
    public void Set(string id, int percent, bool linked = false)
    {
        if (_disposed) return;
        var targets = linked ? _displays.Values.Where(d => d.Range is not null).Select(d => d.Id).ToArray() : new[] { id };
        foreach (string target in targets)
        {
            if (!_displays.TryGetValue(target, out var old) || old.Range is null) continue;
            _displays[target] = old with { Percent = Math.Clamp(percent, 0, 100) };
            _writes.Set(target, percent);
        }
        Changed?.Invoke();
        if (!_pumpRunning) { _pumpRunning = true; _ = PumpWritesAsync(); }
    }
    private async Task PumpWritesAsync()
    {
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (!_disposed)
            {
                var write = _writes.Next();
                if (write is null)
                {
                    if (!_writes.HasPending) break;
                    var wait = _writes.WaitHint ?? TimeSpan.FromMilliseconds(10);
                    await Task.Delay(wait < TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(10) : wait);
                    continue;
                }
                var current = _displays.TryGetValue(write.Value.Display, out var found) ? found : null;
                if (current?.Range is null) { _writes.Done(write.Value.Display); continue; }
                try
                {
                    bool ok = await RunAsync(() => Write(write.Value.Display, write.Value.Percent, current.Backend, current.Range), TimeSpan.FromSeconds(2));
                    if (!ok) UpdateProblem(write.Value.Display, "Brightness could not be changed."); else touched.Add(write.Value.Display);
                }
                catch (TimeoutException) { UpdateProblem(write.Value.Display, "This monitor is not responding."); }
                catch (Exception e) { AppLog.Write("Brightness.Write", e); UpdateProblem(write.Value.Display, Status.Length > 0 ? Status : "Brightness could not be changed."); }
                finally { _writes.Done(write.Value.Display); }
            }
            foreach (string id in touched)
            {
                try
                {
                    var confirmed = await RunAsync(() => ReadOne(id), TimeSpan.FromSeconds(2));
                    if (confirmed is { Percent: { } percent } && _displays.TryGetValue(id, out var current))
                    { _displays[id] = current with { Percent = percent, Problem = null }; Changed?.Invoke(); }
                }
                catch (Exception e) { AppLog.Write("Brightness.Confirm", e); }
            }
        }
        finally { _pumpRunning = false; if (!_disposed && _writes.HasPending) { _pumpRunning = true; _ = PumpWritesAsync(); } }
    }
    private void UpdateProblem(string id, string problem)
    {
        if (_displays.TryGetValue(id, out var current)) _displays[id] = current with { Problem = problem };
        Changed?.Invoke();
    }
    private IReadOnlyList<DisplayBrightness> ReadDisplays()
    {
        var topology = MonitorTopology.Read();
        if (SystemInformation.TerminalServerSession)
            return topology.Select(m => new DisplayBrightness(m.Id, m.Name, m.Bounds, "", null, null, "Not available over Remote Desktop.")).ToArray();
        var wmi = WmiBrightness.Read();
        return topology.Select(m => ReadOne(m, wmi)).ToArray();
    }
    private DisplayBrightness? ReadOne(string id)
    {
        var monitor = MonitorTopology.Read().FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        return monitor is null ? null : ReadOne(monitor, WmiBrightness.Read());
    }
    private static DisplayBrightness ReadOne(MonitorTarget monitor, IReadOnlyList<(string Instance, byte Current, byte[] Levels)> wmi)
    {
        var match = wmi.FirstOrDefault(w => DisplayIds.SameMonitor(monitor.Id, w.Instance));
        if (monitor.Internal && match.Instance is not null)
        {
            var range = BrightnessRange.Wmi(match.Levels);
            return new(monitor.Id, monitor.Name, monitor.Bounds, "WMI", range, range.ToPercent(match.Current), null);
        }
        var ddc = DdcBrightness.Read(monitor.Handle);
        if (ddc is { } value && BrightnessRange.Ddc(value.Max) is { } ddcRange)
            return new(monitor.Id, monitor.Name, monitor.Bounds, "DDC", ddcRange, ddcRange.ToPercent(value.Current), null);
        if (!monitor.Internal && match.Instance is not null)
        {
            var range = BrightnessRange.Wmi(match.Levels);
            return new(monitor.Id, monitor.Name, monitor.Bounds, "WMI", range, range.ToPercent(match.Current), null);
        }
        return new(monitor.Id, monitor.Name, monitor.Bounds, "", null, null,
            "This monitor does not accept brightness commands. Check its on-screen menu for DDC/CI.");
    }
    private bool Write(string id, int percent, string backend, BrightnessRange range)
    {
        var monitor = MonitorTopology.Read().FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        if (monitor is null) return false;
        uint raw = range.FromPercent(percent);
        if (backend == "DDC") return DdcBrightness.Write(monitor.Handle, raw);
        if (backend == "WMI")
        {
            var instance = WmiBrightness.Read().FirstOrDefault(w => DisplayIds.SameMonitor(id, w.Instance)).Instance;
            return instance is not null && WmiBrightness.Write(instance, (byte)raw);
        }
        return false;
    }
    private Task<T> RunAsync<T>(Func<T> work, TimeSpan timeout)
    {
        if (_stoppedByHang) return Task.FromException<T>(new InvalidOperationException(Status));
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Worker worker;
        try
        {
            lock (_workerLock)
            {
                worker = _worker ??= StartWorker();
                worker.Inbox.Add(() =>
                {
                    Interlocked.Exchange(ref worker.BusySince, System.Diagnostics.Stopwatch.GetTimestamp());
                    try { completion.TrySetResult(work()); }
                    catch (Exception e) { completion.TrySetException(e); }
                    finally { Interlocked.Exchange(ref worker.BusySince, 0); }
                });
            }
        }
        catch (InvalidOperationException e) { return Task.FromException<T>(e); }
        return AwaitWorker(completion.Task, timeout, worker);
    }
    private async Task<T> AwaitWorker<T>(Task<T> task, TimeSpan timeout, Worker worker)
    {
        try { return await task.WaitAsync(timeout); }
        catch (TimeoutException) { AbandonIfHung(worker); throw; }
    }
    private void AbandonIfHung(Worker worker)
    {
        long since = Interlocked.Read(ref worker.BusySince);
        if (since == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(since) < TimeSpan.FromSeconds(10)) return;
        lock (_workerLock)
        {
            if (!ReferenceEquals(_worker, worker)) return;
            worker.Inbox.CompleteAdding();
            while (worker.Inbox.TryTake(out _)) { }
            if (_abandonments++ == 0) _worker = StartWorker();
            else _stoppedByHang = true;
        }
        Status = _stoppedByHang ? "Brightness stopped responding. Restart Kora to try again." : "A monitor stopped responding. Brightness restarted its worker.";
        _ = _dispatcher.InvokeAsync(() => Changed?.Invoke(), DispatcherPriority.Background);
    }
    private Worker StartWorker()
    {
        var worker = new Worker();
        worker.Thread = new Thread(() =>
        {
            foreach (Action work in worker.Inbox.GetConsumingEnumerable()) work();
        }) { IsBackground = true, Name = "Kora brightness" };
        worker.Thread.Start();
        return worker;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _generation++;
        lock (_workerLock) _worker?.Inbox.CompleteAdding();
    }
    private sealed class Worker
    {
        public readonly BlockingCollection<Action> Inbox = new();
        public Thread Thread = null!;
        public long BusySince;
    }
}
