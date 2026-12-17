using System;
using System.Collections.Generic;
using System.Linq;

namespace KoraIsland.Core;

/// <summary>Global shortcut names and text form ("Ctrl+Alt+K"). Registration lives in the app.</summary>
public static class Shortcuts
{
    /// <summary>Actions that can have a shortcut, in the order Settings lists them, with their labels.</summary>
    public static readonly IReadOnlyList<(string Action, string Label)> Catalog = new[]
    {
        ("OpenIsland", "Open the island"),
        ("MinimizeIsland", "Minimize to the notch / restore"),
        ("PlayPause", "Play / pause"),
        ("NextTrack", "Next track"),
        ("PreviousTrack", "Previous track"),
        ("MuteMic", "Mute / unmute microphone"),
        ("Dictation", "Start / stop dictation"),
        ("Clipboard", "Clipboard history"),
        ("TranslateSelection", "Translate the selected text"),
        ("OpenTimers", "Open timers"),
        ("StartTimer", "Start a timer"),
        ("OpenDrop", "Open Drop"),
        ("OpenSound", "Open sound controls"),
        ("NextOutput", "Next favorite sound output"),
        ("BrightnessUp", "Increase brightness"),
        ("BrightnessDown", "Decrease brightness"),
    };
    public static readonly HashSet<string> Actions = new(Catalog.Select(x => x.Action), StringComparer.Ordinal);

    public static string Format(bool ctrl, bool alt, bool shift, bool win, string key) =>
        string.Join("+", new[] { ctrl ? "Ctrl" : null, alt ? "Alt" : null, shift ? "Shift" : null, win ? "Win" : null, key }.Where(x => x is not null));

    /// <summary>Same keys regardless of modifier order or case, so "alt+ctrl+k" equals "Ctrl+Alt+K".</summary>
    public static string Canonical(string shortcut) =>
        string.Join("+", shortcut.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.ToUpperInvariant() switch { "CONTROL" => "CTRL", var y => y })
            .OrderBy(x => x switch { "CTRL" => 0, "ALT" => 1, "SHIFT" => 2, "WIN" => 3, _ => 4 }).ThenBy(x => x, StringComparer.Ordinal));

    /// <summary>One message per shortcut assigned to more than one action.</summary>
    public static IReadOnlyList<string> Conflicts(IReadOnlyDictionary<string, string> byAction) =>
        byAction.Where(x => !string.IsNullOrWhiteSpace(x.Value)).GroupBy(x => Canonical(x.Value))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.First().Value} is used by {string.Join(" and ", g.Select(x => x.Key))}.").ToList();
}
