using System;
using System.IO;
using System.Text.Json;

namespace KoraIsland.Core;

public sealed record LoadResult<T>(T Value, bool Recovered, string? ErrorCode);

/// <summary>Small local records only. Call disk writes off the UI thread.</summary>
public sealed class AtomicJsonStore<T> where T : class
{
    private readonly string _path;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
    };
    public AtomicJsonStore(string path) => _path = path;

    /// <summary>An existing file could not be read or preserved. A successful reload allows writes again.</summary>
    public bool IsReadOnly { get; private set; }

    public LoadResult<T> Load(Func<T> defaults)
    {
        lock (_gate)
        {
            IsReadOnly = false;
            try
            {
                // A corrupted or maliciously enlarged configuration should not exhaust memory.
                if (new FileInfo(_path).Length > 2 * 1024 * 1024) throw new InvalidDataException();
                var value = JsonSerializer.Deserialize<T>(File.ReadAllText(_path), Options);
                if (value is null) throw new JsonException();
                return new(value, false, null);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(defaults(), false, null);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            {
                try { File.Move(_path, _path + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")); }
                catch (Exception move) when (move is IOException or UnauthorizedAccessException) { IsReadOnly = true; }
                return new(defaults(), true, e.GetType().Name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A sharing violation says nothing about the contents. Never save defaults over the original.
                IsReadOnly = true;
                return new(defaults(), true, e.GetType().Name);
            }
        }
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            if (IsReadOnly) throw new IOException("The original file could not be loaded. Reload it before saving.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, value, Options);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
