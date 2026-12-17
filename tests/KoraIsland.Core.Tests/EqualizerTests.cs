using System;
using System.Linq;
using KoraIsland.Core;

static class EqualizerTests
{
    private const int Rate = 48_000;

    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual) { if (!Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
        void True(bool value, string why = "Expected true") { if (!value) throw new Exception(why); }

        test("equalizer is silent with no sound", () =>
        {
            var eq = Settle(Tones());
            True(eq.Bands.All(b => b == 0), "Silence should draw nothing");
        });
        test("equalizer puts a 1 kHz tone in the band that holds 1 kHz", () =>
        {
            var eq = Settle(Tones((1000, 0.3)));
            int loudest = Array.IndexOf(eq.Bands, eq.Bands.Max());
            True(eq.BandLow(loudest) <= 1000 && eq.BandHigh(loudest) >= 1000, $"Band {loudest} spans {eq.BandLow(loudest):0}–{eq.BandHigh(loudest):0} Hz");
        });
        test("equalizer shows low and high tones at opposite ends", () =>
        {
            var low = Settle(Tones((80, 0.3))); var high = Settle(Tones((8000, 0.3)));
            True(Array.IndexOf(low.Bands, low.Bands.Max()) < SpectrumAnalyzer.DefaultBands / 3);
            True(Array.IndexOf(high.Bands, high.Bands.Max()) > SpectrumAnalyzer.DefaultBands * 2 / 3);
        });
        test("quiet playback reacts less than loud playback but still reacts", () =>
        {
            var quiet = Settle(Tones((440, 0.02), (2500, 0.01))).Bands.Max();
            var loud = Settle(Tones((440, 0.6), (2500, 0.3))).Bands.Max();
            True(quiet < loud - 0.1, $"Quiet {quiet:0.00} should sit clearly below loud {loud:0.00}");
            True(quiet > 0.3, $"Quiet {quiet:0.00} should still move the bars");
        });
        test("loud playback is not pinned at the top", () =>
        {
            var eq = Settle(Tones((120, 1.0), (1000, 1.0), (6000, 1.0)));
            True(eq.Bands.Max() < 0.98, $"Peak {eq.Bands.Max():0.00} should stay under the top");
            True(eq.Bands.Count(b => b > 0.9) <= 6, "Most bands should not be maxed out");
        });
        test("loud playback keeps its shape: a softer tone stays visibly lower", () =>
        {
            var eq = Settle(Tones((500, 0.8), (4000, 0.08)));
            double main = eq.Bands.Max(), soft = eq.Bands[eq.BandOf(4000)];
            True(soft > 0.05 && soft < main - 0.15, $"Softer tone {soft:0.00} vs main {main:0.00}");
        });
        test("equalizer falls back to rest when the sound stops", () =>
        {
            var eq = Settle(Tones((1000, 0.4)));
            for (int i = 0; i < 60; i++) eq.Decay();
            True(eq.Bands.Max() < 0.02);
        });
        test("equalizer ignores non-finite samples", () =>
        {
            var samples = Tones((1000, 0.3)); samples[10] = float.NaN; samples[20] = float.PositiveInfinity;
            True(Settle(samples).Bands.All(double.IsFinite));
        });
        test("equalizer settings default off and following the theme", () =>
        {
            var s = new AppSettings().Normalize();
            True(!s.Equalizer); Equal("Theme", s.EqualizerColors);
        });
        test("equalizer settings clean colors and modes", () =>
        {
            var s = new AppSettings { EqualizerColors = "Custom", EqualizerStart = " #ff5577 ", EqualizerEnd = "nope" }.Normalize();
            Equal("Custom", s.EqualizerColors); Equal("#FF5577", s.EqualizerStart); Equal(new AppSettings().EqualizerEnd, s.EqualizerEnd);
            Equal("Theme", new AppSettings { EqualizerColors = "Plaid" }.Normalize().EqualizerColors);
            Equal("Art", new AppSettings { EqualizerColors = "Art" }.Normalize().EqualizerColors);
        });
        test("equalizer bar length defaults to 7 and stays between 4 and 16", () =>
        {
            Equal(7, new AppSettings().Normalize().EqualizerLength);
            Equal(16, new AppSettings { EqualizerLength = 40 }.Normalize().EqualizerLength);
            Equal(4, new AppSettings { EqualizerLength = 1 }.Normalize().EqualizerLength);
        });
        test("album palette takes a cover's two main colors, the larger first", () =>
        {
            var pair = ArtColor.Palette(Cover((220, 40, 40, 70), (40, 70, 220, 30)))!.Value;
            True(Hue(pair.First) is < 20 or > 340, $"First {pair.First.Hex} should be red");
            True(Hue(pair.Second) is > 200 and < 260, $"Second {pair.Second.Hex} should be blue");
        });
        test("album palette of a one-color cover is two shades of that color", () =>
        {
            var pair = ArtColor.Palette(Cover((40, 200, 90, 100)))!.Value;
            True(Math.Abs(Hue(pair.First) - Hue(pair.Second)) < 40, $"{pair.First.Hex} and {pair.Second.Hex} should share a hue");
            True(pair.First != pair.Second, "The two shades should differ");
        });
        test("album palette leaves a gray cover to the theme", () => True(ArtColor.Palette(Cover((128, 128, 128, 100))) is null));
    }

    /// <summary>A BGRA cover made of colored areas, each (r, g, b, percent of the pixels).</summary>
    private static byte[] Cover(params (byte R, byte G, byte B, int Percent)[] areas) =>
        areas.SelectMany(a => Enumerable.Repeat(new[] { a.B, a.G, a.R, (byte)255 }, a.Percent * 4)).SelectMany(p => p).ToArray();

    private static double Hue(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        if (d < 1e-9) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60 + 360) % 360;
    }

    private static float[] Tones(params (double Hz, double Amplitude)[] tones) =>
        Enumerable.Range(0, SpectrumAnalyzer.WindowSize)
            .Select(i => (float)tones.Sum(t => t.Amplitude * Math.Sin(2 * Math.PI * t.Hz * i / Rate))).ToArray();

    /// <summary>Feeds the same window long enough (5 s at 30 frames a second) for the gain and smoothing to settle.</summary>
    private static SpectrumAnalyzer Settle(float[] window)
    {
        var eq = new SpectrumAnalyzer(Rate);
        for (int i = 0; i < 150; i++) eq.Update(window);
        return eq;
    }
}
