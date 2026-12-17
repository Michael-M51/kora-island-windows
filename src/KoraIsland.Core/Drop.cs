using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KoraIsland.Core;

/// <summary>File names supplied by another device, made safe for a local receive folder.</summary>
public static class DropNames
{
    public const int MaxLength = 180;
    private const string Forbidden = "<>:\"|?*";
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    public static string Safe(string? claimed)
    {
        var raw = claimed ?? "";
        int cut = Math.Max(raw.LastIndexOf('/'), raw.LastIndexOf('\\'));
        if (cut >= 0) raw = raw[(cut + 1)..];
        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw) builder.Append(c < 32 || c == 127 || Forbidden.IndexOf(c) >= 0 ? '_' : c);
        var name = builder.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "file";
        if (Reserved.Contains(name.Split('.')[0].TrimEnd())) name = "_" + name;
        if (name.Length <= MaxLength) return name;
        var extension = Extension(name);
        int keep = MaxLength - extension.Length;
        if (keep > 0 && char.IsHighSurrogate(name[keep - 1])) keep--;
        return name[..keep].TrimEnd('.', ' ') + extension;
    }

    public static string Unique(string safeName, Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        safeName = Safe(safeName);
        if (!taken(safeName)) return safeName;
        var extension = Extension(safeName);
        var stem = safeName[..^extension.Length];
        for (int i = 2; i < 10_000; i++)
        {
            var suffix = $" ({i})";
            var keep = Math.Max(1, MaxLength - extension.Length - suffix.Length);
            var candidate = stem[..Math.Min(stem.Length, keep)].TrimEnd('.', ' ') + suffix + extension;
            if (!taken(candidate)) return candidate;
        }
        return $"{stem} ({Guid.NewGuid():N}){extension}";
    }

    private static string Extension(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot <= 16 ? name[dot..] : "";
    }
}

public sealed record DropDevice(string Id, string Name, string TokenHash, DateTimeOffset PairedUtc, DateTimeOffset LastSeenUtc);

/// <summary>Browser devices paired by a one-time QR code. Persistent data contains token hashes only.</summary>
public sealed class DropPairing
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromDays(30);
    public const int MaxDevices = 8;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly List<DropDevice> _devices;
    private (byte[] Hash, DateTimeOffset Expires)? _code;

    public DropPairing(IEnumerable<DropDevice> saved, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _devices = saved.Where(d => d is { Id.Length: > 0, TokenHash.Length: 64 }).Take(MaxDevices).ToList();
    }
    public bool Dirty { get; set; }
    public IReadOnlyList<DropDevice> Devices { get { lock (_gate) { Prune(); return _devices.ToArray(); } } }
    public string NewCode()
    {
        var code = Token(18);
        lock (_gate) _code = (Sha256(code), _clock.GetUtcNow() + CodeLifetime);
        return code;
    }
    public (DropDevice Device, string Token)? Redeem(string? code, string name)
    {
        if (string.IsNullOrEmpty(code)) return null;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_code is not { } pending || now >= pending.Expires || !CryptographicOperations.FixedTimeEquals(pending.Hash, Sha256(code))) return null;
            _code = null;
            var token = Token(32);
            var device = new DropDevice(Token(9), Clean(name), Convert.ToHexString(Sha256(token)), now, now);
            _devices.Add(device);
            while (_devices.Count > MaxDevices) _devices.Remove(_devices.MinBy(d => d.LastSeenUtc)!);
            Dirty = true;
            return (device, token);
        }
    }
    public DropDevice? Verify(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        var hash = Convert.ToHexString(Sha256(token));
        lock (_gate)
        {
            Prune();
            int i = _devices.FindIndex(d => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(d.TokenHash), Encoding.ASCII.GetBytes(hash)));
            if (i < 0) return null;
            var now = _clock.GetUtcNow();
            if (now - _devices[i].LastSeenUtc > TimeSpan.FromHours(1)) { _devices[i] = _devices[i] with { LastSeenUtc = now }; Dirty = true; }
            return _devices[i];
        }
    }
    public bool Forget(string id) { lock (_gate) { bool removed = _devices.RemoveAll(d => d.Id == id) > 0; Dirty |= removed; return removed; } }
    public bool Rename(string id, string name)
    {
        lock (_gate) { int i = _devices.FindIndex(d => d.Id == id); if (i < 0) return false; _devices[i] = _devices[i] with { Name = Clean(name) }; Dirty = true; return true; }
    }
    public static string NameFor(string? userAgent) => userAgent switch
    {
        { } ua when ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) => "iPhone",
        { } ua when ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) => "iPad",
        { } ua when ua.Contains("Android", StringComparison.OrdinalIgnoreCase) => "Android phone",
        _ => "Browser"
    };
    public static string Token(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Sha256(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    private static string Clean(string? name) { var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(); return s.Length == 0 ? "Phone" : s.Length > 40 ? s[..40] : s; }
    private void Prune() { var cutoff = _clock.GetUtcNow() - IdleExpiry; if (_devices.RemoveAll(d => d.LastSeenUtc < cutoff) > 0) Dirty = true; }
}

public sealed record DropOffer(string Id, string DeviceId, string Path, string Name, long Size, DateTime LastWriteUtc, DateTimeOffset ExpiresUtc);
public sealed record DropText(string Id, string DeviceId, string Text, DateTimeOffset ExpiresUtc);
public sealed class DropOffers(TimeProvider? clock = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    public const int MaxPerDevice = 64;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly List<DropOffer> _files = new();
    private readonly List<DropText> _texts = new();
    public DropOffer Offer(string deviceId, string path, string name, long size, DateTime lastWriteUtc)
    {
        var offer = new DropOffer(DropPairing.Token(9), deviceId, path, name, size, lastWriteUtc, _clock.GetUtcNow() + Lifetime);
        lock (_gate) { _files.RemoveAll(f => f.DeviceId == deviceId && string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)); _files.Add(offer); Trim(_files.Where(f => f.DeviceId == deviceId).Select(f => f.Id).ToList(), id => _files.RemoveAll(f => f.Id == id)); }
        return offer;
    }
    public DropText OfferText(string deviceId, string text)
    {
        var offer = new DropText(DropPairing.Token(9), deviceId, text.Length > ClipboardHistory.MaxLength ? text[..ClipboardHistory.MaxLength] : text, _clock.GetUtcNow() + Lifetime);
        lock (_gate) { _texts.Add(offer); Trim(_texts.Where(t => t.DeviceId == deviceId).Select(t => t.Id).ToList(), id => _texts.RemoveAll(t => t.Id == id)); }
        return offer;
    }
    public IReadOnlyList<DropOffer> Files(string deviceId) { lock (_gate) { Prune(); return _files.Where(f => f.DeviceId == deviceId).ToArray(); } }
    public IReadOnlyList<DropText> Texts(string deviceId) { lock (_gate) { Prune(); return _texts.Where(t => t.DeviceId == deviceId).ToArray(); } }
    public DropOffer? Find(string deviceId, string id) { lock (_gate) { Prune(); return _files.FirstOrDefault(f => f.DeviceId == deviceId && f.Id == id); } }
    public void Revoke(string deviceId, string id) { lock (_gate) _files.RemoveAll(f => f.DeviceId == deviceId && f.Id == id); }
    public void RevokePath(string path) { lock (_gate) _files.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)); }
    public void RevokeDevice(string deviceId) { lock (_gate) { _files.RemoveAll(f => f.DeviceId == deviceId); _texts.RemoveAll(t => t.DeviceId == deviceId); } }
    public void Clear() { lock (_gate) { _files.Clear(); _texts.Clear(); } }
    private void Prune() { var now = _clock.GetUtcNow(); _files.RemoveAll(f => f.ExpiresUtc <= now); _texts.RemoveAll(t => t.ExpiresUtc <= now); }
    private static void Trim(List<string> ids, Action<string> remove) { foreach (var id in ids.Take(Math.Max(0, ids.Count - MaxPerDevice))) remove(id); }
}

