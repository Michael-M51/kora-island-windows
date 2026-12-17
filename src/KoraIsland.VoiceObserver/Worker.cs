using System;
using System.Collections.Concurrent;
using System.Threading;

namespace KoraIsland.VoiceObserver;

internal sealed class Worker : IDisposable
{
    private readonly BlockingCollection<Request> _requests = new(1);
    private readonly Thread _thread;
    private readonly UiaSession _session;
    private int _busy;
    private volatile bool _stopping;
    internal uint Reads => _session.Reads;

    internal Worker(Protocol protocol)
    {
        // The session constructor creates no UIA objects. Its worker owns all calls.
        _session = new UiaSession(protocol);
        _thread = new Thread(Run) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    internal bool TrySubmit(Request request)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        if (_requests.TryAdd(request)) return true;
        Volatile.Write(ref _busy, 0); return false;
    }

    private void Run()
    {
        try
        {
            while (!_stopping)
            {
                if (_requests.TryTake(out var request, Protocol.PollMs))
                {
                    try { _session.Handle(request); }
                    finally { Volatile.Write(ref _busy, 0); }
                }
                else if (Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
                {
                    try { _session.Tick(); }
                    finally { Volatile.Write(ref _busy, 0); }
                }
            }
        }
        catch { Environment.Exit(2); }
        finally { _session.Dispose(); }
    }

    public void Dispose()
    {
        _stopping = true;
        // A hung provider is left to process exit and the parent's supervisor.
        _thread.Join(Protocol.ShutdownMs);
    }
}
