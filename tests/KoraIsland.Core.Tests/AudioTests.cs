using System;
using System.Collections.Generic;
using System.Linq;
using KoraIsland.Core;

static class AudioTests
{
    public static void Register(Action<string, Action> test)
    {
        void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
        void True(bool value) { if (!value) throw new Exception("Expected true"); }
        AudioSessionReading S(string path, float volume, bool muted = false, float peak = 0, bool system = false, string device = "spk") =>
            new(path + volume, path, System.IO.Path.GetFileNameWithoutExtension(path), volume, muted, peak, system, device, peak > 0);
        test("sessions group by executable and mixed level uses the highest", () =>
        {
            var apps = AudioMixer.Group(new[] { S(@"C:\chrome.exe", .2f), S(@"c:\CHROME.EXE", .8f), S(@"C:\spotify.exe", 1) }, "spk");
            Equal(2, apps.Count); var chrome = apps.Single(a => a.Name.Equals("chrome", StringComparison.OrdinalIgnoreCase));
            Equal(2, chrome.Sessions.Count); Equal(.8f, chrome.Volume); True(chrome.Mixed);
            True(!AudioMixer.Group(new[] { S(@"C:\a.exe", .5f), S(@"C:\a.exe", .503f) }, "spk").Single().Mixed);
        });
        test("mute aggregation, active ordering, system sounds, and other endpoint", () =>
        {
            var apps = AudioMixer.Group(new[] { S(@"C:\zoom.exe", 1), S("", 1, system: true), S(@"C:\b.exe", 1, peak: .4f), S(@"C:\a.exe", 1, device: "hdmi") }, "spk");
            Equal("b", apps[0].Name); True(apps[^1].IsSystem); Equal("hdmi", apps.Single(a => a.Name == "a").OtherDevice);
            True(!AudioMixer.Group(new[] { S(@"C:\a.exe", 1, true), S(@"C:\a.exe", 1) }, "spk").Single().Muted);
            True(AudioMixer.Group(new[] { S(@"C:\a.exe", 1, true), S(@"C:\a.exe", 1, true) }, "spk").Single().Muted);
        });
        test("next output cycles present favorites and falls back to all devices", () =>
        {
            var present = new[] { new AudioEndpoint("a", "Speakers"), new AudioEndpoint("b", "Headset"), new AudioEndpoint("c", "HDMI") };
            Equal("c", AudioDevices.Next(new[] { "a", "c" }, present, "a")!.Id);
            Equal("a", AudioDevices.Next(new[] { "a", "c" }, present, "c")!.Id);
            Equal("a", AudioDevices.Next(new[] { "x", "a", "c" }, present, "b")!.Id);
            Equal("b", AudioDevices.Next(Array.Empty<string>(), present, "a")!.Id);
            True(AudioDevices.Next(new[] { "a" }, present, "a") is null);
            True(AudioDevices.Next(Array.Empty<string>(), Array.Empty<AudioEndpoint>(), null) is null);
        });
    }
}
