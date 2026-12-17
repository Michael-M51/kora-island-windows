using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KoraIsland.Core;

/// <summary>Reads and writes the engine's JSON: snake_case names, unknown fields ignored.</summary>
public static class VoiceJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Null when the element does not have the expected shape.</summary>
    public static T? Read<T>(JsonElement element) where T : class
    {
        try { return element.Deserialize<T>(Options); }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}

public sealed record VoiceBinding
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string DefaultBinding { get; init; } = "";
    public string CurrentBinding { get; init; } = "";
}

public sealed record WordReplacement(string From, string To);

/// <summary>The engine's settings store, limited to what Kora's voice pages show.</summary>
public sealed record VoiceSettings
{
    public Dictionary<string, VoiceBinding> Bindings { get; init; } = new();
    public bool PushToTalk { get; init; }
    public bool SmartMouseButton { get; init; }
    public long SmartMouseButtonHoldMs { get; init; }
    public bool AudioFeedback { get; init; }
    public double AudioFeedbackVolume { get; init; }
    public string SoundTheme { get; init; } = "";
    public string SelectedModel { get; init; } = "";
    public bool AlwaysOnMicrophone { get; init; }
    public string? SelectedMicrophone { get; init; }
    public int? SelectedChannel { get; init; }
    public double MicrophoneGainDb { get; init; }
    public string? ClamshellMicrophone { get; init; }
    public string? SelectedOutputDevice { get; init; }
    public bool TranslateToEnglish { get; init; }
    public string SelectedLanguage { get; init; } = "";
    public bool DebugMode { get; init; }
    public string LogLevel { get; init; } = "";
    public List<string> CustomWords { get; init; } = new();
    public string? DictationProfile { get; init; }
    public string TranscriptionPrompt { get; init; } = "";
    public List<WordReplacement> WordReplacements { get; init; } = new();
    public string ModelUnloadTimeout { get; init; } = "";
    public double WordCorrectionThreshold { get; init; }
    public long HistoryLimit { get; init; }
    public string RecordingRetentionPeriod { get; init; } = "";
    public string PasteMethod { get; init; } = "";
    public string ClipboardHandling { get; init; } = "";
    public bool AutoSubmit { get; init; }
    public string AutoSubmitKey { get; init; } = "";
    public bool MuteWhileRecording { get; init; }
    public bool AppendTrailingSpace { get; init; }
    public bool ExperimentalEnabled { get; init; }
    public bool LazyStreamClose { get; init; }
    public string KeyboardImplementation { get; init; } = "";
    public long PasteDelayMs { get; init; }
    public long PasteDelayAfterMs { get; init; }
    public bool ReliablePaste { get; init; }
    public string? ExternalScriptPath { get; init; }
    public bool ExternalScriptUsesStdin { get; init; }
    public bool FillerWordRemovalEnabled { get; init; }
    public string TranscribeAccelerator { get; init; } = "";
    public string OrtAccelerator { get; init; } = "";
    public int TranscribeGpuDevice { get; init; }
    public long ExtraRecordingBufferMs { get; init; }
    public long PreRollMs { get; init; }
    public bool VadEnabled { get; init; }
}

public sealed record VoiceModel
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public double SizeMb { get; init; }
    public bool IsDownloaded { get; init; }
    public bool IsDownloading { get; init; }
    public long PartialSize { get; init; }
    public string EngineType { get; init; } = "";
    public double AccuracyScore { get; init; }
    public double SpeedScore { get; init; }
    public bool SupportsTranslation { get; init; }
    public bool IsRecommended { get; init; }
    public List<string> SupportedLanguages { get; init; } = new();
    public bool SupportsLanguageSelection { get; init; }
    public bool IsCustom { get; init; }
    public bool SupportsStreaming { get; init; }
    public bool SupportsLanguageDetection { get; init; }
}

public sealed record VoiceHistoryEntry
{
    public long Id { get; init; }
    public string FileName { get; init; } = "";
    /// <summary>Unix seconds.</summary>
    public long Timestamp { get; init; }
    public bool Saved { get; init; }
    public string Title { get; init; } = "";
    public string TranscriptionText { get; init; } = "";
    public string? PostProcessedText { get; init; }
    /// <summary>The edited text when there is one, as pasted; otherwise the raw transcript.</summary>
    public string Text => string.IsNullOrWhiteSpace(PostProcessedText) ? TranscriptionText : PostProcessedText;
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeSeconds(Timestamp);
}

