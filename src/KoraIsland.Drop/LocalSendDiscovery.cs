using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.Drop;

/// <summary>LocalSend multicast discovery over IPv4.</summary>
public sealed class LocalSendDiscovery : IAsyncDisposable
{
    public static readonly IPAddress Group = IPAddress.Parse("224.0.0.167");
    public const int Port = 53317;
    public const int MaxPeers = 128;
    private readonly UdpClient _udp;
    private readonly System.Collections.Generic.IReadOnlyList<IPAddress> _locals;
    private readonly Func<LocalSendInfo> _self;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, LocalSendPeer> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _registers = new(4, 4);
    private readonly object _peerGate = new();
    public event Action? PeersChanged;
    public System.Collections.Generic.IReadOnlyList<LocalSendPeer> Peers => _peers.Values.Where(p => p.SeenUtc > DateTimeOffset.UtcNow.AddMinutes(-10)).OrderBy(p => p.Info.Alias, StringComparer.OrdinalIgnoreCase).ToArray();

    public LocalSendDiscovery(System.Collections.Generic.IReadOnlyList<IPAddress> locals, Func<LocalSendInfo> self)
    {
        if (locals.Count == 0 || locals.Any(ip => ip.AddressFamily != AddressFamily.InterNetwork)) throw new ArgumentException("IPv4 interfaces are required.", nameof(locals));
        _locals = locals; _self = self;
        _udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            _udp.Client.ExclusiveAddressUse = false;
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            foreach (var local in locals) _udp.JoinMulticastGroup(Group, local);
        }
        catch { _udp.Dispose(); throw; }
        _ = ListenAsync();
    }
    public async Task AnnounceAsync()
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(_self() with { Announce = true }, LocalSendJson.Options);
        foreach (var local in _locals)
        {
            try
            {
                _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                await _udp.SendAsync(payload, new IPEndPoint(Group, Port), _stop.Token);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }
    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await _udp.ReceiveAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            if (packet.Buffer.Length is 0 or > 16 * 1024 || packet.RemoteEndPoint.AddressFamily != AddressFamily.InterNetwork || _locals.Contains(packet.RemoteEndPoint.Address) || !IsPrivate(packet.RemoteEndPoint.Address)) continue;
            LocalSendInfo? info;
            try { info = JsonSerializer.Deserialize<LocalSendInfo>(packet.Buffer, LocalSendJson.Options); } catch (JsonException) { continue; }
            if (!Valid(info) || LocalSendRules.SameFingerprint(info!.Fingerprint, _self().Fingerprint)) continue;
            Saw(info, packet.RemoteEndPoint.Address);
            if (info.Announce == true) _ = RespondAsync(info, packet.RemoteEndPoint.Address);
        }
    }
    private static bool Valid(LocalSendInfo? info) => info is { Alias.Length: > 0 and <= 64, Port: >= 1 and <= 65535, Protocol: "http" or "https" }
        && info.DeviceType is null or "mobile" or "desktop" or "web" or "headless" or "server"
        && info.Fingerprint.Length is > 0 and <= 128;
    public void Saw(LocalSendInfo info, IPAddress address)
    {
        if (!Valid(info) || address.AddressFamily != AddressFamily.InterNetwork || !IsPrivate(address)) return;
        lock (_peerGate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var old in _peers.Values.Where(p => p.SeenUtc <= now.AddMinutes(-10))) _peers.TryRemove(old.Info.Fingerprint, out _);
            if (!_peers.ContainsKey(info.Fingerprint) && _peers.Count >= MaxPeers && _peers.Values.MinBy(p => p.SeenUtc) is { } oldest) _peers.TryRemove(oldest.Info.Fingerprint, out _);
            _peers[info.Fingerprint] = new LocalSendPeer(info, address, now);
        }
        PeersChanged?.Invoke();
    }
    private async Task RespondAsync(LocalSendInfo peer, IPAddress address)
    {
        try
        {
            if (!await _registers.WaitAsync(0, _stop.Token)) return;
            try
            {
            if (await LocalSendClient.RegisterAsync(address, peer, _self(), _stop.Token)) return;
            var reply = JsonSerializer.SerializeToUtf8Bytes(_self() with { Announce = false }, LocalSendJson.Options);
            try { await _udp.SendAsync(reply, new IPEndPoint(Group, Port), _stop.Token); }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { }
            }
            finally { _registers.Release(); }
        }
        catch (OperationCanceledException) { }
    }
    private static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127;
    }
    public ValueTask DisposeAsync() { _stop.Cancel(); _udp.Dispose(); _stop.Dispose(); return ValueTask.CompletedTask; }
}

public sealed record LocalSendPeer(LocalSendInfo Info, IPAddress Address, DateTimeOffset SeenUtc);
