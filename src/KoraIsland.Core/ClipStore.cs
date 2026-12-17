using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

public enum ClipKind { Text, Image, Files }

public sealed record ClipEntry(string Id, ClipKind Kind, DateTimeOffset CopiedUtc, bool Pinned,
    string? Text, string? Html, string? Rtf, byte[]? Png, int Width, int Height, string? Fingerprint, string[]? Files)
{
    public static ClipEntry ForText(string text, string? html, string? rtf, DateTimeOffset at) =>
        new(NewId(), ClipKind.Text, at, false, text, Bound(html), Bound(rtf), null, 0, 0, null, null);
    public static ClipEntry ForImage(byte[] png, int width, int height, string fingerprint, DateTimeOffset at) =>
        new(NewId(), ClipKind.Image, at, false, null, null, null, png, width, height, fingerprint, null);
    public static ClipEntry ForFiles(string[] paths, DateTimeOffset at) =>
        new(NewId(), ClipKind.Files, at, false, null, null, null, null, 0, 0, null, paths.Take(ClipStore.MaxFiles).ToArray());

    public long Bytes => 2L * ((Text?.Length ?? 0) + (Html?.Length ?? 0) + (Rtf?.Length ?? 0) + (Files?.Sum(f => f.Length) ?? 0)) + (Png?.LongLength ?? 0);
    public string Key => Kind switch
    {
        ClipKind.Text => "t:" + Text,
        ClipKind.Image => "i:" + Fingerprint,
        ClipKind.Files => "f:" + string.Join("\n", (Files ?? Array.Empty<string>()).Select(f => f.ToUpperInvariant()).OrderBy(f => f, StringComparer.Ordinal)),
        _ => "?"
    };
    public bool Matches(string query) => string.IsNullOrEmpty(query) || Kind switch
    {
        ClipKind.Text => Text!.Contains(query, StringComparison.CurrentCultureIgnoreCase),
        ClipKind.Files => Files!.Any(f => System.IO.Path.GetFileName(f).Contains(query, StringComparison.CurrentCultureIgnoreCase)),
        ClipKind.Image => "image".Contains(query, StringComparison.CurrentCultureIgnoreCase),
        _ => false
    };

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];
    private static string? Bound(string? format) => format is { Length: > 0 and <= ClipStore.MaxFormatLength } ? format : null;
}

/// <summary>Clipboard history for Clips: recent entries and pins are memory-bounded and never persisted here.</summary>
public sealed class ClipStore
{
    public const int Capacity = 25, MaxPins = 10, MaxFiles = 64;
    public const int MaxTextLength = ClipboardHistory.MaxLength, MaxFormatLength = 1_000_000;
    public const long MaxImageBytes = 8L << 20, MaxTotalBytes = 64L << 20;
    private readonly List<ClipEntry> _items = new();

    public IReadOnlyList<ClipEntry> Pinned => _items.Where(e => e.Pinned).ToArray();
    public IReadOnlyList<ClipEntry> Recent => _items.Where(e => !e.Pinned).ToArray();
    public long TotalBytes => _items.Sum(e => e.Bytes);
    public ClipEntry? Get(string id) => _items.FirstOrDefault(e => e.Id == id);

    public bool Add(ClipEntry entry)
    {
        if (!Valid(entry)) return false;
        int existing = _items.FindIndex(e => e.Key == entry.Key);
        if (existing >= 0)
        {
            var keep = _items[existing]; _items.RemoveAt(existing); _items.Insert(0, keep with { CopiedUtc = entry.CopiedUtc });
            return true;
        }
        if (Pinned.Sum(e => e.Bytes) + entry.Bytes > MaxTotalBytes) return false;
        _items.Insert(0, entry);
        while (Recent.Count > Capacity || TotalBytes > MaxTotalBytes)
        {
            var oldest = _items.LastOrDefault(e => !e.Pinned);
            if (oldest is null) { _items.Remove(entry); return false; }
            _items.Remove(oldest);
        }
        return true;
    }
    public bool Pin(string id) => Set(id, true);
    public bool Unpin(string id) => Set(id, false);
    public bool Remove(string id) => _items.RemoveAll(e => e.Id == id) > 0;
    public void Promote(string id, DateTimeOffset at)
    {
        int i = _items.FindIndex(e => e.Id == id);
        if (i < 0) return;
        var entry = _items[i] with { CopiedUtc = at }; _items.RemoveAt(i); _items.Insert(0, entry);
    }
    public void Clear(bool keepPins) => _items.RemoveAll(e => !keepPins || !e.Pinned);
    public IReadOnlyList<ClipEntry> Search(string query, ClipKind? kind) =>
        _items.Where(e => (kind is null || e.Kind == kind) && e.Matches((query ?? "").Trim())).ToArray();
    public void RestorePins(IEnumerable<ClipEntry> pins)
    {
        foreach (var pin in pins.Where(Valid).Take(MaxPins))
            if (!_items.Any(e => e.Key == pin.Key) && Pinned.Sum(e => e.Bytes) + pin.Bytes <= MaxTotalBytes)
                _items.Add(pin with { Pinned = true });
    }

    private bool Set(string id, bool pinned)
    {
        int i = _items.FindIndex(e => e.Id == id);
        if (i < 0 || (pinned && !_items[i].Pinned && (Pinned.Count >= MaxPins || TotalBytes > MaxTotalBytes))) return false;
        _items[i] = _items[i] with { Pinned = pinned };
        while (Recent.Count > Capacity || TotalBytes > MaxTotalBytes)
        {
            var oldest = _items.LastOrDefault(e => !e.Pinned);
            if (oldest is null) break;
            _items.Remove(oldest);
        }
        return true;
    }
    private static bool Valid(ClipEntry e) => e is not null && Enum.IsDefined(e.Kind) && e.Id is { Length: > 0 and <= 64 } && e.Bytes <= MaxTotalBytes && e.Bytes >= 0
        && (e.Kind switch
        {
            ClipKind.Text => !string.IsNullOrWhiteSpace(e.Text) && e.Text.Length <= MaxTextLength && (e.Html?.Length ?? 0) <= MaxFormatLength && (e.Rtf?.Length ?? 0) <= MaxFormatLength,
            ClipKind.Image => e.Png is { Length: > 0 } png && png.LongLength <= MaxImageBytes && e.Width is > 0 and <= 40000 && e.Height is > 0 and <= 40000 && !string.IsNullOrEmpty(e.Fingerprint),
            ClipKind.Files => e.Files is { Length: > 0 and <= MaxFiles } && e.Files.All(f => !string.IsNullOrWhiteSpace(f) && f.Length <= 32767),
            _ => false
        });
}

/// <summary>Contents of the optional DPAPI-encrypted pin file, after decryption.</summary>
public sealed record ClipPins(int Version, ClipEntry[] Pins);
