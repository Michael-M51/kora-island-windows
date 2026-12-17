using System;
using System.Collections.Generic;
using System.IO;
using KoraIsland.Core;

/// <summary>Finding the portable install older settings pointed at. Registered from Program.cs.</summary>
static class LegacyVoiceDataTests
{
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
    }

    public static void Register(Action<string, Action> test)
    {
        test("legacy engine location is read from older settings", () =>
            Equal(@"C:\Tools\Voice\engine.exe", LegacyVoiceData.EngineLocation("""{"Theme":"Dark","HandyPath":"C:\\Tools\\Voice\\engine.exe"}""")));
        foreach (var json in new[] { "{}", """{"HandyPath":""}""", """{"HandyPath":"relative\\engine.exe"}""", """{"HandyPath":5}""", "[]", "not json" })
        {
            var captured = json;
            test("legacy engine location ignores [" + json + "]", () => Equal(null, LegacyVoiceData.EngineLocation(captured)));
        }
        test("legacy import folder is the portable install's data", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "kora-legacy-" + Guid.NewGuid().ToString("N"));
            try
            {
                var install = Path.Combine(root, "Voice");
                Directory.CreateDirectory(Path.Combine(install, "Data"));
                var settings = Path.Combine(root, "settings.json");
                File.WriteAllText(settings, "{\"HandyPath\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(install, "engine.exe")) + "}");
                Equal(null, LegacyVoiceData.ImportFolder(settings)); // no portable marker yet
                File.WriteAllText(Path.Combine(install, "portable"), "marker");
                Equal(Path.Combine(install, "Data"), LegacyVoiceData.ImportFolder(settings));
            }
            finally { Directory.Delete(root, recursive: true); }
        });
        test("legacy import folder is null without a settings file", () =>
            Equal(null, LegacyVoiceData.ImportFolder(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "settings.json"))));
    }
}
