using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace KoraIsland.Core;

/// <summary>One hour of the hourly strip. The current hour is labeled "Now".</summary>
public sealed record HourForecast(string Label, double Temperature, WeatherCondition Condition, int Chance)
{
    public string Short => Forecast.Degrees(Temperature);
    public string ChanceText => Forecast.ChanceText(Chance);
}

/// <summary>One day of the week list. Lead, Span and Tail place its low-to-high bar on the week's range; they sum to 1.</summary>
public sealed record DayForecast(string Label, double High, double Low, WeatherCondition Condition, int Chance, double Lead, double Span, double Tail)
{
    public string HighText => Forecast.Degrees(High);
    public string LowText => Forecast.Degrees(Low);
    public string ChanceText => Forecast.ChanceText(Chance);
}

/// <summary>Everything the Weather tab shows for one place.</summary>
public sealed record WeatherSnapshot(string Place, double Latitude, double Longitude, double Temperature, double FeelsLike,
    WeatherCondition Condition, bool Fahrenheit, IReadOnlyList<HourForecast> Hours, IReadOnlyList<DayForecast> Days)
{
    public double High => Days.Count > 0 ? Days[0].High : Temperature;
    public double Low => Days.Count > 0 ? Days[0].Low : Temperature;
    public string Unit => Fahrenheit ? "°F" : "°C";
    public string Short => Forecast.Degrees(Temperature);
    public string Range => $"{Forecast.Degrees(High)} / {Forecast.Degrees(Low)}";
}

/// <summary>Open-Meteo forecasts: now, the next 24 hours and 7 days, in the place's own time zone.</summary>
public static class Forecast
{
    public const int HourCount = 24, DayCount = 7;
    /// <summary>Below this, a chance of rain or snow is not worth showing.</summary>
    public const int NotableChance = 20;

    public static string Url(double latitude, double longitude, bool fahrenheit) =>
        "https://api.open-meteo.com/v1/forecast?latitude=" + latitude.ToString("0.####", CultureInfo.InvariantCulture)
        + "&longitude=" + longitude.ToString("0.####", CultureInfo.InvariantCulture)
        + "&current=temperature_2m,apparent_temperature,weather_code,is_day"
        + "&hourly=temperature_2m,weather_code,precipitation_probability,is_day&forecast_hours=" + HourCount
        + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=" + DayCount
        + "&timezone=auto&temperature_unit=" + (fahrenheit ? "fahrenheit" : "celsius");

    /// <summary>
    /// Throws <see cref="JsonException"/>, <see cref="KeyNotFoundException"/> or <see cref="InvalidOperationException"/>
    /// when the current conditions are missing. Hours and days with gaps are skipped.
    /// </summary>
    public static WeatherSnapshot Parse(string json, string place, double latitude, double longitude, bool fahrenheit, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var current = root.GetProperty("current");
        double temperature = current.GetProperty("temperature_2m").GetDouble();
        // The current hour, in the place's local time; the hourly list starts there.
        var now = Time(current, "time") is { } t ? t.Date.AddHours(t.Hour) : (DateTime?)null;
        var condition = Weather.Describe(current.GetProperty("weather_code").GetInt32(), Number(current, "is_day") != 0);
        return new(place, latitude, longitude, temperature, Number(current, "apparent_temperature") ?? temperature, condition, fahrenheit,
            Hours(root, now, culture), Days(root, now, culture));
    }

    public static string Degrees(double value) => $"{Math.Round(value) + 0.0}°"; // + 0.0 turns -0 into 0
    public static string ChanceText(int chance) => chance >= NotableChance ? $"{chance}%" : "";

    /// <summary>"3 PM" where clocks are 12-hour, "15:00" where they are 24-hour.</summary>
    public static string HourLabel(DateTime time, CultureInfo culture) =>
        culture.DateTimeFormat.ShortTimePattern.Contains('H') ? time.ToString("HH", culture) + culture.DateTimeFormat.TimeSeparator + "00"
            : time.ToString("h tt", culture);

    private static IReadOnlyList<HourForecast> Hours(JsonElement root, DateTime? now, CultureInfo culture)
    {
        if (!root.TryGetProperty("hourly", out var hourly)) return Array.Empty<HourForecast>();
        var (times, temperatures, codes, chances, days) = (Series(hourly, "time"), Series(hourly, "temperature_2m"),
            Series(hourly, "weather_code"), Series(hourly, "precipitation_probability"), Series(hourly, "is_day"));
        var hours = new List<HourForecast>();
        for (int i = 0; i < times.Count && hours.Count < HourCount; i++)
        {
            if (Time(times[i]) is not { } time || time < now || At(temperatures, i) is not { } temperature || At(codes, i) is not { } code) continue;
            var label = time == (now ?? time) && hours.Count == 0 ? "Now" : HourLabel(time, culture);
            hours.Add(new(label, temperature, Weather.Describe((int)code, At(days, i) != 0), Percent(At(chances, i))));
        }
        return hours;
    }

    private static IReadOnlyList<DayForecast> Days(JsonElement root, DateTime? now, CultureInfo culture)
    {
        if (!root.TryGetProperty("daily", out var daily)) return Array.Empty<DayForecast>();
        var (times, highs, lows, codes, chances) = (Series(daily, "time"), Series(daily, "temperature_2m_max"),
            Series(daily, "temperature_2m_min"), Series(daily, "weather_code"), Series(daily, "precipitation_probability_max"));
        var days = new List<(string Label, double High, double Low, WeatherCondition Condition, int Chance)>();
        for (int i = 0; i < times.Count && days.Count < DayCount; i++)
        {
            if (Time(times[i]) is not { } date || At(highs, i) is not { } high || At(lows, i) is not { } low || At(codes, i) is not { } code) continue;
            var label = date.Date == (now?.Date ?? date.Date) && days.Count == 0 ? "Today" : date.ToString("ddd", culture);
            days.Add((label, Math.Max(high, low), Math.Min(high, low), Weather.Describe((int)code), Percent(At(chances, i))));
        }
        if (days.Count == 0) return Array.Empty<DayForecast>();
        double min = days.Min(d => d.Low), range = Math.Max(days.Max(d => d.High) - min, 1e-9);
        return days.Select(d =>
        {
            double lead = (d.Low - min) / range, span = Math.Min((d.High - d.Low) / range, 1 - lead);
            return new DayForecast(d.Label, d.High, d.Low, d.Condition, d.Chance, lead, span, Math.Max(0, 1 - lead - span));
        }).ToList();
    }

    private static IReadOnlyList<JsonElement> Series(JsonElement block, string name) =>
        block.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array ? values.EnumerateArray().ToList() : Array.Empty<JsonElement>();
    private static double? At(IReadOnlyList<JsonElement> values, int i) =>
        i < values.Count && values[i].ValueKind == JsonValueKind.Number && double.IsFinite(values[i].GetDouble()) ? values[i].GetDouble() : null;
    private static double? Number(JsonElement block, string name) =>
        block.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
    private static int Percent(double? value) => (int)Math.Clamp(Math.Round(value ?? 0), 0, 100);
    private static DateTime? Time(JsonElement block, string name) => block.TryGetProperty(name, out var value) ? Time(value) : null;
    private static DateTime? Time(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
}
