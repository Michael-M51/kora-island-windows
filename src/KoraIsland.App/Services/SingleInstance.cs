using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace KoraIsland.App.Services;
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _name;
    private readonly CancellationTokenSource _stop = new();
    private Task? _server;
    public bool IsPrimary { get; }
    public SingleInstance()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? Environment.UserName;
        _name = "KoraIsland-" + sid + "-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KORA_ISLAND_DATA_DIR")))
            _name += "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AppLog.DataDirectory)))[..12];
        _mutex = new Mutex(true, @"Local\" + _name, out bool created);
        IsPrimary = created;
    }
    public void Listen(Action show, Action? exit = null)
    {
        if (IsPrimary) _server = Task.Run(() => ServeAsync(show, exit));
    }
    public async Task SignalAsync(byte command = 1)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1500);
            await pipe.WriteAsync(new byte[] { command });
            await pipe.FlushAsync();
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { AppLog.Write("Instance.Signal", e); }
    }
    private async Task ServeAsync(Action show, Action? exit)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(_name, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(2000);
                var command = new byte[1];
                if (await server.ReadAsync(command, timeout.Token) == 1)
                { if (command[0] == 1) show(); else if (command[0] == 2) exit?.Invoke(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Instance.Listen", e);
                try { await Task.Delay(500, _stop.Token); } catch (OperationCanceledException) { }
            }
        }
    }
    public void Dispose()
    {
        _stop.Cancel();
        if (IsPrimary) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex.Dispose();
        // The server observes cancellation; do not block the STA waiting for an asynchronous pipe.
    }
}
