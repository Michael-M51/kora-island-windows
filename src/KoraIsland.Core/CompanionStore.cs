using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KoraIsland.Core;

public sealed record CompanionLoadResult(CompanionCollection Collection, bool Recovered, bool ReadOnly, string? Message);

/// <summary>Local collection record with serialized atomic replacement and a recoverable previous save.</summary>
public sealed class CompanionStore
{
    private const long MaximumBytes = 4 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
    };
    private readonly string _path;
    private readonly object _gate;
    private bool _readOnly;
    public CompanionStore(string path) { _path = Path.GetFullPath(path); _gate = Gates.GetOrAdd(_path, _ => new()); }
    public CompanionLoadResult Load()
    {
        lock (_gate)
        {
            _readOnly = false;
            if (!File.Exists(_path))
            {
                var backup = TryRead(_path + ".backup", out var backupError);
                if (backup is not null) return Result(backup, true, "The previous companion save was recovered.");
                foreach (string legacyName in new[] { "pets.json", "companions-v0.json" })
                {
                    string legacyPath = Path.Combine(Path.GetDirectoryName(_path)!, legacyName);
                    if (legacyPath.Equals(_path, StringComparison.OrdinalIgnoreCase) || !File.Exists(legacyPath)) continue;
                    var legacy = TryRead(legacyPath, out var legacyError, legacy: true);
                    if (legacy is not null) return Result(legacy, false, "Existing companions were migrated. The original save is preserved.");
                    _readOnly = true; return new(CompanionCollection.CreateDefault(), true, true, "The existing pet save could not be read. It was preserved; companions are read-only until it is repaired. " + legacyError);
                }
                if (backupError is not null) { _readOnly = true; return new(CompanionCollection.CreateDefault(), true, true, "The companion backup could not be read. It was preserved; companions are read-only until it is repaired."); }
                return new(CompanionCollection.CreateDefault(), false, false, null);
            }
            var collection = TryRead(_path, out var error);
            if (collection is not null) return Result(collection, false, null);
            var recovered = TryRead(_path + ".backup", out _);
            if (recovered is not null)
            {
                PreserveCorrupt(); return Result(recovered, true, "The companion save was damaged. The previous save was recovered and the damaged file was preserved.");
            }
            PreserveCorrupt(); _readOnly = true;
            return new(CompanionCollection.CreateDefault(), true, true, "The companion collection could not be read. Its files were preserved; companions are read-only until it is repaired. " + error);
        }
    }
    public bool Save(CompanionCollection collection)
    {
        if (collection is null) throw new ArgumentNullException(nameof(collection));
        lock (_gate)
        {
            if (_readOnly || collection.Version > CompanionCollection.CurrentVersion) return false;
            if (File.Exists(_path))
            {
                var current = TryRead(_path, out _);
                if (current is null || current.Version > CompanionCollection.CurrentVersion) { _readOnly = true; return false; }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, collection, Options); stream.Flush(flushToDisk: true);
                }
                if (File.Exists(_path)) File.Replace(temp, _path, _path + ".backup", ignoreMetadataErrors: true);
                else File.Move(temp, _path);
                return true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
    private CompanionLoadResult Result(CompanionCollection value, bool recovered, string? message)
    {
        if (value.Version > CompanionCollection.CurrentVersion)
        {
            _readOnly = true;
            return new(value, recovered, true, "This companion save belongs to a newer Kora version. The collection is preserved and cannot be changed by this version.");
        }
        int version = value.Version; value.Normalize();
        return new(value, recovered, false, message ?? (version < CompanionCollection.CurrentVersion ? "The companion save was upgraded without removing companions." : null));
    }
    private static CompanionCollection? TryRead(string path, out string? error, bool legacy = false)
    {
        error = null; if (!File.Exists(path)) return null;
        try
        {
            if (new FileInfo(path).Length > MaximumBytes) throw new InvalidDataException("Save exceeds the collection size limit.");
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            CompanionCollection? value;
            if (legacy && document.RootElement.ValueKind == JsonValueKind.Array)
            {
                value = CompanionCollection.CreateDefault(); value.Pets = document.RootElement.Deserialize<List<CompanionPet>>(Options) ?? throw new JsonException();
                MigrateLegacyPets(value, document.RootElement);
            }
            else
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                value = document.RootElement.Deserialize<CompanionCollection>(Options) ?? throw new JsonException();
                if (!Property(document.RootElement, "version", out _)) value.Version = 0;
                if (value.Version < CompanionCollection.CurrentVersion || legacy)
                {
                    if (Property(document.RootElement, "pets", out var pets) && pets.ValueKind == JsonValueKind.Array) MigrateLegacyPets(value, pets);
                }
            }
            // Reject invalid container shapes through deserialization, retain every unknown species/content record.
            value.Pets ??= new(); value.Habitats ??= new(); value.Moments ??= new(); value.Unlocks ??= new(); value.Settings ??= new();
            return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        { error = e.GetType().Name; return null; }
    }
    private static void MigrateLegacyPets(CompanionCollection value, JsonElement pets)
    {
        int index = 0;
        foreach (var petJson in pets.EnumerateArray())
        {
            if (index >= value.Pets.Count) break;
            var pet = value.Pets[index++];
            if (petJson.ValueKind != JsonValueKind.Object || pet is null) continue;
            if (!Property(petJson, "speciesId", out _) && Property(petJson, "species", out var species))
            {
                if (species.ValueKind == JsonValueKind.String) pet.SpeciesId = species.GetString()?.ToLowerInvariant() ?? "unknown";
                else if (species.TryGetInt32(out int number)) pet.SpeciesId = CompanionCatalog.SpeciesFor((PetSpecies)number)?.Id ?? "legacy-species-" + number;
            }
            if (!Property(petJson, "colorId", out _) && Property(petJson, "color", out var color) && color.ValueKind == JsonValueKind.String) pet.ColorId = color.GetString() ?? pet.ColorId;
        }
    }
    private static bool Property(JsonElement value, string name, out JsonElement result)
    {
        foreach (var property in value.EnumerateObject()) if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { result = property.Value; return true; }
        result = default; return false;
    }
    private void PreserveCorrupt()
    {
        if (!File.Exists(_path)) return;
        try { File.Move(_path, _path + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
