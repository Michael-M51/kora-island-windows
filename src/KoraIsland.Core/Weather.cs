namespace KoraIsland.Core;

/// <summary>Which picture to draw. The app draws these as line icons: Segoe Fluent Icons has no rain, snow or storm glyphs.</summary>
public enum WeatherIcon { Sun, Moon, PartlySunny, PartlyCloudyNight, Cloud, Fog, Drizzle, Rain, Snow, Storm }

public sealed record WeatherCondition(string Text, WeatherIcon Icon);

/// <summary>WMO weather interpretation codes, as returned by Open-Meteo.</summary>
public static class Weather
{
    public static WeatherCondition Describe(int code, bool day = true) => code switch
    {
        0 => new("Clear", day ? WeatherIcon.Sun : WeatherIcon.Moon),
        1 or 2 => new("Partly cloudy", day ? WeatherIcon.PartlySunny : WeatherIcon.PartlyCloudyNight),
        3 => new("Overcast", WeatherIcon.Cloud),
        45 or 48 => new("Fog", WeatherIcon.Fog),
        >= 51 and <= 57 => new("Drizzle", WeatherIcon.Drizzle),
        >= 61 and <= 67 or >= 80 and <= 82 => new("Rain", WeatherIcon.Rain),
        >= 71 and <= 77 or 85 or 86 => new("Snow", WeatherIcon.Snow),
        >= 95 and <= 99 => new("Thunderstorm", WeatherIcon.Storm),
        _ => new("Cloudy", WeatherIcon.Cloud)
    };
}
