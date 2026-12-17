using System;
using System.Collections.Generic;
using System.Linq;
using KoraIsland.Core;

static class AccessoryTests
{
    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
        void True(bool value) { if (!value) throw new Exception("Expected true"); }
        var now = new DateTimeOffset(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);
        AccessoryReading R(string id, int? percent, bool connected = true, string node = "n1", DateTimeOffset? at = null) =>
            new(id, node, "Headphones", AccessoryKind.Headphones, percent, null, connected, at ?? now);
        test("device nodes merge by container and ignore invalid battery values", () =>
        {
            var board = new AccessoryBoard(); board.Apply(R("c1", null, node: "a2dp")); board.Apply(R("c1", 70, node: "hfp"));
            Equal(70, board.Devices.Single().Percent); board.Apply(R("c2", 101)); True(board.Devices.Single(d => d.Id == "c2").Percent is null);
        });
        test("disconnected accessories keep their last value", () =>
        {
            var board = new AccessoryBoard(); board.Apply(R("c1", 40)); board.Apply(R("c1", null, false, at: now.AddMinutes(12)));
            var device = board.Devices.Single(); Equal(40, device.Percent); True(!device.Connected); Equal(now, device.ReadAtUtc);
        });
        test("low battery reminders latch until charging or recovery", () =>
        {
            var alerts = new AccessoryAlerts(); True(alerts.ShouldAlert("c1", 14, true, null, 15));
            True(!alerts.ShouldAlert("c1", 13, true, null, 15)); True(!alerts.ShouldAlert("c1", 19, true, null, 15));
            True(!alerts.ShouldAlert("c1", 14, true, null, 15)); True(!alerts.ShouldAlert("c1", 21, true, null, 15));
            True(alerts.ShouldAlert("c1", 15, true, null, 15)); True(!alerts.ShouldAlert("c1", 10, true, true, 15));
            True(alerts.ShouldAlert("c1", 10, true, false, 15)); True(!alerts.ShouldAlert("c1", 9, true, false, 15));
            True(!new AccessoryAlerts(alerts.Latched).ShouldAlert("c1", 9, true, null, 15));
            True(!alerts.ShouldAlert("c1", 9, true, true, 15));
            True(new AccessoryAlerts(alerts.Latched).ShouldAlert("c1", 9, true, false, 15));
        });
    }
}
