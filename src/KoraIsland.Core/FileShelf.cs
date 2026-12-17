using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KoraIsland.Core;

public sealed record ShelfEntry(string Path, string Name, bool IsDirectory, bool Exists)
{
    public string Kind => !Exists ? "Missing or inaccessible" : IsDirectory ? "Folder" :
        string.IsNullOrEmpty(System.IO.Path.GetExtension(Name)) ? "File" : System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
}
public sealed record ShelfSnapshot(string[] Paths);
public sealed record ShelfAddResult(int Added, int Duplicates, int Invalid, int LimitSkipped);

/// <summary>References only; no method here can delete, move, execute, or upload a user's file.</summary>
public sealed class FileShelf
{
    public const int Capacity = 64;
    private readonly List<ShelfEntry> _items = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    public int Count { get { lock (_items) return _items.Count; } }
    public IReadOnlyList<ShelfEntry> Items { get { lock (_items) return _items.ToArray(); } }
    public async Task<ShelfAddResult> AddAsync(IEnumerable<string> paths, CancellationToken token = default)
    {
        // Bound input enumeration as well as the collection to avoid enormous Explorer selections.
        var input = paths.Take(1024).ToArray();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                int added = 0, duplicates = 0, invalid = 0, limit = 0;
                foreach (var path in input)
                {
                    token.ThrowIfCancellationRequested();
                    ShelfEntry? item = Inspect(path);
                    if (item is null) { invalid++; continue; }
                    lock (_items)
                    {
                        if (_items.Any(x => StringComparer.OrdinalIgnoreCase.Equals(x.Path, item.Path))) { duplicates++; continue; }
                        if (_items.Count >= Capacity) { limit++; continue; }
                        _items.Add(item); added++;
                    }
                }
                return new ShelfAddResult(added, duplicates, invalid, limit);
            }, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    public bool Remove(string path)
    {
        lock (_items) return _items.RemoveAll(x => StringComparer.OrdinalIgnoreCase.Equals(x.Path, path)) > 0;
    }
    public void Clear() { lock (_items) _items.Clear(); }
    public async Task RefreshAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var old = Items;
            var refreshed = await Task.Run(() => old.Select(x =>
            {
                token.ThrowIfCancellationRequested();
                return Inspect(x.Path) ?? (x with { Exists = false });
            }).ToArray(), token).ConfigureAwait(false);
            lock (_items)
            {
                // Preserve removals performed while inspection was pending.
                var kept = new HashSet<string>(_items.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
                _items.Clear(); _items.AddRange(refreshed.Where(x => kept.Contains(x.Path)));
            }
        }
        finally { _gate.Release(); }
    }
    public static ShelfEntry? Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return null;
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path)) return null;
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            var folder = Directory.Exists(full);
            var name = System.IO.Path.GetFileName(full);
            return new(full, string.IsNullOrEmpty(name) ? full : name, folder, folder || File.Exists(full));
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return null; }
    }
}
