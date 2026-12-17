using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Reads copied text unless the source asked clipboard monitors to skip it (password managers do).</summary>
internal static class ClipboardReader
{
    internal sealed record ClipCapture(string? Text, string? Html, string? Rtf, byte[]? Png, byte[]? Dib, string[]? Files);
    public const string ReplayFormat = "KoraIsland.Replay";
    /// <summary>
    /// True when the current clipboard belongs to the named process. Checked before any read: Kora Voice pastes
    /// through delayed-render clipboard data and times its paste by watching reads, so Kora must not touch it.
    /// </summary>
    public static bool OwnedBy(string processName)
    {
        var owner = Native.GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(owner, out var pid);
        try { using var process = Process.GetProcessById((int)pid); return string.Equals(process.ProcessName, processName, StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
    public static string? TryReadText()
    {
        return TryRead(images: false, files: false)?.Text;
    }
    public static ClipCapture? TryRead(bool images, bool files)
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || data.GetDataPresent(ReplayFormat)) return null;
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return null;
            if (data.GetDataPresent("CanIncludeInClipboardHistory") && !AllowsHistory(data.GetData("CanIncludeInClipboardHistory"))) return null;
            if (files && data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
                return new(null, null, null, null, null, paths.Take(ClipStore.MaxFiles).ToArray());
            if (data.GetDataPresent(DataFormats.UnicodeText))
                return new(data.GetData(DataFormats.UnicodeText) as string, Format(data, DataFormats.Html), Format(data, DataFormats.Rtf), null, null, null);
            if (images && TryBytes(data, "PNG", ClipStore.MaxImageBytes) is { } png)
                return new(null, null, null, png, null, null);
            if (images && TryBytes(data, DataFormats.Dib, 64L << 20) is { } dib)
                return new(null, null, null, null, dib, null);
            return null;
        }
        // Third-party formats can throw anything; a clipboard glitch must never take the island down.
        catch (Exception) { return null; }
    }
    private static string? Format(IDataObject data, string format) =>
        data.GetDataPresent(format) && data.GetData(format) is string s && s.Length <= ClipStore.MaxFormatLength ? s : null;
    private static byte[]? TryBytes(IDataObject data, string format, long max)
    {
        if (!data.GetDataPresent(format)) return null;
        return data.GetData(format) switch
        {
            MemoryStream stream when stream.Length is > 0 && stream.Length <= max => stream.ToArray(),
            byte[] bytes when bytes.Length is > 0 && bytes.LongLength <= max => bytes,
            _ => null
        };
    }
    /// <summary>
    /// Every format on the clipboard, held only to put the clipboard back after the translate shortcut borrows it.
    /// Unlike <see cref="TryRead"/> it keeps private and replayed content too, since it is never shown or stored.
    /// Returns an empty object for an empty clipboard and null when the clipboard can't be read in full.
    /// </summary>
    public static DataObject? Snapshot()
    {
        try
        {
            var copy = new DataObject();
            if (Clipboard.GetDataObject() is not { } data) return copy;
            long total = 0;
            foreach (var format in data.GetFormats(autoConvert: false))
            {
                var value = data.GetData(format, autoConvert: false);
                if (value is null) continue;
                total += value switch { MemoryStream m => m.Length, string t => t.Length * 2L, _ => 0 };
                if (total > MaxSnapshotBytes) return null;
                copy.SetData(format, value is MemoryStream stream ? new MemoryStream(stream.ToArray()) : value, autoConvert: false);
            }
            return copy;
        }
        // A format that can't be read means the clipboard can't be put back as it was.
        catch (Exception) { return null; }
    }
    private const long MaxSnapshotBytes = 128L << 20;

    // A DWORD of 0 means "do not keep this in history". Anything unreadable is treated as excluded.
    private static bool AllowsHistory(object? value)
    {
        if (value is not MemoryStream stream || stream.Length < 4) return false;
        var bytes = stream.ToArray();
        return BitConverter.ToInt32(bytes, 0) != 0;
    }
}
