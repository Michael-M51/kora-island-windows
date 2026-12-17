using System;
using System.IO;

namespace KoraIsland.App.Services;

internal static class AppLog
{
    public static readonly string DataDirectory = DataPath();
    private static string DataPath()
    {
        var reviewPath = Environment.GetEnvironmentVariable("KORA_ISLAND_DATA_DIR");
        return !string.IsNullOrWhiteSpace(reviewPath) && Path.IsPathFullyQualified(reviewPath)
            ? Path.GetFullPath(reviewPath) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kora", "Island");
    }
    private static readonly object Gate = new();
    public static void Write(string scope, Exception? error = null)
    {
        // Deliberately omit Message, stack traces, file paths, notification text and media titles.
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                var path = Path.Combine(DataDirectory, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                    File.Move(path, path + ".previous", true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {scope}"
                    + (error is null ? "" : $" {error.GetType().Name} HRESULT=0x{error.HResult:X8}") + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
