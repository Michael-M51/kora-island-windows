using System;
namespace KoraIsland.Core;

/// <summary>
/// The sizes behind the island's open and close animation. The island moves inside a window that stays put for the
/// whole animation (a resizing layered window redraws and repositions on every frame), so the window has to hold every
/// size the island passes through, including the spring's overshoot.
/// </summary>
public static class IslandMotion
{
    /// <summary>Corner radius of a tall island; shorter ones are a full pill.</summary>
    public const double MaxRadius = 24;
    /// <summary>The spring ease (BackEase, amplitude 0.22) peaks 2.7% past its target; a little extra keeps rounding off the window's edge.</summary>
    public const double OvershootFraction = 0.035, OvershootPad = 2;

    /// <summary>The corner radius at <paramref name="height"/>: half of it for a bar or notch (a pill), up to <see cref="MaxRadius"/>.</summary>
    public static double Radius(double height) => double.IsFinite(height) ? Math.Clamp(height / 2, 0, MaxRadius) : 0;

    /// <summary>How far past <paramref name="to"/> a growing size swings; nothing when it shrinks.</summary>
    public static double Overshoot(double from, double to) => to > from ? (to - from) * OvershootFraction + OvershootPad : 0;

    /// <summary>The smallest window that holds the island at <paramref name="from"/>, at <paramref name="to"/> and everywhere between, whole pixels.</summary>
    public static (double Width, double Height) Envelope(double fromWidth, double fromHeight, double toWidth, double toHeight) =>
        (Math.Ceiling(Math.Max(fromWidth, toWidth + Overshoot(fromWidth, toWidth))),
         Math.Ceiling(Math.Max(fromHeight, toHeight + Overshoot(fromHeight, toHeight))));

    public static double Lerp(double from, double to, double progress) => from + (to - from) * progress;
}
