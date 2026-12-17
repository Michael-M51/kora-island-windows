using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KoraIsland.Core;

/// <summary>Drop names, pairing, offers, inbox and LocalSend protocol state.</summary>
static class DropTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static readonly DateTimeOffset Origin = new(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
    private static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
    private static void True(bool value) { if (!value) throw new Exception("Expected true"); }

    public static void Register(Action<string, Action> test)
    {
        test("drop names remove directory parts and forbidden characters", () =>
        {
            Equal("evil.exe", DropNames.Safe("../../Windows/evil.exe"));
            Equal("a.txt", DropNames.Safe(@"C:\Users\x\a.txt"));
            Equal("b.txt", DropNames.Safe(@"\\server\share\b.txt"));
            Equal("a_b_.txt", DropNames.Safe("a<b>.txt"));
            Equal("stream.txt_secret", DropNames.Safe("stream.txt:secret"));
            Equal("tab_name.txt", DropNames.Safe("tab\tname.txt"));
        });
        test("drop names avoid Windows devices and empty names", () =>
        {
            Equal("_con.txt", DropNames.Safe("con.txt")); Equal("_CON", DropNames.Safe("CON")); Equal("_LPT1.log", DropNames.Safe("LPT1.log"));
            Equal("console.txt", DropNames.Safe("console.txt")); Equal("report.pdf", DropNames.Safe("report.pdf. . "));
            Equal("file", DropNames.Safe("")); Equal("file", DropNames.Safe(null)); Equal("file", DropNames.Safe("...")); Equal("file", DropNames.Safe("photos/"));
        });
        test("drop names shorten safely and number duplicates before extension", () =>
        {
            var name = DropNames.Safe(new string('a', 300) + ".jpg"); Equal(DropNames.MaxLength, name.Length); True(name.EndsWith(".jpg", StringComparison.Ordinal));
            var emoji = DropNames.Safe(new string('a', DropNames.MaxLength - 5) + "😀😀😀😀.png"); True(!char.IsHighSurrogate(emoji[^5]));
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "photo.jpg", "photo (2).jpg" };
            Equal("photo (3).jpg", DropNames.Unique("photo.jpg", taken.Contains)); Equal("notes", DropNames.Unique("notes", _ => false)); Equal("README (2)", DropNames.Unique("README", n => n == "README"));
        });
        test("pairing codes are one-use and expire", () =>
        {
            var clock = new Clock(Origin); var pairing = new DropPairing(Array.Empty<DropDevice>(), clock); var code = pairing.NewCode();
            True(pairing.Redeem(code, "iPhone") is not null); True(pairing.Redeem(code, "iPhone") is null);
            code = pairing.NewCode(); clock.Now += DropPairing.CodeLifetime; True(pairing.Redeem(code, "iPhone") is null);
            code = pairing.NewCode(); var newer = pairing.NewCode(); True(pairing.Redeem(code, "x") is null); True(pairing.Redeem(newer, "x") is not null);
        });
        test("paired devices keep only a token hash and expire or can be forgotten", () =>
        {
            var clock = new Clock(Origin); var pairing = new DropPairing(Array.Empty<DropDevice>(), clock);
            var first = pairing.Redeem(pairing.NewCode(), "Pixel")!.Value; Equal(first.Device.Id, pairing.Verify(first.Token)!.Id);
            True(!first.Device.TokenHash.Contains(first.Token, StringComparison.Ordinal)); True(pairing.Verify(first.Token + "x") is null); True(pairing.Verify(null) is null);
            True(pairing.Forget(first.Device.Id)); True(pairing.Verify(first.Token) is null);
            var second = pairing.Redeem(pairing.NewCode(), "A")!.Value; clock.Now += DropPairing.IdleExpiry + TimeSpan.FromMinutes(1); True(pairing.Verify(second.Token) is null);
        });
        test("pairing caps devices and detects common phones", () =>
        {
            var clock = new Clock(Origin); var pairing = new DropPairing(Array.Empty<DropDevice>(), clock); var first = pairing.Redeem(pairing.NewCode(), "first")!.Value;
            for (int i = 0; i < DropPairing.MaxDevices; i++) { clock.Now += TimeSpan.FromMinutes(1); pairing.Redeem(pairing.NewCode(), "d" + i); }
            Equal(DropPairing.MaxDevices, pairing.Devices.Count); True(pairing.Verify(first.Token) is null);
            Equal("iPhone", DropPairing.NameFor("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0)"));
            Equal("Android phone", DropPairing.NameFor("Mozilla/5.0 (Linux; Android 15; Pixel) Mobile"));
            Equal("iPad", DropPairing.NameFor("Mozilla/5.0 (iPad; CPU OS 18_0)")); Equal("Browser", DropPairing.NameFor(""));
        });
        test("offers are private to each phone, bounded and expire", () =>
        {
            var clock = new Clock(Origin); var offers = new DropOffers(clock); var file = offers.Offer("phone-a", @"C:\x\a.jpg", "a.jpg", 10, Origin.UtcDateTime);
            offers.OfferText("phone-a", "hello"); Equal(1, offers.Files("phone-a").Count); Equal(0, offers.Files("phone-b").Count);
            Equal(file, offers.Find("phone-a", file.Id)); True(offers.Find("phone-b", file.Id) is null);
            for (int i = 0; i < DropOffers.MaxPerDevice + 5; i++) offers.Offer("phone-a", $@"C:\x\{i}", i.ToString(), 1, Origin.UtcDateTime);
            Equal(DropOffers.MaxPerDevice, offers.Files("phone-a").Count); clock.Now += DropOffers.Lifetime; Equal(0, offers.Files("phone-a").Count); Equal(0, offers.Texts("phone-a").Count);
        });
        test("revoking a path removes matching offers from every phone", () =>
        {
            var offers = new DropOffers(new Clock(Origin)); offers.Offer("a", @"C:\x\a.jpg", "a.jpg", 1, Origin.UtcDateTime); offers.Offer("b", @"c:\X\A.JPG", "a.jpg", 1, Origin.UtcDateTime);
            offers.RevokePath(@"C:\x\a.jpg"); Equal(0, offers.Files("a").Count + offers.Files("b").Count);
        });
        test("inbox is bounded and only recognizes a standalone http link", () =>
        {
            var inbox = new DropInbox(); for (int i = 0; i < DropInbox.Capacity + 3; i++) inbox.Add(DropItem.ForText("t" + i, "Pixel", Origin));
            Equal(DropInbox.Capacity, inbox.Items.Count); Equal("t52", inbox.Items[0].Text);
            Equal("https://example.com/a?b=1", DropItem.ForText(" https://example.com/a?b=1 ", "Pixel", Origin).Link?.ToString());
            True(DropItem.ForText("javascript:alert(1)", "x", Origin).Link is null); True(DropItem.ForText("see https://example.com", "x", Origin).Link is null);
        });
        test("admission refuses excess files and leaves one gigabyte free", () =>
        {
            Equal(DropRefusal.None, DropAdmission.Check(3, 1_000, 2L << 30)); Equal(DropRefusal.NotEnoughSpace, DropAdmission.Check(1, (1L << 30) + 1, 2L << 30));
            Equal(DropRefusal.TooManyFiles, DropAdmission.Check(DropAdmission.MaxFiles + 1, 0, long.MaxValue)); Equal(DropRefusal.Invalid, DropAdmission.Check(1, -1, long.MaxValue));
            Equal(DropRefusal.NotEnoughSpace, DropAdmission.Check(1, long.MaxValue, 2L << 30));
        });
        test("LocalSend JSON uses camel case and ignores unknown fields", () =>
        {
            const string json = """{"info":{"alias":"Pixel","version":"2.1","deviceModel":"Google","deviceType":"mobile","fingerprint":"ab","port":53317,"protocol":"https","download":false,"ignored":1},"files":{"f1":{"id":"f1","fileName":"a.jpg","size":12,"fileType":"image/jpeg","sha256":null,"preview":null,"metadata":{"modified":"2026-10-02T10:00:00Z"}}}}""";
            var request = JsonSerializer.Deserialize<LocalSendPrepareUpload>(json, LocalSendJson.Options)!; Equal("Pixel", request.Info.Alias); Equal(12L, request.Files["f1"].Size);
            True(JsonSerializer.Serialize(new LocalSendPrepareUploadResponse("s", new() { ["f1"] = "t" }), LocalSendJson.Options).Contains("\"sessionId\":\"s\"", StringComparison.Ordinal));
        });
        test("LocalSend validates metadata before prompting", () =>
        {
            var info = new LocalSendInfo("Pixel", "2.1", "Google", "mobile", "ab", 53317, "https", false, null);
            LocalSendFile F(string id, long size = 1, string name = "a.jpg") => new(id, name, size, "image/jpeg", null, null);
            True(LocalSendRules.Problem(new LocalSendPrepareUpload(info, new() { ["f1"] = F("f1") })) is null);
            True(LocalSendRules.Problem(new LocalSendPrepareUpload(info, new())) is not null); True(LocalSendRules.Problem(new LocalSendPrepareUpload(info, new() { ["f1"] = F("other") })) is not null);
            True(LocalSendRules.Problem(new LocalSendPrepareUpload(info, new() { ["f1"] = F("f1", -1) })) is not null); True(LocalSendRules.Problem(new LocalSendPrepareUpload(info with { Alias = "" }, new() { ["f1"] = F("f1") })) is not null);
            True(LocalSendRules.Problem(new LocalSendPrepareUpload(info, new() { ["f1"] = F("f1", name: " ") })) is not null); True(LocalSendRules.Problem(null) is not null);
        });
        test("LocalSend text messages and fingerprint comparison are constrained", () =>
        {
            var info = new LocalSendInfo("Pixel", "2.1", null, "mobile", "ab", null, null, null, null);
            var text = new LocalSendPrepareUpload(info, new() { ["m"] = new("m", "m.txt", 5, "text/plain", null, "hello") }); Equal("hello", LocalSendRules.MessageText(text));
            True(LocalSendRules.MessageText(new LocalSendPrepareUpload(info, new() { ["m"] = new("m", "m.txt", 5, "text/plain", null, null) })) is null);
            var hex = new string('a', 64); True(LocalSendRules.SameFingerprint(hex, hex.ToUpperInvariant())); True(!LocalSendRules.SameFingerprint("random", "random"));
        });
        test("LocalSend sessions bind tokens to a sender and complete once", () =>
        {
            var info = new LocalSendInfo("Pixel", "2.1", null, "mobile", new string('a', 64), 53317, "https", false, null);
            LocalSendPrepareUpload two = new(info, new() { ["a"] = new("a", "a.jpg", 3, "image/jpeg", null, null), ["b"] = new("b", "b.jpg", 4, "image/jpeg", null, null) });
            var receive = new LocalSendReceive(new Clock(Origin)); var session = receive.TryBegin("10.0.0.5", two, new[] { "a", "b" })!; True(receive.Busy);
            True(receive.TryBegin("10.0.0.6", two, new[] { "a" }) is null); Equal("Pixel", receive.SenderAlias(session.SessionId));
            Equal(UploadVerdict.Forbidden, receive.Authorize(session.SessionId, "a", session.Files["a"], "10.0.0.9").Verdict);
            Equal(UploadVerdict.Forbidden, receive.Authorize(session.SessionId, "a", session.Files["b"], "10.0.0.5").Verdict);
            Equal(UploadVerdict.BadRequest, receive.Authorize(null, "a", session.Files["a"], "10.0.0.5").Verdict);
            Equal(UploadVerdict.Ok, receive.Authorize(session.SessionId, "a", session.Files["a"], "10.0.0.5").Verdict);
            Equal(UploadVerdict.AlreadyReceiving, receive.Authorize(session.SessionId, "a", session.Files["a"], "10.0.0.5").Verdict);
            receive.Finish(session.SessionId, "a", false); Equal(UploadVerdict.Ok, receive.Authorize(session.SessionId, "a", session.Files["a"], "10.0.0.5").Verdict); receive.Finish(session.SessionId, "a", true);
            receive.Authorize(session.SessionId, "b", session.Files["b"], "10.0.0.5"); receive.Finish(session.SessionId, "b", true); True(!receive.Busy);
        });
        test("LocalSend sessions cancel by IP and expire after inactivity", () =>
        {
            var clock = new Clock(Origin); var info = new LocalSendInfo("Pixel", "2.1", null, "mobile", new string('a', 64), null, null, null, null);
            var req = new LocalSendPrepareUpload(info, new() { ["a"] = new("a", "a", 0, "application/octet-stream", null, null) });
            var receive = new LocalSendReceive(clock); var session = receive.TryBegin("10.0.0.5", req, new[] { "a" })!;
            Equal(UploadVerdict.Ok, receive.Authorize(session.SessionId, "a", session.Files["a"], "10.0.0.5").Verdict);
            var token = receive.UploadToken(session.SessionId, "a");
            True(!receive.Cancel(session.SessionId, "10.0.0.9")); True(receive.Cancel(session.SessionId, "10.0.0.5"));
            True(token.IsCancellationRequested); True(!receive.TryCommitUpload(session.SessionId, "a", () => "should-not-commit", out _));
            receive.TryBegin("10.0.0.5", req, new[] { "a" }); clock.Now += LocalSendReceive.IdleTimeout; True(!receive.Busy);
        });
    }
}
