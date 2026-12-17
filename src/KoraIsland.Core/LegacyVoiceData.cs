using System;
using System.IO;
using System.Text.Json;

namespace KoraIsland.Core;

/// <summary>
/// Before 0.3, Kora could run its voice engine from a portable install elsewhere on the PC, named by a
/// settings key that no longer exists. Kora Voice imports that install's data on its first start, so Kora
/// reads the old key straight from the settings file (the settings record no longer has it) and passes
/// the install's data folder along. This file is the only place the old key name is kept.
/// </summary>
public static class LegacyVoiceData
{
    private const string EngineLocationKey = "HandyPath";

    /// <summary>The engine program the older settings pointed at, or null.</summary>
    public static string? EngineLocation(string settingsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(settingsJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(EngineLocationKey, out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } path
                && Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The data folder of the portable install the older settings pointed at: a <c>Data</c> folder beside a
    /// <c>portable</c> marker next to the program. Null when there is none, so the engine uses its default.
    /// </summary>
    public static string? ImportFolder(string settingsFile)
    {
        try
        {
            if (!File.Exists(settingsFile) || EngineLocation(File.ReadAllText(settingsFile)) is not { } engine) return null;
            var folder = Path.GetDirectoryName(engine);
            if (folder is null) return null;
            var data = Path.Combine(folder, "Data");
            return File.Exists(Path.Combine(folder, "portable")) && Directory.Exists(data) ? data : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
