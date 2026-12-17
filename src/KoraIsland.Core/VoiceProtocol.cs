using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoraIsland.Core;

/// <summary>
/// Kora → Kora Voice requests. One JSON object per line on the command pipe:
/// <c>{"id":7,"m":"download_model","p":{"model_id":"…"}}</c>. Methods and parameters use the engine's
/// own snake_case names; the engine answers on the event pipe with a <see cref="DictationMessageKind.Reply"/>.
/// </summary>
public static class VoiceProtocol
{
    /// <summary>The engine reads requests from a second pipe beside the one it writes to.</summary>
    public static string CommandPipe(string eventPipe) => eventPipe + "-cmd";

    public static string Request(long id, string method, object? parameters) =>
        JsonSerializer.Serialize(new Envelope(id, method, parameters ?? new { }), VoiceJson.Options);

    private sealed record Envelope(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("m")] string Method,
        [property: JsonPropertyName("p")] object Parameters);
}
