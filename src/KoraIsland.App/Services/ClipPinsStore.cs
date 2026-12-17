using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Optional DPAPI file containing pinned clips only; recent history is never written.</summary>
internal sealed class ClipPinsStore(string path)
{
    private static readonly byte[] Entropy = "Kora Island pinned clips"u8.ToArray();
    public bool IsReadOnly { get; private set; }

    public IReadOnlyList<ClipEntry> Load()
    {
        IsReadOnly = false;
        try
        {
            if (new FileInfo(path).Length > ClipStore.MaxTotalBytes * 2) throw new InvalidDataException();
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            if (JsonSerializer.Deserialize<ClipPins>(json) is not { Version: 1, Pins: { } pins }) throw new InvalidDataException();
            return pins.Take(ClipStore.MaxPins).ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return Array.Empty<ClipEntry>(); }
        catch (Exception e) when (e is CryptographicException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // An unreadable file is different from an empty pin list, which the exit flush deletes.
            IsReadOnly = true;
            AppLog.Write("Clips.LoadPins", e);
            return Array.Empty<ClipEntry>();
        }
    }
    public void Save(IReadOnlyList<ClipEntry> pins)
    {
        if (pins.Count == 0) { Delete(); return; }
        EnsureWritable();
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new ClipPins(1, pins.Take(ClipStore.MaxPins).ToArray())), Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, overwrite: true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Delete() { EnsureWritable(); if (File.Exists(path)) File.Delete(path); }
    private void EnsureWritable()
    {
        if (IsReadOnly) throw new IOException("Saved pins could not be loaded. Reload them before saving.");
    }
}
