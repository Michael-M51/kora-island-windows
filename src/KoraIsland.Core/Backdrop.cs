using System;
namespace KoraIsland.Core;

/// <summary>
/// Pixel helpers for the Liquid Glass backdrop: the screen area behind the island plus a margin, which can reach past the
/// screen's edge (the island hugs the top). Off-screen parts repeat the edge instead of going black, so the rim never
/// refracts a dark band in.
/// </summary>
public static class Backdrop
{
    /// <summary>The part of <paramref name="area"/> on <paramref name="screen"/>; its width is 0 or less when none is.</summary>
    public static PixelRect Visible(PixelRect area, PixelRect screen) => new(
        Math.Max(area.Left, screen.Left), Math.Max(area.Top, screen.Top),
        Math.Min(area.Right, screen.Right), Math.Min(area.Bottom, screen.Bottom));

    /// <summary>Copies the outermost pixels of <paramref name="valid"/> (local coordinates) outward to fill a BGRA image.</summary>
    public static void ExtendEdges(byte[] bgra, int width, int height, PixelRect valid)
    {
        if (valid.Width <= 0 || valid.Height <= 0) return;
        int stride = width * 4;
        for (int y = valid.Top; y < valid.Bottom; y++)
        {
            int row = y * stride;
            for (int x = 0; x < valid.Left; x++) Buffer.BlockCopy(bgra, row + valid.Left * 4, bgra, row + x * 4, 4);
            for (int x = valid.Right; x < width; x++) Buffer.BlockCopy(bgra, row + (valid.Right - 1) * 4, bgra, row + x * 4, 4);
        }
        for (int y = 0; y < valid.Top; y++) Buffer.BlockCopy(bgra, valid.Top * stride, bgra, y * stride, stride);
        for (int y = valid.Bottom; y < height; y++) Buffer.BlockCopy(bgra, (valid.Bottom - 1) * stride, bgra, y * stride, stride);
    }
}
