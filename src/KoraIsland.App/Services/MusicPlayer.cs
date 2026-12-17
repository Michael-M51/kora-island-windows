using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KoraIsland.App.Platform;
using KoraIsland.Core;
using Windows.ApplicationModel;
using Windows.System;

namespace KoraIsland.App.Services;

internal static class MusicPlayer
{
    public static readonly (string Id, string Label)[] Choices =
    [
        ("auto", "Current media app"), ("spotify", "Spotify"), ("windows", "Windows Media Player"),
        ("apple", "Apple Music (web)"), ("youtube", "YouTube Music (web)")
    ];

    public static string OpenLabel(string player) => player == "auto" ? "Open current player"
        : "Open " + (Choices.FirstOrDefault(item => item.Id == player).Label ?? Path.GetFileNameWithoutExtension(player));

    public static async Task<bool> OpenAsync(string choice, string sourceAppId)
    {
        try
        {
            var player = AppSettings.NormalizeMusicPlayer(choice);
            switch (player)
            {
                case "auto": return await OpenSourceAsync(sourceAppId);
                case "spotify": return Focus("Spotify") || await OpenProtocolAsync("spotify:");
                case "windows": return await OpenProtocolAsync("mswindowsmusic:");
                case "apple": return await Launcher.LaunchUriAsync(new Uri("https://music.apple.com/"));
                case "youtube": return await Launcher.LaunchUriAsync(new Uri("https://music.youtube.com/"));
            }
            if (!File.Exists(player)) return false;
            if (Focus(Path.GetFileNameWithoutExtension(player), player)) return true;
            using var process = Process.Start(new ProcessStartInfo(player) { UseShellExecute = false });
            return process is not null;
        }
        catch (Exception error) { AppLog.Write("Media.OpenPlayer", error); return false; }
    }

    private static async Task<bool> OpenProtocolAsync(string protocol)
    {
        var uri = new Uri(protocol);
        return await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri) == LaunchQuerySupportStatus.Available
            && await Launcher.LaunchUriAsync(uri);
    }

    // A session supplies an app ID, never a command or URL. Only activate the matching package entry
    // or an existing window for desktop sources (which commonly advertise an executable name).
    private static async Task<bool> OpenSourceAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Contains('!'))
        {
            var package = AppInfo.GetFromAppUserModelId(id)?.Package;
            if (package is null) return false;
            var entry = (await package.GetAppListEntriesAsync()).FirstOrDefault(app => app.AppUserModelId == id);
            return entry is not null && await entry.LaunchAsync();
        }
        var name = id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(id) : id;
        if (name.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase)) name = "msedge";
        if (name.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase)) name = "chrome";
        return Focus(name) || (name.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && await OpenProtocolAsync("spotify:"));
    }

    private static bool Focus(string name, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var processes = Process.GetProcessesByName(name);
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero || process.Id == Environment.ProcessId) continue;
                    if (path is not null && !path.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Native.IsIconic(window)) Native.ShowWindow(window, Native.SwRestore);
                    return Native.SetForegroundWindow(window);
                }
                catch (InvalidOperationException) { } // Closed during the lookup.
                catch (System.ComponentModel.Win32Exception) { } // Inaccessible process.
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }
}
