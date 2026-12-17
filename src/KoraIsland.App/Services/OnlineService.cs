using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// The two optional online features. Weather uses Open-Meteo and lyrics use LRCLIB: both are free, need no
/// account or key, and receive only what they must (a place name or coordinates; a song's title and artist).
/// </summary>
internal static class OnlineService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        // LRCLIB asks clients to identify themselves.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KoraIsland/0.2");
        return client;
    }

    /// <summary>Places matching what the user typed, best first, via Open-Meteo's geocoder.</summary>
    public static async Task<IReadOnlyList<SavedPlace>> SearchPlacesAsync(string query, int count, CancellationToken token)
    {
        var url = $"https://geocoding-api.open-meteo.com/v1/search?count={count}&format=json&language=en&name=" + Uri.EscapeDataString(query.Trim());
        return Geocoding.Parse(await Http.GetStringAsync(url, token));
    }

    /// <summary>City name → the best match, or null. Used for older settings saved as plain names.</summary>
    public static async Task<(double Lat, double Lon, string Name)?> FindPlaceAsync(string city, CancellationToken token) =>
        (await SearchPlacesAsync(city, 1, token)).FirstOrDefault() is { } p ? (p.Latitude, p.Longitude, p.Name) : null;

    /// <summary>Now, the next 24 hours and the next 7 days.</summary>
    public static async Task<WeatherSnapshot> WeatherAsync(double lat, double lon, string place, bool fahrenheit, CancellationToken token) =>
        Forecast.Parse(await Http.GetStringAsync(Forecast.Url(lat, lon, fahrenheit), token), place, lat, lon, fahrenheit);

    /// <summary>Synced lyrics from LRCLIB, or an empty list when the song has none.</summary>
    public static async Task<IReadOnlyList<LyricLine>> LyricsAsync(string title, string artist, double durationSeconds, CancellationToken token)
    {
        var query = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
        if (durationSeconds > 0) query += "&duration=" + Math.Round(durationSeconds).ToString(CultureInfo.InvariantCulture);
        using var response = await Http.GetAsync("https://lrclib.net/api/get?" + query, token);
        if (!response.IsSuccessStatusCode) return Array.Empty<LyricLine>();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        return body.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String
            ? Lyrics.Parse(synced.GetString()) : Array.Empty<LyricLine>();
    }
}