public sealed record VoiceHistoryPage
{
    public List<VoiceHistoryEntry> Entries { get; init; } = new();
    public bool HasMore { get; init; }
}

/// <summary><c>history-update-payload</c>: added and updated carry the entry, deleted and toggled the id.</summary>
public sealed record VoiceHistoryUpdate
{
    public string Action { get; init; } = "";
    public VoiceHistoryEntry? Entry { get; init; }
    public long? Id { get; init; }
    public bool? Saved { get; init; }
}

public sealed record AudioDevice
{
    public string Index { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsDefault { get; init; }
}

public sealed record GpuDevice
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public long TotalVramMb { get; init; }
}

public sealed record VoiceAccelerators
{
    public List<string> Transcribe { get; init; } = new();
    public List<string> Ort { get; init; } = new();
    public List<GpuDevice> GpuDevices { get; init; } = new();
}

public sealed record DownloadProgress
{
    public string ModelId { get; init; } = "";
    public long Downloaded { get; init; }
    public long Total { get; init; }
    public double Percentage { get; init; }
}

/// <summary>One key change while the engine records a shortcut.</summary>
public sealed record KeyCaptureEvent
{
    public List<string> Modifiers { get; init; } = new();
    public string? Key { get; init; }
    public bool IsKeyDown { get; init; }
    public string HotkeyString { get; init; } = "";
}

public sealed record BindingResponse
{
    public bool Success { get; init; }
    public VoiceBinding? Binding { get; init; }
    public string? Error { get; init; }
}

public sealed record ModelLoadStatus
{
    public bool IsLoaded { get; init; }
    public string? CurrentModel { get; init; }
}

public sealed record MeetingResult
{
    public string Transcript { get; init; } = "";
    public long? HistoryId { get; init; }
}

public sealed record SystemAudioSupport
{
    public bool Supported { get; init; }
    public string? DeviceName { get; init; }
    public string Detail { get; init; } = "";
}

public sealed record MicrophonePermission
{
    public bool Supported { get; init; }
    public string OverallAccess { get; init; } = "";
}

/// <summary>Turns engine binding strings (<c>ctrl+alt_right+space</c>) into the labels Kora shows.</summary>
public static class VoiceBindingText
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = "Ctrl", ["alt"] = "Alt", ["shift"] = "Shift", ["super"] = "Win", ["win"] = "Win", ["fn"] = "Fn",
        ["space"] = "Space", ["escape"] = "Esc", ["return"] = "Enter", ["enter"] = "Enter", ["delete"] = "Backspace",
        ["forwarddelete"] = "Delete", ["pageup"] = "Page Up", ["pagedown"] = "Page Down", ["capslock"] = "Caps Lock",
        ["mouseleft"] = "Left Click", ["mouseright"] = "Right Click", ["mousemiddle"] = "Middle Click",
        ["mousex1"] = "Mouse X1", ["mousex2"] = "Mouse X2", ["leftarrow"] = "Left", ["rightarrow"] = "Right",
        ["uparrow"] = "Up", ["downarrow"] = "Down",
    };

    /// <summary>A system-shortcut chord in the engine's format: <c>ctrl+alt+shift+super+key</c>.</summary>
    public static string Compose(bool ctrl, bool alt, bool shift, bool win, string key)
    {
        var parts = new List<string>(5);
        if (ctrl) parts.Add("ctrl");
        if (alt) parts.Add("alt");
        if (shift) parts.Add("shift");
        if (win) parts.Add("super");
        parts.Add(key);
        return string.Join("+", parts);
    }

    public static string Display(string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding)) return "Not set";
        return string.Join("+", binding.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Part));
    }

    private static string Part(string token)
    {
        // Side-specific modifiers: alt_right → Right Alt.
        foreach (var side in new[] { "_left", "_right" })
            if (token.EndsWith(side, StringComparison.OrdinalIgnoreCase))
                return (side == "_left" ? "Left " : "Right ") + Part(token[..^side.Length]);
        if (Names.TryGetValue(token, out var name)) return name;
        return token.Length <= 1 ? token.ToUpperInvariant() : char.ToUpperInvariant(token[0]) + token[1..];
    }
}
