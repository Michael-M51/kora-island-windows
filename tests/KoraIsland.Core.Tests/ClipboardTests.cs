using System;
using System.Collections.Generic;
using System.Linq;
using KoraIsland.Core;

static class ClipboardTests
{
    private static void Equal<T>(T expected, T actual)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
    private static void True(bool value) { if (!value) throw new Exception("Expected true"); }
    private static readonly DateTimeOffset T0 = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);
    private static ClipEntry Text(string s) => ClipEntry.ForText(s, null, null, T0);
    private static ClipEntry Image(int bytes, string fingerprint) => ClipEntry.ForImage(new byte[bytes], 10, 10, fingerprint, T0);

    public static void Register(Action<string, Action> test)
    {
        test("clips keep newest first and promote duplicates", () =>
        {
            var store = new ClipStore(); store.Add(Text("a")); store.Add(Text("b")); store.Add(Text("a")); Equal("a,b", string.Join(",", store.Recent.Select(e => e.Text)));
        });
        test("blank, oversized and empty captures are rejected", () =>
        {
            var store = new ClipStore(); True(!store.Add(Text("  "))); True(!store.Add(Text(new string('x', ClipStore.MaxTextLength + 1))));
            True(!store.Add(Image((int)ClipStore.MaxImageBytes + 1, "big"))); True(!store.Add(ClipEntry.ForFiles(Array.Empty<string>(), T0)));
        });
        test("recent history is capped and pins survive eviction", () =>
        {
            var store = new ClipStore(); store.Add(Text("keep")); True(store.Pin(store.Recent[0].Id));
            for (int i = 0; i < ClipStore.Capacity + 5; i++) store.Add(Text("t" + i));
            Equal(ClipStore.Capacity, store.Recent.Count); Equal("keep", store.Pinned.Single().Text);
        });
        test("pins are limited to ten", () =>
        {
            var store = new ClipStore(); for (int i = 0; i < ClipStore.MaxPins + 1; i++) store.Add(Text("p" + i));
            var ids = store.Recent.Select(e => e.Id).ToList(); for (int i = 0; i < ClipStore.MaxPins; i++) True(store.Pin(ids[i])); True(!store.Pin(ids[ClipStore.MaxPins]));
        });
        test("total bytes stay bounded by evicting old unpinned images", () =>
        {
            var store = new ClipStore(); for (int i = 0; i < 10; i++) True(store.Add(Image((int)ClipStore.MaxImageBytes, "img" + i)));
            True(store.TotalBytes <= ClipStore.MaxTotalBytes); Equal("img9", store.Recent[0].Fingerprint);
        });
        test("a new item that cannot fit beside pinned data is refused", () =>
        {
            var store = new ClipStore(); for (int i = 0; i < 8; i++) { store.Add(Image((int)ClipStore.MaxImageBytes, "p" + i)); store.Pin(store.Recent[0].Id); }
            True(!store.Add(Image((int)ClipStore.MaxImageBytes, "new"))); Equal(8, store.Pinned.Count);
        });
        test("images and file lists deduplicate by content", () =>
        {
            var store = new ClipStore(); store.Add(Image(10, "same")); store.Add(Image(10, "same"));
            store.Add(ClipEntry.ForFiles(new[] { @"C:\a.txt", @"C:\b.txt" }, T0)); store.Add(ClipEntry.ForFiles(new[] { @"c:\A.TXT", @"C:\b.txt" }, T0));
            Equal(2, store.Recent.Count);
        });
        test("search matches text and file names, filters by kind", () =>
        {
            var store = new ClipStore(); store.Add(Text("Invoice 2026")); store.Add(ClipEntry.ForFiles(new[] { @"C:\docs\invoice.pdf" }, T0)); store.Add(Image(10, "x"));
            Equal(2, store.Search("INVOICE", null).Count); Equal(1, store.Search("", ClipKind.Image).Count); Equal(ClipKind.Files, store.Search("invoice", ClipKind.Files).Single().Kind);
        });
        test("clear history keeps pins, clear all removes them", () =>
        {
            var store = new ClipStore(); store.Add(Text("a")); store.Pin(store.Recent[0].Id); store.Add(Text("b"));
            store.Clear(keepPins: true); Equal(1, store.Pinned.Count); Equal(0, store.Recent.Count); store.Clear(keepPins: false); Equal(0, store.Pinned.Count);
        });
        test("promote moves an entry to the top", () =>
        {
            var store = new ClipStore(); store.Add(Text("a")); store.Add(Text("b")); var a = store.Recent.Single(e => e.Text == "a");
            store.Promote(a.Id, T0.AddMinutes(1)); Equal("a", store.Recent[0].Text);
        });
        test("formatted text drops overlong formats", () =>
        {
            var entry = ClipEntry.ForText("x", "<b>x</b>", new string('r', ClipStore.MaxFormatLength + 1), T0);
            True(entry.Rtf is null); Equal("<b>x</b>", entry.Html);
        });
    }
}
