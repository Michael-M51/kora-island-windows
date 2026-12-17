using System;
namespace KoraIsland.Core;
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}
public readonly record struct PixelPoint(int X, int Y);
public static class Placement
{
    /// <summary>Inputs and outputs are physical pixels; only user offsets are converted from DIPs.</summary>
    public static PixelPoint TopCenter(PixelRect workArea, int width, int height, double dpiScale,
        double horizontalDip, double topDip)
    {
        if (!double.IsFinite(dpiScale) || dpiScale <= 0) dpiScale = 1;
        if (!double.IsFinite(horizontalDip)) horizontalDip = 0;
        if (!double.IsFinite(topDip)) topDip = 12;
        int x = workArea.Left + (workArea.Width - width) / 2 + (int)Math.Round(horizontalDip * dpiScale);
        int y = workArea.Top + (int)Math.Round(topDip * dpiScale);
        return new(Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - width)),
            Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height)));
    }
    public static bool CoversMonitor(PixelRect window, PixelRect monitor, int tolerance = 2) =>
        window.Left <= monitor.Left + tolerance && window.Top <= monitor.Top + tolerance
        && window.Right >= monitor.Right - tolerance && window.Bottom >= monitor.Bottom - tolerance;
}
