using System;
using System.Collections.Generic;
using System.Linq;
using KoraIsland.Core;

static class FeatureSettingsTests
{
    private static void Check(bool condition) { if (!condition) throw new Exception("Feature settings contract failed."); }
    public static void Register(Action<string, Action> test)
    {
        test("new feature settings have private defaults and bounded values", () =>
        {
            var defaults = new AppSettings();
            Check(!defaults.DropEnabled && !defaults.BrightnessEnabled && !defaults.AccessoriesEnabled && !defaults.KeepPinnedClips);
            Check(defaults.TimersEnabled && defaults.TimerSound && defaults.ControlsEnabled && defaults.ClipboardImages && defaults.ClipboardFiles);
            var settings = new AppSettings
            {
                FocusWorkMinutes = 0, FocusBreakMinutes = 500, FocusLongBreakMinutes = -1,
                LastTimerSeconds = int.MaxValue, DropBrowserPort = 53317, DropName = new string('x', 80),
                DropFolder = "relative", AccessoryLowPercent = 90,
                FavoriteOutputs = new[] { "a", " A ", "", "b" },
                HiddenAccessories = Enumerable.Range(0, 100).Select(i => i.ToString()).ToArray(),
                AccessoryNames = new Dictionary<string, string> { ["device"] = new string('y', 70) }
            }.Normalize();
            Check(settings.FocusWorkMinutes == 1 && settings.FocusBreakMinutes == 120 && settings.FocusLongBreakMinutes == 1);
            Check(settings.LastTimerSeconds == 86400 && settings.DropBrowserPort == AppSettings.DefaultDropPort);
            Check(settings.DropFolder == "" && settings.DropName.Length == 40 && settings.AccessoryLowPercent == 40);
            Check(settings.FavoriteOutputs.SequenceEqual(new[] { "a", "b" }) && settings.HiddenAccessories.Length == 64);
            Check(settings.AccessoryNames["device"].Length == 40);
        });
        test("song clicks default to the session and only accept known players or a local executable", () =>
        {
            Check(new AppSettings().MusicPlayer == "auto");
            foreach (var id in new[] { "spotify", "windows", "apple", "youtube", @"D:\My Music\Player.EXE" })
                Check(new AppSettings { MusicPlayer = id }.Normalize().MusicPlayer == id);
            foreach (var invalid in new[] { null, "", "player.exe", "file:///bad.exe", @"\\share\player.exe",
                @"C:\Music\go.lnk", @"C:\Music\go.exe --open", "C:\\go.exe\" --open \"bad.exe" })
                Check(new AppSettings { MusicPlayer = invalid! }.Normalize().MusicPlayer == "auto");
        });
        test("module availability always leaves notes and follows every switch", () =>
        {
            var settings = new AppSettings
            {
                MediaEnabled = false, ShelfEnabled = false, ClipboardEnabled = false, DictationEnabled = false,
                WeatherEnabled = false, TimersEnabled = false, ControlsEnabled = false
            };
            Check(Enum.GetValues<IslandModule>().Where(settings.ModuleEnabled).SequenceEqual(new[] { IslandModule.Notes }));
            Check(!settings.ModuleEnabled((IslandModule)99));
            Check((settings with { DropEnabled = true }).ModuleEnabled(IslandModule.Drop));
            Check(!new AppSettings().ModuleEnabled((IslandModule)6));
            Check((int)IslandModule.Timers == 7 && (int)IslandModule.Drop == 8 && (int)IslandModule.Controls == 9);
        });
    }
}
