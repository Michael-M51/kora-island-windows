using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KoraIsland.Core;

/// <summary>Weather icons and forecast parsing. Registered from Program.cs.</summary>
static class WeatherTests
{
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
    }
    private static void Near(double expected, double actual, double tolerance = 1e-6)
    {
        if (Math.Abs(expected - actual) > tolerance) throw new Exception($"Expected {expected}; received {actual}");
    }
    private static void True(bool value) { if (!value) throw new Exception("Expected true"); }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    // Trimmed from a real Open-Meteo answer for New York, just after midnight on Monday 28 September 2026.
    private const string Sample = """
        {"current":{"time":"2026-09-28T00:15","temperature_2m":60.2,"apparent_temperature":56.9,"weather_code":55,"is_day":0},
         "hourly":{"time":["2026-09-27T23:00","2026-09-28T00:00","2026-09-28T01:00","2026-09-28T02:00","2026-09-28T13:00"],
                   "temperature_2m":[61.0,60.2,59.7,null,-0.3],"weather_code":[55,55,61,63,0],
                   "precipitation_probability":[90,83,87,89,null],"is_day":[0,0,0,0,1]},
         "daily":{"time":["2026-09-28","2026-09-29","2026-09-30"],"weather_code":[63,3,0],
                  "temperature_2m_max":[63.1,70.5,73.5],"temperature_2m_min":[58.8,56.8,62.7],"precipitation_probability_max":[89,4,null]}}
        """;

    public static void Register(Action<string, Action> test)
    {
        test("clear sky is a sun by day and a moon by night", () =>
        {
            Equal(WeatherIcon.Sun, Weather.Describe(0).Icon); Equal(WeatherIcon.Moon, Weather.Describe(0, day: false).Icon);
            Equal(WeatherIcon.PartlyCloudyNight, Weather.Describe(2, day: false).Icon);
        });
        test("weather codes map to rain, snow, storm, fog and drizzle icons", () =>
        {
            Equal(WeatherIcon.Rain, Weather.Describe(63).Icon); Equal(WeatherIcon.Rain, Weather.Describe(81).Icon);
            Equal(WeatherIcon.Snow, Weather.Describe(75).Icon); Equal(WeatherIcon.Storm, Weather.Describe(95).Icon);
            Equal(WeatherIcon.Fog, Weather.Describe(45).Icon); Equal(WeatherIcon.Drizzle, Weather.Describe(53).Icon);
            Equal(WeatherIcon.Cloud, Weather.Describe(3).Icon); Equal("Cloudy", Weather.Describe(12345).Text);
        });
        test("forecast reads the current conditions", () =>
        {
            var w = Forecast.Parse(Sample, "New York", 40.71, -74.01, fahrenheit: true, Us);
            Near(60.2, w.Temperature); Near(56.9, w.FeelsLike); Equal("Drizzle", w.Condition.Text); Equal("°F", w.Unit);
            Equal("New York", w.Place); Near(40.71, w.Latitude); Near(-74.01, w.Longitude);
        });
        test("today's high and low come from the first day", () =>
        {
            var w = Forecast.Parse(Sample, "NY", 0, 0, true, Us);
            Near(63.1, w.High); Near(58.8, w.Low); Equal("63° / 59°", w.Range);
        });
        test("hourly starts at the current hour and skips missing values", () =>
        {
            var hours = Forecast.Parse(Sample, "NY", 0, 0, true, Us).Hours;
            Equal("Now|1 AM|1 PM", string.Join("|", hours.Select(h => h.Label)));
            Equal(WeatherIcon.Sun, hours[2].Condition.Icon); Equal(WeatherIcon.Rain, hours[1].Condition.Icon);
        });
        test("hourly labels follow a 24-hour culture", () =>
            Equal("01:00", Forecast.Parse(Sample, "NY", 0, 0, false, German).Hours[1].Label));
        test("night hours use night icons", () =>
        {
            var w = Forecast.Parse("""
                {"current":{"time":"2026-09-28T02:00","temperature_2m":10,"weather_code":0,"is_day":0},
                 "hourly":{"time":["2026-09-28T02:00","2026-09-28T03:00"],"temperature_2m":[10,9],"weather_code":[0,2],"is_day":[0,0]}}
                """, "X", 0, 0, false, Us);
            Equal(WeatherIcon.Moon, w.Condition.Icon); Equal(WeatherIcon.Moon, w.Hours[0].Condition.Icon); Equal(WeatherIcon.PartlyCloudyNight, w.Hours[1].Condition.Icon);
        });
        test("rounded temperatures never show minus zero", () =>
            Equal("0°", Forecast.Parse(Sample, "NY", 0, 0, true, Us).Hours[2].Short));
        test("chance of rain shows only when it is likely enough", () =>
        {
            var w = Forecast.Parse(Sample, "NY", 0, 0, true, Us);
            Equal("83%", w.Hours[0].ChanceText); Equal("", w.Hours[2].ChanceText); Equal("", w.Days[1].ChanceText); Equal("89%", w.Days[0].ChanceText);
        });
        test("daily labels start with today", () =>
            Equal("Today|Tue|Wed", string.Join("|", Forecast.Parse(Sample, "NY", 0, 0, true, Us).Days.Select(d => d.Label))));
        test("daily range bars sit on the week's span", () =>
        {
            var days = Forecast.Parse(Sample, "NY", 0, 0, true, Us).Days;
            Near((58.8 - 56.8) / (73.5 - 56.8), days[0].Lead); Near((63.1 - 58.8) / (73.5 - 56.8), days[0].Span);
            True(days.All(d => Math.Abs(d.Lead + d.Span + d.Tail - 1) < 1e-9 && d.Lead >= 0 && d.Span >= 0 && d.Tail >= 0));
            Near(0, days[1].Lead); Near(0, days[2].Tail);
        });
        test("a forecast without current conditions is an error", () =>
            Throws<KeyNotFoundException>(() => Forecast.Parse("{\"daily\":{}}", "X", 0, 0, true, Us)));
        test("a forecast without hourly or daily data still has the current conditions", () =>
        {
            var w = Forecast.Parse("{\"current\":{\"temperature_2m\":20,\"weather_code\":0}}", "X", 0, 0, false, Us);
            Equal(0, w.Hours.Count); Equal(0, w.Days.Count); Near(20, w.High); Near(20, w.FeelsLike);
        });
        test("forecast query asks for the next day and week in local time", () =>
        {
            var url = Forecast.Url(40.712776, -74.005974, fahrenheit: true);
            True(url.StartsWith("https://api.open-meteo.com/v1/forecast?latitude=40.7128&longitude=-74.006&"));
            True(url.Contains("forecast_hours=24") && url.Contains("forecast_days=7") && url.Contains("timezone=auto") && url.Contains("temperature_unit=fahrenheit"));
        });
    }
}
