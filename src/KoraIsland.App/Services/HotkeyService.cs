using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Registers Kora's global shortcuts on the island window and maps WM_HOTKEY ids back to actions.</summary>
internal sealed class HotkeyService(IntPtr hwnd) : IDisposable
{
    public const string ToggleIsland = "ToggleIsland";
    private const int BaseId = 0x4B49;
    private readonly Dictionary<int, string> _actions = new();

    public string? ActionFor(int id) => _actions.GetValueOrDefault(id);

    /// <summary>Every shortcut in the settings, show/hide first, as (action, label, keys).</summary>
    public static IReadOnlyList<(string Action, string Label, string Keys)> From(AppSettings settings) =>
        new[] { (ToggleIsland, "Show / hide the island", settings.ToggleShortcut) }
            .Concat(Shortcuts.Catalog.Select(x => (x.Action, x.Label, settings.Hotkeys.GetValueOrDefault(x.Action, ""))))
            .ToList();

    /// <summary>Replaces the registered set. Returns the problems; empty means every shortcut is active.</summary>
    public IReadOnlyList<string> RegisterAll(IReadOnlyList<(string Action, string Label, string Keys)> items)
    {
        UnregisterAll();
        var problems = new List<string>();
        int id = BaseId;
        foreach (var (action, label, keys) in items.Where(x => !string.IsNullOrWhiteSpace(x.Keys)))
        {
            if (!TryParse(keys, out var modifiers, out var key)) { problems.Add($"{label}: use Ctrl or Alt plus a key, such as Ctrl+Alt+K."); continue; }
            // 0x4000 = MOD_NOREPEAT: holding the keys fires once.
            if (Native.RegisterHotKey(hwnd, id, modifiers | 0x4000, key)) _actions[id++] = action;
            else problems.Add($"{label}: {keys} is already taken by another app.");
        }
        return problems;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) Native.UnregisterHotKey(hwnd, id);
        _actions.Clear();
    }

    public static bool TryParse(string text, out uint modifiers, out uint key)
    {
        modifiers = key = 0;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        foreach (var p in parts.Take(parts.Length - 1))
        {
            uint flag = p.ToUpperInvariant() switch { "ALT" => 1, "CTRL" or "CONTROL" => 2, "SHIFT" => 4, "WIN" => 8, _ => 0 };
            if (flag == 0 || (modifiers & flag) != 0) return false;
            modifiers |= flag;
        }
        if ((modifiers & 3) == 0) return false;
        try
        {
            var value = new KeyConverter().ConvertFromString(parts[^1]);
            if (value is not Key k || k is Key.None or Key.System) return false;
            key = (uint)KeyInterop.VirtualKeyFromKey(k);
            return key != 0;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or FormatException) { return false; }
    }

    public void Dispose() => UnregisterAll();
}
