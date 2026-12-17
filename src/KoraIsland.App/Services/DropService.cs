using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.Core;
using KoraIsland.Drop;

namespace KoraIsland.App.Services;

internal sealed record PendingDrop(LocalSendInfo Sender, IReadOnlyList<LocalSendFile> Files, IPAddress Address, TaskCompletionSource<bool> Decision);

internal sealed class DropService : IAsyncDisposable
{
    public const int LocalSendPort = 53317;
    private readonly Dispatcher _dispatcher;
    private readonly AtomicJsonStore<DropSnapshot> _store = new(Path.Combine(AppLog.DataDirectory, "drop.json"));
    private readonly SemaphoreSlim _restart = new(1, 1);
    private readonly SemaphoreSlim _save = new(1, 1);
    private readonly DispatcherTimer _monitor, _rebind;
    private readonly object _trustedGate = new();
    private readonly List<DropTrustedPeer> _trusted = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _temporaryOfferExpiry = new(StringComparer.OrdinalIgnoreCase);
    private (bool Enabled, bool LocalSend, bool Tailscale, int Port, string Name)? _applied;
    private DropHost? _host;
    private LocalSendDiscovery? _discovery;
    private X509Certificate2? _certificate;
    private DropContext? _context;
    private AppSettings _settings = new();
    private bool _checkingScope;
    private bool _disposed;
    private DateTimeOffset _nextOfferPrune;
    public DropPairing Pairing { get; }
    public bool IsReadOnly => _store.IsReadOnly;
    public DropOffers Offers { get; } = new();
    public DropInbox Inbox { get; } = new();
    public IReadOnlyList<DropTrustedPeer> Trusted { get { lock (_trustedGate) return _trusted.ToArray(); } }
    public IReadOnlyList<DropAddress> Addresses { get; private set; } = Array.Empty<DropAddress>();
    public IReadOnlyList<LocalSendPeer> Peers => _discovery?.Peers ?? Array.Empty<LocalSendPeer>();
    public FirewallVerdict Firewall { get; private set; } = FirewallVerdict.Unknown;
    public string Status { get; private set; } = "Off";
    public PendingDrop? Pending { get; private set; }
    public string? PairingUrl { get; private set; }
    public int BrowserPort { get; private set; }
    public event Action? Changed;
    public event Action? Stopping;
    public event Action<DropItem>? Received;
    public event Action<PendingDrop>? Asking;

