using System;
using System.Linq;
using System.Text.Json;

namespace KoraIsland.Core;

public enum DictationState { Idle, Listening, Transcribing, Error }
public enum DictationMessageKind { Hello, Ping, State, Text, Level, Live, Stats, Reply, Event }

/// <summary>The voice engine's productivity totals: all time and since local midnight.</summary>
public sealed record DictationStats(long Words, TimeSpan Saved, long Dictations, long WordsToday, TimeSpan SavedToday, long DictationsToday)
{
    /// <summary>Words per dictation to one decimal, as the engine's own history page shows it.</summary>
    public double AverageWords => Dictations == 0 ? 0 : Math.Round((double)Words / Dictations, 1);

    /// <summary>h:mm:ss with whole seconds, the engine's own format ("3:05:00", "52:00:00").</summary>
    public static string Duration(TimeSpan time)
    {
        long seconds = Math.Max(0, (long)Math.Floor(time.TotalSeconds));
        return $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}";
    }
}

/// <summary>
/// One line from the voice engine: <c>{"t": kind, "v": value}</c>, a reply <c>{"t":"reply","id":n,"ok"|"err":…}</c>
/// or an event <c>{"t":"event","n":name,"v":payload}</c>. Anything unexpected is ignored.
/// </summary>
public sealed record DictationMessage(DictationMessageKind Kind, DictationState State, string Text, double[] Levels, DictationStats? Stats = null)
{
    /// <summary>The raw mic spectrum for level messages (the pill's 16 bands); <see cref="Levels"/> is folded to 4 for the compact bars.</summary>
    public double[] Bands { get; init; } = Array.Empty<double>();
    /// <summary>The request a reply answers.</summary>
    public long Id { get; init; }
    /// <summary>Set on a failed reply; null on success.</summary>
    public string? Error { get; init; }
    /// <summary>The event's name, such as <c>model-download-progress</c>.</summary>
    public string Name { get; init; } = "";
    /// <summary>A reply's value or an event's payload, detached from the parsed line.</summary>
    public JsonElement Payload { get; init; }
    public const int Bars = 4;
    public static string NewPipeName() => "kora-island-" + Guid.NewGuid().ToString("N");

    public static DictationMessage? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var kind) || kind.ValueKind != JsonValueKind.String) return null;
            root.TryGetProperty("v", out var value);
            return kind.GetString() switch
            {
                "hello" => new(DictationMessageKind.Hello, DictationState.Idle,
                    value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "", Array.Empty<double>()),
                "ping" => new(DictationMessageKind.Ping, DictationState.Idle, "", Array.Empty<double>()),
                "state" when value.ValueKind == JsonValueKind.String && MapState(value.GetString()) is { } state
                    => new(DictationMessageKind.State, state, "", Array.Empty<double>()),
                "text" when value.ValueKind == JsonValueKind.String
                    => new(DictationMessageKind.Text, DictationState.Idle, value.GetString() ?? "", Array.Empty<double>()),
                "live" when value.ValueKind == JsonValueKind.String
                    => new(DictationMessageKind.Live, DictationState.Listening, value.GetString() ?? "", Array.Empty<double>()),
                "stats" when value.ValueKind == JsonValueKind.Object
                    => new(DictationMessageKind.Stats, DictationState.Idle, "", Array.Empty<double>(), new(
                        Number(value, "words"), TimeSpan.FromMilliseconds(Number(value, "saved_ms")), Number(value, "dictations"),
                        Number(value, "words_today"), TimeSpan.FromMilliseconds(Number(value, "saved_today_ms")), Number(value, "dictations_today"))),
                "level" when value.ValueKind == JsonValueKind.Array
                    => new(DictationMessageKind.Level, DictationState.Listening, "", Fold(value)) { Bands = Raw(value) },
                "reply" => Reply(root),
                "event" when root.TryGetProperty("n", out var name) && name.ValueKind == JsonValueKind.String
                    => new(DictationMessageKind.Event, DictationState.Idle, "", Array.Empty<double>())
                    { Name = name.GetString() ?? "", Payload = Detach(value) },
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private static DictationMessage? Reply(JsonElement root)
    {
        if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out long number)) return null;
        var reply = new DictationMessage(DictationMessageKind.Reply, DictationState.Idle, "", Array.Empty<double>()) { Id = number };
        if (root.TryGetProperty("err", out var error)) return reply with { Error = error.ValueKind == JsonValueKind.String ? error.GetString() ?? "" : error.GetRawText() };
        return root.TryGetProperty("ok", out var ok) ? reply with { Payload = ok.Clone() } : null;
    }

    /// <summary>A missing value reads as JSON null; anything else outlives the document it came from.</summary>
    private static JsonElement Detach(JsonElement value) =>
        value.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("null").RootElement.Clone() : value.Clone();

    private static long Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var v) ? Math.Max(0, v) : 0;

    /// <summary>The newest words fit the pill; older ones scroll off the front.</summary>
    public static string Tail(string text, int max) => text.Length <= max ? text : "…" + text[^max..];

    private static DictationState? MapState(string? state) => state switch
    {
        "recording" or "streaming" => DictationState.Listening,
        "transcribing" => DictationState.Transcribing,
        "processing" => DictationState.Transcribing,
        "idle" => DictationState.Idle,
        "error" or "paste-error" => DictationState.Error,
        _ => null
    };

    private static double[] Raw(JsonElement array) => array.EnumerateArray().Take(64)
        .Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : 0)
        .ToArray();

    /// <summary>The engine sends a small spectrum; the pill shows the loudest value in each quarter.</summary>
    private static double[] Fold(JsonElement array)
    {
        var values = Raw(array);
        var bars = new double[Bars];
        if (values.Length == 0) return bars;
        for (int i = 0; i < values.Length; i++)
        {
            int bar = i * Bars / values.Length;
            bars[bar] = Math.Max(bars[bar], values[i]);
        }
        return bars;
    }
}
