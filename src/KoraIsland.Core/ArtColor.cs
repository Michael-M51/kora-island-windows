using System;

namespace KoraIsland.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>Picks a tint from album artwork, the way Alcove and iOS glow with the cover's color.</summary>
public static class ArtColor
{
    /// <summary>
    /// <paramref name="bgra"/> is a small, already-downscaled image in BGRA order. Colorful pixels are weighted by
    /// their saturation; a mostly gray cover returns null so the user's accent stays in charge.
    /// </summary>
    public static Rgb? Tint(ReadOnlySpan<byte> bgra)
    {
        double r = 0, g = 0, b = 0, weight = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128) continue;
            var (_, s, l) = ToHsl(bgra[i + 2], bgra[i + 1], bgra[i]);
            double w = s * (1 - Math.Abs(2 * l - 1)); // vivid mid-tones count most
            r += bgra[i + 2] * w; g += bgra[i + 1] * w; b += bgra[i] * w; weight += w;
        }
        if (weight < 1e-6) return null;
        var (h, sat, light) = ToHsl(r / weight, g / weight, b / weight);
        if (sat < 0.18) return null;
        // Readable on the dark island: lift dark covers, calm neon ones.
        return FromHsl(h, Math.Clamp(sat, 0.45, 0.85), Math.Clamp(light, 0.6, 0.72));
    }

    /// <summary>
    /// The cover's two main colors for a fade, the bigger one first: hues are pooled in 30° slices and the second
    /// comes from a slice at least 60° away that holds a fair share of the color. A cover with one color gives two
    /// shades of it; a mostly gray cover returns null, like <see cref="Tint"/>.
    /// </summary>
    public static (Rgb First, Rgb Second)? Palette(ReadOnlySpan<byte> bgra)
    {
        const int Slices = 12;
        double[] r = new double[Slices], g = new double[Slices], b = new double[Slices], weight = new double[Slices];
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128) continue;
            var (h, s, l) = ToHsl(bgra[i + 2], bgra[i + 1], bgra[i]);
            double w = s * (1 - Math.Abs(2 * l - 1));
            int slice = (int)(h / 30) % Slices;
            r[slice] += bgra[i + 2] * w; g[slice] += bgra[i + 1] * w; b[slice] += bgra[i] * w; weight[slice] += w;
        }
        int top = Array.IndexOf(weight, Max(weight));
        if (weight[top] < 1e-6 || Readable(top) is not { } first) return null;
        int second = -1;
        for (int i = 0; i < Slices; i++)
        {
            int apart = Math.Min(Math.Abs(i - top), Slices - Math.Abs(i - top));
            if (apart >= 2 && weight[i] >= 0.15 * weight[top] && (second < 0 || weight[i] > weight[second])) second = i;
        }
        return (first, (second >= 0 ? Readable(second) : null) ?? Shade(first));

        Rgb? Readable(int slice)
        {
            var (h, s, l) = ToHsl(r[slice] / weight[slice], g[slice] / weight[slice], b[slice] / weight[slice]);
            return s < 0.18 ? null : FromHsl(h, Math.Clamp(s, 0.45, 0.85), Math.Clamp(l, 0.6, 0.72));
        }
    }

    private static double Max(double[] values) { double max = values[0]; foreach (var v in values) max = Math.Max(max, v); return max; }

    /// <summary>A deeper neighbor of <paramref name="color"/>, for covers with a single color.</summary>
    private static Rgb Shade(Rgb color)
    {
        var (h, s, l) = ToHsl(color.R, color.G, color.B);
        return FromHsl((h + 20) % 360, s, Math.Max(0.4, l - 0.14));
    }

    private static (double H, double S, double L) ToHsl(double r, double g, double b)
    {
        r /= 255; g /= 255; b /= 255;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = d / (1 - Math.Abs(2 * l - 1));
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return ((h * 60 + 360) % 360, Math.Min(1, s), l);
    }

    private static Rgb FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        byte To(double v) => (byte)Math.Round(Math.Clamp((v + m) * 255, 0, 255));
        return new(To(r), To(g), To(b));
    }
}
