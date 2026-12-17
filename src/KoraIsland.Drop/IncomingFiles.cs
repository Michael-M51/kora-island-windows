using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.Drop;

public sealed class IncomingFileException(string reason) : Exception(reason);

public static class IncomingFiles
{
    private static readonly object NameGate = new();
    private static readonly object SpaceGate = new();
    private static readonly System.Collections.Generic.Dictionary<string, long> Reserved = new(StringComparer.OrdinalIgnoreCase);
    private sealed class SpaceLease(string root, long size) : IDisposable
    {
        private bool _released;
        public void Dispose()
        {
            lock (SpaceGate)
            {
                if (_released) return;
                _released = true;
                if (Reserved.TryGetValue(root, out var amount))
                {
                    if (amount <= size) Reserved.Remove(root);
                    else Reserved[root] = amount - size;
                }
            }
        }
    }

    public static async Task<string> ReceiveAsync(Stream body, string folder, string claimedName, long size, string? sha256, CancellationToken token, Func<string, string, string>? commit = null)
    {
        if (size < 0) throw new IncomingFileException(nameof(DropRefusal.Invalid));
        Directory.CreateDirectory(folder);
        using var reservation = Reserve(folder, size);
        if (sha256 is not null && (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))) throw new IncomingFileException("Invalid checksum");
        var partial = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".kora-partial");
        try
        {
            using var hash = sha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
            try
            {
                await using var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
                int read;
                while ((read = await body.ReadAsync(buffer.AsMemory(), token)) > 0)
                {
                    written += read;
                    if (written > size) throw new IncomingFileException("Longer than declared");
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                    hash?.AppendData(buffer, 0, read);
                }
                await file.FlushAsync(token);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            if (written != size) throw new IncomingFileException("Shorter than declared");
            if (hash is not null && !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase)) throw new IncomingFileException("Checksum mismatch");
            token.ThrowIfCancellationRequested();
            MarkFromInternet(partial);
            lock (NameGate)
            {
                token.ThrowIfCancellationRequested();
                var name = DropNames.Unique(DropNames.Safe(claimedName), n => File.Exists(Path.Combine(folder, n)) || Directory.Exists(Path.Combine(folder, n)));
                var final = Path.Combine(folder, name);
                return commit is null ? Move(partial, final) : commit(partial, final);
            }
        }
        finally { try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    private static SpaceLease Reserve(string folder, long size)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        if (root is null) throw new IncomingFileException(nameof(DropRefusal.NotEnoughSpace));
        lock (SpaceGate)
        {
            var drive = new DriveInfo(root);
            var available = drive.AvailableFreeSpace;
            Reserved.TryGetValue(root, out var reserved);
            var effectiveFree = Math.Max(0, available - Math.Min(available, reserved));
            if (DropAdmission.Check(1, size, effectiveFree) != DropRefusal.None)
                throw new IncomingFileException(nameof(DropRefusal.NotEnoughSpace));
            Reserved[root] = checked(reserved + size);
            return new SpaceLease(root, size);
        }
    }
    private static string Move(string partial, string final) { File.Move(partial, final); return final; }
    private static void MarkFromInternet(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }
}
