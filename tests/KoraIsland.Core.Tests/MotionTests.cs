using System;
using System.Collections.Generic;
using KoraIsland.Core;

static class MotionTests
{
    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
        }
        void True(bool value) { if (!value) throw new Exception("Expected true"); }

        test("island corners are a full pill when short and 24 when tall", () =>
        {
            Equal(3.0, IslandMotion.Radius(6)); Equal(20.0, IslandMotion.Radius(40));
            Equal(24.0, IslandMotion.Radius(124)); Equal(24.0, IslandMotion.Radius(456));
        });
        test("island corner radius survives nonsense heights", () =>
        {
            Equal(0.0, IslandMotion.Radius(double.NaN)); Equal(0.0, IslandMotion.Radius(-8)); Equal(0.0, IslandMotion.Radius(double.PositiveInfinity));
        });
        test("only growing sizes overshoot", () =>
        {
            Equal(0.0, IslandMotion.Overshoot(400, 40)); Equal(0.0, IslandMotion.Overshoot(40, 40));
            True(IslandMotion.Overshoot(40, 400) > 0);
        });
        test("the window envelope covers the spring's real overshoot", () =>
        {
            // BackEase(EaseOut) with amplitude a: 1 - (s^3 - a*s*sin(pi*s)) with s = 1 - t. Find its highest point.
            const double a = 0.22; double peak = 0;
            for (double t = 0; t <= 1; t += 0.0005) { double s = 1 - t; peak = Math.Max(peak, 1 - (s * s * s - a * s * Math.Sin(Math.PI * s)) - 1); }
            foreach (var (from, to) in new[] { (40.0, 456.0), (224.0, 416.0), (6.0, 40.0), (40.0, 560.0) })
                True(IslandMotion.Envelope(from, from, to, to).Width >= to + (to - from) * peak);
        });
        test("the envelope holds the larger of where the island is and where it is going", () =>
        {
            var shrink = IslandMotion.Envelope(416, 456, 224, 40); Equal(416.0, shrink.Width); Equal(456.0, shrink.Height);
            var mixed = IslandMotion.Envelope(224, 456, 416, 40); True(mixed.Width > 416); Equal(456.0, mixed.Height);
        });
        test("the envelope is whole pixels", () =>
        {
            var size = IslandMotion.Envelope(224.3, 40.1, 416.7, 456.2);
            Equal(Math.Ceiling(size.Width), size.Width); Equal(Math.Ceiling(size.Height), size.Height);
        });
        test("island motion interpolates between sizes", () =>
        {
            Equal(40.0, IslandMotion.Lerp(40, 456, 0)); Equal(456.0, IslandMotion.Lerp(40, 456, 1)); Equal(248.0, IslandMotion.Lerp(40, 456, 0.5));
        });
    }
}