public enum DropItemKind { File, Text }
public sealed record DropItem(string Id, DropItemKind Kind, string Name, string? Path, string? Text, long Size, string From, DateTimeOffset ReceivedUtc)
{
    public static DropItem ForFile(string path, string name, long size, string from, DateTimeOffset at) => new(DropPairing.Token(9), DropItemKind.File, name, path, null, size, from, at);
    public static DropItem ForText(string text, string from, DateTimeOffset at) => new(DropPairing.Token(9), DropItemKind.Text, "Text", null, text.Length > ClipboardHistory.MaxLength ? text[..ClipboardHistory.MaxLength] : text, text.Length, from, at);
    public Uri? Link => Kind == DropItemKind.Text && Uri.TryCreate(Text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;
}
public sealed class DropInbox
{
    public const int Capacity = 50;
    private readonly List<DropItem> _items = new();
    public IReadOnlyList<DropItem> Items { get { lock (_items) return _items.ToArray(); } }
    public void Add(DropItem item) { lock (_items) { _items.Insert(0, item); if (_items.Count > Capacity) _items.RemoveAt(_items.Count - 1); } }
    public void Remove(string id) { lock (_items) _items.RemoveAll(i => i.Id == id); }
    public void Clear() { lock (_items) _items.Clear(); }
}
public enum DropRefusal { None, Invalid, TooManyFiles, NotEnoughSpace }
public static class DropAdmission
{
    public const int MaxFiles = 1000;
    public const long SpaceMargin = 1L << 30;
    public static DropRefusal Check(int files, long totalBytes, long freeBytes) => files < 1 || totalBytes < 0 || freeBytes < 0 ? DropRefusal.Invalid : files > MaxFiles ? DropRefusal.TooManyFiles : totalBytes > freeBytes || freeBytes - totalBytes < SpaceMargin ? DropRefusal.NotEnoughSpace : DropRefusal.None;
}
public sealed record DropTrustedPeer(string Fingerprint, string Alias);
public sealed record DropSnapshot(int Version, DropDevice[] Phones, DropTrustedPeer[] Trusted)
{
    public static DropSnapshot Empty => new(1, Array.Empty<DropDevice>(), Array.Empty<DropTrustedPeer>());
}
