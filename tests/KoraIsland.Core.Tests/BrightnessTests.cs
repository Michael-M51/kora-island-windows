using System;
using System.Collections.Generic;
using KoraIsland.Core;

static class BrightnessTests
{
    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
        void True(bool value) { if (!value) throw new Exception("Expected true"); }
        test("DDC ranges map to percent and clamp writes", () =>
        {
            var range = BrightnessRange.Ddc(255)!; Equal(50, range.ToPercent(128)); Equal(128u, range.FromPercent(50));
            Equal(0u, range.FromPercent(-5)); Equal(255u, range.FromPercent(150)); True(BrightnessRange.Ddc(0) is null);
        });
        test("WMI levels snap to supported values", () =>
        {
            var range = BrightnessRange.Wmi(new byte[] { 0, 10, 25, 50, 75, 100 });
            Equal(50u, range.FromPercent(55)); Equal(75u, range.FromPercent(70)); Equal(0u, range.FromPercent(2));
        });
        test("display ids map topology paths to WMI names", () =>
        {
            Equal(@"DISPLAY\BOE0812\4&1A2B3C&0&UID8388688", DisplayIds.ToInstance(@"\\?\DISPLAY#BOE0812#4&1a2b3c&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}"));
            True(DisplayIds.SameMonitor(@"\\?\DISPLAY#BOE0812#4&1a2b3c&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DISPLAY\BOE0812\4&1A2B3C&0&UID8388688_0"));
        });
    }
}