    public DropService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        var saved = _store.Load(() => DropSnapshot.Empty).Value;
        Pairing = new DropPairing(saved.Phones ?? Array.Empty<DropDevice>());
        lock (_trustedGate) _trusted.AddRange((saved.Trusted ?? Array.Empty<DropTrustedPeer>()).Where(t => t is not null && LocalSendRules.SameFingerprint(t.Fingerprint, t.Fingerprint)));
        CleanupTemporaryOffers();
        _monitor = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _monitor.Tick += CheckNetworkScope;
        _rebind = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _rebind.Tick += (_, _) => { _rebind.Stop(); if (_monitor.IsEnabled) _ = RestartAsync(); };
    }

    public Task ApplyAsync(AppSettings settings)
    {
        if (_disposed) return Task.CompletedTask;
        _settings = settings.Normalize();
        var signature = (_settings.DropEnabled, _settings.DropLocalSend, _settings.DropTailscale, _settings.DropBrowserPort, _settings.DropName);
        if (_applied == signature && (_host is not null && Firewall != FirewallVerdict.Blocked || !_settings.DropEnabled)) return Task.CompletedTask;
        _applied = signature;
        SetMonitoring(_settings.DropEnabled);
        return RestartAsync();
    }

    private void SetMonitoring(bool enabled)
    {
        if (enabled == _monitor.IsEnabled) return;
        if (enabled)
        {
            NetworkChange.NetworkAddressChanged += NetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
            _monitor.Start();
        }
        else
        {
            _monitor.Stop();
            _rebind.Stop();
            NetworkChange.NetworkAddressChanged -= NetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        }
    }

    private async void CheckNetworkScope(object? sender, EventArgs e)
    {
        if (_checkingScope || _rebind.IsEnabled || _restart.CurrentCount == 0) return;
        _checkingScope = true;
        try
        {
            if (DateTimeOffset.UtcNow >= _nextOfferPrune) { _nextOfferPrune = DateTimeOffset.UtcNow.AddMinutes(1); PruneTemporaryOffers(); }
            var settings = _settings;
            var current = await Task.Run(() => NetworkScope.Eligible(settings.DropTailscale));
            if (ReferenceEquals(settings, _settings) && !current.SequenceEqual(Addresses)) ScheduleRestart();
        }
        catch (Exception error) { AppLog.Write("Drop.NetworkScope", error); }
        finally { _checkingScope = false; }
    }

    private void NetworkChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(ScheduleRestart);

    private void ScheduleRestart()
    {
        // Keep the first deadline. A one-second poll must not keep pushing a two-second restart back.
        if (_monitor.IsEnabled && !_rebind.IsEnabled) _rebind.Start();
    }

    private async Task RestartAsync()
    {
        if (_disposed) return;
        await _restart.WaitAsync();
        try
        {
            if (_disposed) return;
            _rebind.Stop();
            Stopping?.Invoke();
            if (Pending is { } pending) pending.Decision.TrySetResult(false);
            Pending = null;
            Changed?.Invoke();
            var wanted = _settings.DropEnabled ? NetworkScope.Eligible(_settings.DropTailscale) : Array.Empty<DropAddress>();
            if (_host is not null) { await _host.DisposeAsync(); _host = null; }
            if (_discovery is not null) { await _discovery.DisposeAsync(); _discovery = null; }
            _certificate?.Dispose(); _certificate = null;
            Addresses = wanted; PairingUrl = null; BrowserPort = 0;
            if (!_settings.DropEnabled) { Status = "Off"; Firewall = FirewallVerdict.Unknown; return; }
            if (wanted.Count == 0) { Status = "No private network. Drop listens only on networks Windows marks as Private."; return; }

            _certificate = DropCertificate.LoadOrCreate(Path.Combine(AppLog.DataDirectory, "drop-cert.bin"));
            _context = new DropContext
            {
                Pairing = Pairing,
                Offers = Offers,
                Receive = new LocalSendReceive(),
                ReceiveFolder = ReceiveFolder,
                Self = new LocalSendInfo(PcName, LocalSendRules.ProtocolVersion, "Kora Island", "desktop", DropCertificate.Fingerprint(_certificate), _settings.DropLocalSend ? LocalSendPort : null, _settings.DropLocalSend ? "https" : null, false, null),
                ReceivedAsync = OnReceivedAsync,
                AcceptAsync = AskAsync,
                PersistPairing = Persist,
                Discovered = (info, ip) => _discovery?.Saw(info, ip),
            };
            var chosen = await StartOnFreePortsAsync(wanted.Select(a => a.Address).ToArray(), _certificate, _context);
            _host = chosen.Host; BrowserPort = chosen.BrowserPort;
            if (_settings.DropLocalSend)
            {
                try
                {
                    _discovery = new LocalSendDiscovery(wanted.Select(a => a.Address).ToArray(), () => _context.Self with { Port = _host?.LocalSendPort ?? LocalSendPort, Announce = null });
                    _discovery.PeersChanged += RaiseChanged;
                    await _discovery.AnnounceAsync();
                }
                catch (System.Net.Sockets.SocketException e) { AppLog.Write("Drop.Discovery", e); }
            }
            Firewall = await Task.Run(FirewallCheck.Private);
            Status = Firewall == FirewallVerdict.Blocked ? "Windows Firewall is blocking Drop."
                : $"On · {wanted[0].Address}" + (_settings.DropLocalSend && _discovery is null ? " · LocalSend discovery unavailable" : "");
        }
        catch (Exception e) { AppLog.Write("Drop.Start", e); Status = "Drop couldn't start. See the local log."; }
        finally { _restart.Release(); RaiseChanged(); }
    }

    private async Task<(DropHost Host, int BrowserPort)> StartOnFreePortsAsync(IPAddress[] addresses, X509Certificate2 cert, DropContext context)
    {
        var browserCandidates = Enumerable.Range(0, 11).Select(i => _settings.DropBrowserPort + i).Where(p => p <= 65535 && p != LocalSendPort).ToArray();
        var localCandidates = _settings.DropLocalSend ? Enumerable.Range(0, 14).Select(i => LocalSendPort + i).Where(p => p != _settings.DropBrowserPort).ToArray() : new[] { 0 };
        Exception? last = null;
        foreach (var browser in browserCandidates)
        foreach (var local in localCandidates)
        {
            if (local == browser) continue;
            try { return (await DropHost.StartAsync(new DropHostOptions(addresses, browser, local, cert, _settings.DropLocalSend), context), browser); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException) { last = e; }
        }
        throw new IOException("No available Drop ports were found.", last);
    }

    public string PcName => string.IsNullOrWhiteSpace(_settings.DropName) ? Environment.MachineName : _settings.DropName;
    public string ReceiveFolder() => !string.IsNullOrWhiteSpace(_settings.DropFolder) ? _settings.DropFolder : Path.Combine(DownloadsFolder(), "Kora");

    public string NewPairingUrl(bool tailscale)
    {
        if (_host is null || Addresses.Count == 0) throw new InvalidOperationException("Drop is not running.");
        var address = Addresses.FirstOrDefault(a => a.Tailscale == tailscale) ?? Addresses[0];
        PairingUrl = $"http://{address.Address}:{_host.BrowserPort}/p/{Pairing.NewCode()}";
        Changed?.Invoke();
        return PairingUrl;
    }

    public void ForgetPhone(string id) { if (Pairing.Forget(id)) { Offers.RevokeDevice(id); Persist(); RaiseChanged(); } }
    public void ForgetAll()
    {
        foreach (var device in Pairing.Devices) Pairing.Forget(device.Id);
        Offers.Clear(); lock (_trustedGate) _trusted.Clear(); PairingUrl = null; Persist(); RaiseChanged();
    }
    public void RenamePhone(string id, string name) { if (Pairing.Rename(id, name)) { Persist(); RaiseChanged(); } }
    public void OfferText(string deviceId, string text) { Offers.OfferText(deviceId, text); RaiseChanged(); }
    public string CreateImageOffer(byte[] png)
    {
        if (png.Length is < 8 or > 20 * 1024 * 1024 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new ArgumentException("Image clipboard content is not a supported PNG.", nameof(png));
        var folder = TemporaryOfferFolder(); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "clipboard-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(path, png);
        _temporaryOfferExpiry[path] = DateTimeOffset.UtcNow.AddHours(1);
        return path;
    }
    public void PruneTemporaryOffers()
    {
        var retained = Pairing.Devices.SelectMany(d => Offers.Files(d.Id)).Select(o => Path.GetFullPath(o.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = TemporaryOfferFolder();
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.EnumerateFiles(folder, "clipboard-*.png"))
        {
            var fullPath = Path.GetFullPath(path);
            if (retained.Contains(fullPath) || (_temporaryOfferExpiry.TryGetValue(fullPath, out var expires) && expires > DateTimeOffset.UtcNow)) continue;
            try { File.Delete(path); _temporaryOfferExpiry.TryRemove(fullPath, out _); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    public void Answer(bool accept, bool always)
    {
        if (Pending is not { } pending) return;
        if (accept && always)
        {
            lock (_trustedGate)
                if (!_trusted.Any(t => LocalSendRules.SameFingerprint(t.Fingerprint, pending.Sender.Fingerprint))) _trusted.Add(new(pending.Sender.Fingerprint, pending.Sender.Alias));
            Persist();
        }
        pending.Decision.TrySetResult(accept);
    }

    private ValueTask OnReceivedAsync(DropItem item)
    {
        _dispatcher.InvokeAsync(() => { Inbox.Add(item); Received?.Invoke(item); Persist(); RaiseChanged(); });
        return ValueTask.CompletedTask;
    }
    private async Task<bool> AskAsync(LocalSendInfo sender, IReadOnlyList<LocalSendFile> files, IPAddress address, CancellationToken token)
    {
        bool trusted; lock (_trustedGate) trusted = _trusted.Any(t => LocalSendRules.SameFingerprint(t.Fingerprint, sender.Fingerprint));
        if (trusted && sender.Port is { } port && await LocalSendClient.ProvesFingerprintAsync(address, port, sender.Fingerprint, token)) return true;
        var pending = new PendingDrop(sender, files.ToArray(), address, new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _dispatcher.InvokeAsync(() =>
        {
            if (Pending is not null) { pending.Decision.TrySetResult(false); return; }
            Pending = pending; Asking?.Invoke(pending); Changed?.Invoke();
        });
        try { return await pending.Decision.Task.WaitAsync(TimeSpan.FromSeconds(60), token); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return false; }
        finally
        {
            await _dispatcher.InvokeAsync(() => { if (Pending == pending) { Pending = null; Changed?.Invoke(); } });
        }
    }

    public async Task AnnounceAsync() { if (_discovery is not null) await _discovery.AnnounceAsync(); }
    public async Task<SendResult> SendFilesAsync(LocalSendPeer peer, IReadOnlyList<string> paths, IProgress<int> percent, CancellationToken token)
    {
        if (_context is null || !_settings.DropLocalSend) return SendResult.Unreachable;
        var self = Self;
        return await Task.Run(() => LocalSendClient.SendFilesAsync(peer, self, paths, null, token, percent), token);
    }
    public async Task<SendResult> SendTextAsync(LocalSendPeer peer, string text, CancellationToken token)
    {
        if (_context is null || !_settings.DropLocalSend) return SendResult.Unreachable;
        return await LocalSendClient.SendTextAsync(peer, Self, text, token);
    }
    private LocalSendInfo Self => _context!.Self with { Port = _host?.LocalSendPort, Protocol = _settings.DropLocalSend ? "https" : null };

    public void RevokeOffer(string deviceId, string id) { Offers.Revoke(deviceId, id); RaiseChanged(); }
    public async Task<bool> RefreshFirewallAsync() { Firewall = await Task.Run(FirewallCheck.Private); RaiseChanged(); return Firewall != FirewallVerdict.Blocked; }
    private void Persist() => _ = PersistAsync();
    private async Task PersistAsync()
    {
        DropTrustedPeer[] trusted; lock (_trustedGate) trusted = _trusted.ToArray();
        var snapshot = new DropSnapshot(1, Pairing.Devices.ToArray(), trusted);
        Pairing.Dirty = false;
        await _save.WaitAsync();
        try { await Task.Run(() => _store.Save(snapshot)); }
        catch (Exception e) { AppLog.Write("Drop.Save", e); }
        finally { _save.Release(); }
    }
    public void SaveDirty() { if (Pairing.Dirty) Persist(); }
    private void RaiseChanged() => _dispatcher.InvokeAsync(() => Changed?.Invoke());
    private static string DownloadsFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var path) == 0)
                { try { return Marshal.PtrToStringUni(path) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } finally { Marshal.FreeCoTaskMem(path); } }
            }
            catch (Exception) { }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
    private static string TemporaryOfferFolder() => Path.Combine(AppLog.DataDirectory, "drop-offers");
    private static void CleanupTemporaryOffers()
    {
        try
        {
            var folder = TemporaryOfferFolder();
            if (!Directory.Exists(folder)) return;
            foreach (var path in Directory.EnumerateFiles(folder, "clipboard-*.png")) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        SetMonitoring(false);
        await _restart.WaitAsync();
        try
        {
            Stopping?.Invoke();
            if (Pending is { } pending) pending.Decision.TrySetResult(false);
            Pending = null;
            if (_discovery is not null) { await _discovery.DisposeAsync(); _discovery = null; }
            if (_host is not null) { await _host.DisposeAsync(); _host = null; }
            _certificate?.Dispose(); _certificate = null;
            CleanupTemporaryOffers();
            await PersistAsync();
        }
        finally { _restart.Release(); _restart.Dispose(); _save.Dispose(); }
    }
}
