using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace KoraIsland.App.Services;

/// <summary>
/// Reads the text selected in the focused app through Windows UI Automation, which browsers, Office and most
/// modern apps support. It leaves the clipboard alone; apps without it fall back to a copy (see the controller).
/// </summary>
internal static class SelectionReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// What the focused app said: its selection, that nothing is selected (<see cref="Shared"/> with no text), or
    /// nothing at all (not <see cref="Shared"/>) when it doesn't support this or takes too long to answer.
    /// </summary>
    public sealed record Selection(bool Shared, string? Text);

    public static async Task<Selection> ReadAsync(int maxLength)
    {
        // Another app can hang a UI Automation call; it runs off the UI thread and is abandoned after the timeout.
        var read = Task.Run(() => Read(maxLength));
        return await Task.WhenAny(read, Task.Delay(Timeout)) == read ? read.Result : new Selection(false, null);
    }

    private static Selection Read(int maxLength)
    {
        try
        {
            if (AutomationElement.FocusedElement is not { } focused) return new(false, null);
            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern text) return new(false, null);
            if (text.SupportedTextSelection == SupportedTextSelection.None) return new(false, null);
            var selected = string.Concat(text.GetSelection().Select(range => range.GetText(maxLength + 1)));
            return new(true, string.IsNullOrWhiteSpace(selected) ? null : selected);
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {
            return new(false, null);
        }
    }
}
