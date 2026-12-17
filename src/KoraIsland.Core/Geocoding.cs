using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KoraIsland.Core;

/// <summary>A weather place the user picked, stored with its coordinates so "Paris" never means the wrong Paris.</summary>
public sealed record SavedPlace(string Name, string Detail, string CountryCode, double Latitude, double Longitude)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && double.IsFinite(Latitude) && double.IsFinite(Longitude)
        && Math.Abs(Latitude) <= 90 && Math.Abs(Longitude) <= 180;
    /// <summary>Same spot to about 100 m, for de-duplication.</summary>
    public bool SameSpot(SavedPlace other) => Math.Abs(Latitude - other.Latitude) < 0.001 && Math.Abs(Longitude - other.Longitude) < 0.001;
}

/// <summary>Open-Meteo geocoder results → places with a readable "region, country" line.</summary>
public static class Geocoding
{
    public static IReadOnlyList<SavedPlace> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return Array.Empty<SavedPlace>();
            return results.EnumerateArray().Select(Place).Where(p => p is { IsValid: true }).Select(p => p!).ToList();
        }
        catch (JsonException) { return Array.Empty<SavedPlace>(); }
    }

    private static SavedPlace? Place(JsonElement r)
    {
        string Text(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        if (!r.TryGetProperty("latitude", out var lat) || !r.TryGetProperty("longitude", out var lon)
            || !lat.TryGetDouble(out var la) || !lon.TryGetDouble(out var lo)) return null;
        var name = Text("name");
        var detail = string.Join(", ", new[] { Text("admin1"), Text("country") }
            .Where(x => x.Length > 0 && !x.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct());
        return new(name, detail, Text("country_code").ToUpperInvariant(), la, lo);
    }
}
