using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KoraIsland.Core;

// Dependency-free executable tests: dotnet run --project tests/KoraIsland.Core.Tests -c Release
var tests = new List<(string Name, Func<Task> Run)>();
void Test(string name, Action action) => tests.Add((name, () => { action(); return Task.CompletedTask; }));
void AsyncTest(string name, Func<Task> action) => tests.Add((name, action));
void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
}
void True(bool value) { if (!value) throw new Exception("Expected true"); }
var origin = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
Test("higher priority alerts interrupt lower priority", () =>
{
    var queue = new AlertQueue(new ManualClock(origin)); queue.Push("media", "Track", "", "", 10, TimeSpan.FromSeconds(10), IslandModule.Media);
    queue.Push("error", "Failed", "", "", 90, TimeSpan.FromSeconds(3), IslandModule.Media); Equal("error", queue.Current!.Key);
});
Test("unexpired interrupted alert returns", () =>
{
    var clock = new ManualClock(origin); var q = new AlertQueue(clock);
    q.Push("low", "", "", "", 10, TimeSpan.FromSeconds(10), IslandModule.Media);
    q.Push("high", "", "", "", 100, TimeSpan.FromSeconds(2), IslandModule.Dictation);
    clock.Advance(TimeSpan.FromSeconds(3)); Equal("low", q.Current!.Key);
});
Test("expired alerts disappear", () =>
{
    var clock = new ManualClock(origin); var q = new AlertQueue(clock); q.Push("x", "", "", "", 10, TimeSpan.FromSeconds(1), IslandModule.Shelf);
    clock.Advance(TimeSpan.FromSeconds(1)); True(q.Current is null);
});
Test("duplicate alert keys replace values", () =>
{
    var q = new AlertQueue(); q.Push("x", "old", "", "", 1, TimeSpan.FromSeconds(5), IslandModule.Shelf);
    q.Push("x", "new", "", "", 1, TimeSpan.FromSeconds(5), IslandModule.Shelf); Equal("new", q.Current!.Title);
});
Test("zero lifetime alerts are not shown", () =>
{
    var q = new AlertQueue(); q.Push("x", "", "", "", 1, TimeSpan.Zero, IslandModule.Media); True(q.Current is null);
});
Test("paused alerts are hidden and new alerts discarded", () =>
{
    var q = new AlertQueue { Paused = true }; q.Push("x", "", "", "", 1, TimeSpan.FromMinutes(1), IslandModule.Media);
    True(q.Current is null); q.Paused = false; True(q.Current is null);
});
Test("remove alert leaves other entries", () =>
{
    var q = new AlertQueue(); q.Push("x", "", "", "", 1, TimeSpan.FromMinutes(1), IslandModule.Shelf);
    q.Push("y", "", "", "", 2, TimeSpan.FromMinutes(1), IslandModule.Media); q.Remove("y"); Equal("x", q.Current!.Key);
});
Test("alert clear removes all", () =>
{
    var q = new AlertQueue(); q.Push("x", "", "", "", 1, TimeSpan.FromMinutes(1), IslandModule.Shelf); q.Clear(); True(q.Current is null);
});
Test("alert queue retains the highest priorities when full", () =>
{
    var q = new AlertQueue(); for (int i = 0; i < 20; i++) q.Push(i.ToString(), "", "", "", i, TimeSpan.FromMinutes(1), IslandModule.Shelf);
    for (int i = 19; i >= 4; i--) { Equal(i.ToString(), q.Current!.Key); q.Remove(i.ToString()); } True(q.Current is null);
});
Test("state defaults idle", () => Equal(IslandMode.Idle, new IslandState().Mode));
Test("hidden state beats expansion and alerts", () => Equal(IslandMode.Hidden, new IslandState { ManuallyHidden = true, Expanded = true, HasAlert = true }.Mode));
Test("fullscreen suppression hides the island", () => Equal(IslandMode.Hidden, new IslandState { Suppressed = true, HasActivity = true }.Mode));
Test("expanded interaction is not displaced by an alert", () => Equal(IslandMode.Expanded, new IslandState { Expanded = true, HasAlert = true }.Mode));
Test("hover preview precedes compact activity", () => Equal(IslandMode.Preview, new IslandState { Preview = true, HasActivity = true }.Mode));
Test("collapse returns to persistent activity", () =>
{
    var state = new IslandState { HasActivity = true }; state.Open(IslandModule.Notes); state.Collapse(); Equal(IslandMode.Activity, state.Mode);
});
Test("placement centers in physical pixels", () => Equal(new PixelPoint(848, 12), Placement.TopCenter(new(0, 0, 1920, 1040), 224, 40, 1, 0, 12)));
Test("placement supports negative monitor coordinates", () => Equal(new PixelPoint(-1072, 12), Placement.TopCenter(new(-1920, 0, 0, 1080), 224, 40, 1, 0, 12)));
Test("placement scales offsets once", () => Equal(new PixelPoint(742, 24), Placement.TopCenter(new(0, 0, 1920, 1080), 456, 80, 2, 5, 12)));
Test("placement clamps excessive offsets", () => Equal(new PixelPoint(0, 1040), Placement.TopCenter(new(0, 0, 1920, 1080), 224, 40, 1, -9999, 9999)));
Test("placement handles a window larger than work area", () => Equal(new PixelPoint(0, 0), Placement.TopCenter(new(0, 0, 100, 100), 500, 500, 1, 0, 0)));
Test("placement handles nonfinite scale", () => Equal(new PixelPoint(40, 12), Placement.TopCenter(new(0, 0, 100, 100), 20, 20, double.NaN, 0, 12)));
Test("fullscreen bounds match selected monitor", () => True(Placement.CoversMonitor(new(0, 0, 1920, 1080), new(0, 0, 1920, 1080))));
Test("maximized work area is not fullscreen", () => True(!Placement.CoversMonitor(new(0, 0, 1920, 1040), new(0, 0, 1920, 1080))));
Test("startup is opt in", () => { var s = new AppSettings(); True(!s.StartWithWindows); });
Test("companions require an explicit opt in in application settings", () =>
{
    True(!new AppSettings().CompanionsEnabled);
    True(!System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Theme\":\"Stone\"}")!.Normalize().CompanionsEnabled);
});
Test("the companions opt in persists through settings round trips", () =>
{
    foreach (bool enabled in new[] { true, false })
    {
        var settings = new AppSettings { CompanionsEnabled = enabled, Theme = "Stone" };
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!.Normalize();
        Equal(enabled, restored.CompanionsEnabled);
        Equal("Stone", restored.Theme);
    }
});
Test("settings normalize supported bounds", () =>
{
    var s = new AppSettings { CompactWidth = 5000, ExpandedWidth = -10, HoverDelayMs = 0, TopOffset = double.NaN }.Normalize();
    Equal(300.0, s.CompactWidth); Equal(380.0, s.ExpandedWidth); Equal(100, s.HoverDelayMs); Equal(12.0, s.TopOffset);
});
Test("opened island closes after 5 seconds away by default; 0 keeps it open", () =>
{
    Equal(5, new AppSettings().ExpandedCloseSeconds);
    Equal(0, new AppSettings { ExpandedCloseSeconds = 0 }.Normalize().ExpandedCloseSeconds);
    Equal(0, new AppSettings { ExpandedCloseSeconds = -3 }.Normalize().ExpandedCloseSeconds);
    Equal(120, new AppSettings { ExpandedCloseSeconds = 9999 }.Normalize().ExpandedCloseSeconds);
});
Test("glass backdrop keeps only the on-screen part of the capture", () =>
{
    var screen = new PixelRect(0, 0, 1920, 1080);
    Equal(new PixelRect(10, 20, 110, 70), Backdrop.Visible(new PixelRect(10, 20, 110, 70), screen));
    Equal(new PixelRect(900, 0, 1100, 40), Backdrop.Visible(new PixelRect(900, -24, 1100, 40), screen));
    True(Backdrop.Visible(new PixelRect(-50, -50, -10, -10), screen).Width <= 0);
});
Test("glass backdrop repeats screen edge pixels into off-screen parts", () =>
{
    // 3×3 BGRA image where only the centre pixel was captured.
    var pixels = new byte[3 * 3 * 4];
    pixels[(1 * 3 + 1) * 4] = 7; pixels[(1 * 3 + 1) * 4 + 3] = 9;
    Backdrop.ExtendEdges(pixels, 3, 3, new PixelRect(1, 1, 2, 2));
    for (int i = 0; i < 9; i++) { Equal((byte)7, pixels[i * 4]); Equal((byte)9, pixels[i * 4 + 3]); }
});
Test("glass backdrop edge fill leaves a fully captured image alone", () =>
{
    var pixels = Enumerable.Range(0, 2 * 2 * 4).Select(i => (byte)i).ToArray();
    Backdrop.ExtendEdges(pixels, 2, 2, new PixelRect(0, 0, 2, 2));
    Equal(15, (int)pixels[15]); Equal(0, (int)pixels[0]);
});
Test("glow effect defaults to none and accepts only known effects", () =>
{
    Equal("None", new AppSettings().GlowEffect);
    foreach (var effect in AppSettings.GlowEffects) Equal(effect, new AppSettings { GlowEffect = effect }.Normalize().GlowEffect);
    Equal("None", new AppSettings { GlowEffect = "Strobe" }.Normalize().GlowEffect);
    Equal("None", new AppSettings { GlowEffect = null! }.Normalize().GlowEffect);
});
Test("settings reject unsupported color labels", () => Equal("Dark", new AppSettings { Theme = "Unknown" }.Normalize().Theme));
Test("missing JSON uses defaults without claiming recovery", () =>
{
    using var folder = new TempFolder(); var result = new AtomicJsonStore<AppSettings>(Path.Combine(folder.Path, "absent.json")).Load(() => new());
    True(!result.Recovered); Equal("Dark", result.Value.Theme);
});
Test("JSON saves and loads settings", () =>
{
    using var folder = new TempFolder(); var store = new AtomicJsonStore<AppSettings>(Path.Combine(folder.Path, "settings.json"));
    store.Save(new() { Theme = "Stone" }); Equal("Stone", store.Load(() => new()).Value.Theme);
});
Test("temporary read locks preserve notes through a later save until a successful reload", () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "notes.json");
    var store = new AtomicJsonStore<NotesSnapshot>(path);
    store.Save(new("Original"));
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var result = store.Load(() => new(""));
        True(result.Recovered && store.IsReadOnly); Equal("", result.Value.Text);
    }
    try { store.Save(new("")); throw new Exception("Overwrote unreadable notes"); } catch (IOException) { }
    Equal(0, Directory.GetFiles(folder.Path, "*.invalid-*").Length);
    Equal("Original", store.Load(() => new("")).Value.Text); True(!store.IsReadOnly);
    store.Save(new("Edited")); Equal("Edited", store.Load(() => new("")).Value.Text);
});
Test("unmovable malformed JSON stays protected until quarantine succeeds", () =>
{
    if (!OperatingSystem.IsWindows()) return; // The test relies on Windows delete sharing.
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "notes.json");
    var store = new AtomicJsonStore<NotesSnapshot>(path); File.WriteAllText(path, "{invalid");
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        True(store.Load(() => new("")).Recovered && store.IsReadOnly);
    try { store.Save(new("")); throw new Exception("Overwrote malformed notes"); } catch (IOException) { }
    Equal("{invalid", File.ReadAllText(path));
    True(store.Load(() => new("")).Recovered && !store.IsReadOnly);
    Equal("{invalid", File.ReadAllText(Directory.GetFiles(folder.Path, "*.invalid-*").Single()));
    store.Save(new("New note")); Equal("New note", store.Load(() => new("")).Value.Text);
});
Test("malformed JSON is quarantined", () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "settings.json"); File.WriteAllText(path, "{broken}");
    var result = new AtomicJsonStore<AppSettings>(path).Load(() => new()); True(result.Recovered); True(Directory.GetFiles(folder.Path, "*.invalid-*").Length == 1);
});
Test("null JSON is recovered", () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "settings.json"); File.WriteAllText(path, "null");
    True(new AtomicJsonStore<AppSettings>(path).Load(() => new()).Recovered);
});
Test("oversized JSON is recovered", () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "settings.json"); File.WriteAllText(path, new string(' ', 2 * 1024 * 1024 + 1));
    True(new AtomicJsonStore<AppSettings>(path).Load(() => new()).Recovered);
});
Test("JSON replacement leaves no temporary files", () =>
{
    using var folder = new TempFolder(); var store = new AtomicJsonStore<AppSettings>(Path.Combine(folder.Path, "settings.json"));
    store.Save(new()); store.Save(new() { Theme = "Stone" }); Equal(0, Directory.GetFiles(folder.Path, "*.tmp").Length);
});
AsyncTest("shelf adds files and deduplicates paths", async () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "file.txt"); File.WriteAllText(path, "test");
    var shelf = new FileShelf(); var result = await shelf.AddAsync(new[] { path, path }); Equal(1, result.Added); Equal(1, result.Duplicates); True(shelf.Items[0].Exists);
});
AsyncTest("shelf removal does not delete the original", async () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "file.txt"); File.WriteAllText(path, "original");
    var shelf = new FileShelf(); await shelf.AddAsync(new[] { path }); shelf.Remove(path); True(File.Exists(path)); Equal(0, shelf.Items.Count);
});
AsyncTest("shelf clear leaves source directories intact", async () =>
{
    using var folder = new TempFolder(); var shelf = new FileShelf(); await shelf.AddAsync(new[] { folder.Path }); shelf.Clear(); True(Directory.Exists(folder.Path));
});
AsyncTest("missing shelf references remain visibly missing", async () =>
{
    using var folder = new TempFolder(); var shelf = new FileShelf(); await shelf.AddAsync(new[] { Path.Combine(folder.Path, "missing.txt") });
    Equal(1, shelf.Items.Count); True(!shelf.Items[0].Exists);
});
AsyncTest("shelf capacity is enforced", async () =>
{
    using var folder = new TempFolder(); var shelf = new FileShelf();
    var result = await shelf.AddAsync(Enumerable.Range(0, 65).Select(i => Path.Combine(folder.Path, i + ".txt")));
    Equal(64, shelf.Items.Count); Equal(1, result.LimitSkipped);
});
AsyncTest("shelf refresh detects removed files", async () =>
{
    using var folder = new TempFolder(); string path = Path.Combine(folder.Path, "file.txt"); File.WriteAllText(path, "test");
    var shelf = new FileShelf(); await shelf.AddAsync(new[] { path }); File.Delete(path); await shelf.RefreshAsync(); True(!shelf.Items[0].Exists);
});
Test("shelf rejects relative and empty paths", () => { True(FileShelf.Inspect("relative.txt") is null); True(FileShelf.Inspect("") is null); });
Test("shelf rejects embedded null characters", () => True(FileShelf.Inspect("C:\\bad\0file") is null));
Test("fullscreen peek shows a notch instead of hiding", () => Equal(IslandMode.Peek, new IslandState { Suppressed = true, PeekEnabled = true, HasActivity = true }.Mode));
Test("revealed peek drops into preview", () => Equal(IslandMode.Preview, new IslandState { Suppressed = true, PeekEnabled = true, PeekRevealed = true, Preview = true }.Mode));
Test("collapse returns a revealed peek to the notch", () =>
{
    var state = new IslandState { Suppressed = true, PeekEnabled = true, PeekRevealed = true, Preview = true }; state.Collapse(); Equal(IslandMode.Peek, state.Mode);
});
Test("opening a module over fullscreen reveals the island", () =>
{
    var state = new IslandState { Suppressed = true, PeekEnabled = true }; state.Open(IslandModule.Shelf); Equal(IslandMode.Expanded, state.Mode);
    state.Collapse(); Equal(IslandMode.Peek, state.Mode);
});
Test("always-notch mode rests as the notch on the desktop", () => Equal(IslandMode.Peek, new IslandState { AlwaysPeek = true, HasActivity = true }.Mode));
Test("always-notch mode drops down on hover", () => Equal(IslandMode.Preview, new IslandState { AlwaysPeek = true, PeekRevealed = true, Preview = true }.Mode));
Test("always-notch mode returns to the notch on collapse", () =>
{
    var state = new IslandState { AlwaysPeek = true }; state.Open(IslandModule.Media); Equal(IslandMode.Expanded, state.Mode); state.Collapse(); Equal(IslandMode.Peek, state.Mode);
});
Test("stay-down rests as the bar instead of the notch", () =>
{
    var state = new IslandState { AlwaysPeek = true, StayDown = true, HasActivity = true }; Equal(IslandMode.Activity, state.Mode);
    state.Open(IslandModule.Media); state.Collapse(); Equal(IslandMode.Activity, state.Mode);
});
Test("stay-down still goes to the notch over fullscreen apps", () => Equal(IslandMode.Peek, new IslandState { AlwaysPeek = true, StayDown = true, Suppressed = true, PeekEnabled = true }.Mode));
Test("stay-down still hides over fullscreen apps without a notch", () => Equal(IslandMode.Hidden, new IslandState { AlwaysPeek = true, StayDown = true, Suppressed = true }.Mode));
Test("minimized stay-down rests as the notch and drops down on hover", () =>
{
    var state = new IslandState { AlwaysPeek = true, StayDown = true, Minimized = true }; Equal(IslandMode.Peek, state.Mode);
    state.PeekRevealed = true; Equal(IslandMode.Idle, state.Mode);
});
Test("minimizing works without always-notch mode", () => Equal(IslandMode.Peek, new IslandState { Minimized = true }.Mode));
Test("stay-down is off by default", () => True(!new AppSettings().StayDown));
Test("minimize is an assignable shortcut", () => True(Shortcuts.Actions.Contains("MinimizeIsland")));
Test("weather places are trimmed, deduplicated and capped", () =>
{
    var s = new AppSettings { WeatherPlaces = new[] { " Paris ", "", "paris", "Tokyo", "A", "B", "C", "D", "E", "F", "G" } }.Normalize();
    Equal("Paris|Tokyo|A|B|C|D|E|F", string.Join("|", s.WeatherPlaces));
});
Test("a single saved city becomes the first weather place", () =>
    Equal("Boston", new AppSettings { WeatherCity = "Boston" }.Normalize().WeatherPlaces.Single()));
Test("unknown hotkey actions are dropped and blanks cleared", () =>
{
    var s = new AppSettings { Hotkeys = new() { ["PlayPause"] = " Ctrl+Alt+P ", ["Bogus"] = "Ctrl+B", ["NextTrack"] = "  " } }.Normalize();
    Equal("Ctrl+Alt+P", s.Hotkeys["PlayPause"]); True(!s.Hotkeys.ContainsKey("Bogus")); True(!s.Hotkeys.ContainsKey("NextTrack"));
});
Test("shortcut formatting puts modifiers in a fixed order", () => Equal("Ctrl+Alt+Shift+K", Shortcuts.Format(ctrl: true, alt: true, shift: true, win: false, key: "K")));
Test("duplicate shortcuts are reported regardless of order and case", () =>
{
    var clashes = Shortcuts.Conflicts(new Dictionary<string, string> { ["A"] = "Ctrl+Alt+K", ["B"] = "alt+ctrl+k", ["C"] = "Ctrl+Alt+J" });
    Equal(1, clashes.Count); True(clashes[0].Contains("A") && clashes[0].Contains("B"));
});
Test("geocoder results become labeled places", () =>
{
    var places = Geocoding.Parse("{\"results\":[{\"name\":\"Paris\",\"admin1\":\"Île-de-France\",\"country\":\"France\",\"country_code\":\"FR\",\"latitude\":48.85341,\"longitude\":2.3488},{\"name\":\"Paris\",\"admin1\":\"Texas\",\"country\":\"United States\",\"country_code\":\"US\",\"latitude\":33.66,\"longitude\":-95.55}]}");
    Equal(2, places.Count); Equal("Île-de-France, France", places[0].Detail); Equal("Texas, United States", places[1].Detail); Equal("US", places[1].CountryCode);
});
Test("geocoder label skips a region that repeats the name", () =>
    Equal("Japan", Geocoding.Parse("{\"results\":[{\"name\":\"Tokyo\",\"admin1\":\"Tokyo\",\"country\":\"Japan\",\"latitude\":35.7,\"longitude\":139.7}]}")[0].Detail));
Test("geocoder tolerates no results and junk", () => { Equal(0, Geocoding.Parse("{}").Count); Equal(0, Geocoding.Parse("not json").Count); Equal(0, Geocoding.Parse("{\"results\":[{\"name\":\"X\"}]}").Count); });
Test("saved places drop invalid coordinates, duplicates and extras", () =>
{
    var list = Enumerable.Range(0, 10).Select(i => new SavedPlace("P" + i, "", "", 10 + i, 20)).Append(new SavedPlace("Bad", "", "", 95, 0)).Append(new SavedPlace("Dup", "", "", 10.00001, 20)).ToArray();
    var s = new AppSettings { WeatherLocations = list }.Normalize();
    Equal(AppSettings.MaxWeatherPlaces, s.WeatherLocations.Length); True(s.WeatherLocations.All(p => p.Name != "Bad" && p.Name != "Dup"));
});
Test("always-notch mode is on by default", () => True(new AppSettings().AlwaysPeek));
Test("manual hide beats fullscreen peek", () => Equal(IslandMode.Hidden, new IslandState { ManuallyHidden = true, Suppressed = true, PeekEnabled = true }.Mode));
Test("settings accept the Liquid Glass surface", () => Equal("Glass", new AppSettings { Theme = "Glass" }.Normalize().Theme));
Test("settings accept the OLED surface", () => Equal("Oled", new AppSettings { Theme = "Oled" }.Normalize().Theme));
Test("settings accept a custom hex accent", () => Equal("#FF5577", new AppSettings { Accent = " #ff5577 " }.Normalize().Accent));
foreach (var bad in new[] { "#FFF", "#GG0000", "FF5577", "#FF55770", "", null })
{
    string? captured = bad; Test("settings reject accent [" + bad + "]", () => Equal("Mint", new AppSettings { Accent = captured! }.Normalize().Accent));
}
Test("light accents get dark text", () => Equal("#111111", AppSettings.TextOn("#F4CC89")));
Test("dark accents get light text", () => Equal("#FFFFFF", AppSettings.TextOn("#35264B")));
foreach (var (raw, expected) in new[] { ("recording", DictationState.Listening), ("streaming", DictationState.Listening), ("transcribing", DictationState.Transcribing),
    ("processing", DictationState.Transcribing), ("idle", DictationState.Idle), ("error", DictationState.Error), ("paste-error", DictationState.Error) })
{
    var captured = (raw, expected);
    Test("dictation state maps " + raw, () => Equal(captured.expected, DictationMessage.Parse($"{{\"t\":\"state\",\"v\":\"{captured.raw}\"}}")!.State));
}
Test("dictation text message carries the transcript", () =>
{
    var message = DictationMessage.Parse("{\"t\":\"text\",\"v\":\"hello \\\"world\\\"\"}")!;
    Equal(DictationMessageKind.Text, message.Kind); Equal("hello \"world\"", message.Text);
});
Test("dictation stats message carries totals and today", () =>
{
    var stats = DictationMessage.Parse("{\"t\":\"stats\",\"v\":{\"words\":12345,\"saved_ms\":5400000,\"dictations\":357,\"words_today\":210,\"saved_today_ms\":90000,\"dictations_today\":9}}")!.Stats!;
    Equal(12345L, stats.Words); Equal(TimeSpan.FromMinutes(90), stats.Saved); Equal(357L, stats.Dictations); Equal(210L, stats.WordsToday); Equal(9L, stats.DictationsToday);
    Equal(34.6, stats.AverageWords);
});
Test("dictation stats tolerate missing fields", () => Equal(0L, DictationMessage.Parse("{\"t\":\"stats\",\"v\":{}}")!.Stats!.Words));
Test("time saved uses the engine's h:mm:ss format", () =>
{
    Equal("0:00:45", DictationStats.Duration(TimeSpan.FromSeconds(45.9))); Equal("3:05:00", DictationStats.Duration(TimeSpan.FromMinutes(185)));
    Equal("52:00:00", DictationStats.Duration(TimeSpan.FromHours(52)));
});
Test("capture meter measures for the first 12 samples, like the engine", () =>
{
    var meter = new CaptureMeter(); for (int i = 0; i < 11; i++) meter.Update(Enumerable.Repeat(0.5, 16).ToArray());
    Equal(Audibility.Measuring, meter.Audibility); meter.Update(Enumerable.Repeat(0.5, 16).ToArray()); Equal(Audibility.Detected, meter.Audibility);
});
Test("capture meter smooths with the engine's attack and release weights", () =>
{
    var meter = new CaptureMeter(); meter.Update(Enumerable.Repeat(1.0, 16).ToArray()); Equal(0.45, Math.Round(meter.Level, 3));
    meter.Update(new double[16]); Equal(0.3825, Math.Round(meter.Level, 4));
});
Test("capture meter goes quiet and loud with hysteresis", () =>
{
    var meter = new CaptureMeter();
    for (int i = 0; i < 40; i++) meter.Update(Enumerable.Repeat(0.1, 16).ToArray());
    Equal(Audibility.Quiet, meter.Audibility);
    for (int i = 0; i < 40; i++) meter.Update(Enumerable.Repeat(0.95, 16).ToArray());
    Equal(Audibility.Loud, meter.Audibility);
    for (int i = 0; i < 40; i++) meter.Update(Enumerable.Repeat(0.75, 16).ToArray());
    Equal(Audibility.Loud, meter.Audibility); // stays loud until below 0.72
});
Test("capture meter pads or trims to 16 bands", () =>
{
    var meter = new CaptureMeter(); meter.Update(new[] { 1.0, 2.0 }); Equal(16, meter.Bands.Length); True(meter.Bands[1] <= 1 && meter.Bands[15] == 0);
});
Test("hud numbers use the engine's compact format", () =>
{
    Equal("52.9K", HudFormat.Compact(52904)); Equal("4.3K", HudFormat.Compact(4266)); Equal("950", HudFormat.Compact(950)); Equal("1.3M", HudFormat.Compact(1_250_000));
});
Test("hud time saved switches from minutes to hours", () =>
{
    Equal("9m", HudFormat.Saved(TimeSpan.FromMinutes(9.7))); Equal("2.7h", HudFormat.Saved(TimeSpan.FromMinutes(164.6)));
});
Test("hud elapsed clock matches the engine", () =>
{
    Equal("0:07", HudFormat.Elapsed(TimeSpan.FromSeconds(7.9))); Equal("12:05", HudFormat.Elapsed(TimeSpan.FromSeconds(725))); Equal("1:02:03", HudFormat.Elapsed(new TimeSpan(1, 2, 3)));
});
Test("dictation level message keeps all 16 spectrum bands", () => Equal(16, DictationMessage.Parse("{\"t\":\"level\",\"v\":[" + string.Join(",", Enumerable.Repeat("0.5", 16)) + "]}")!.Bands.Length));
Test("dictation live message carries streaming words", () =>
{
    var message = DictationMessage.Parse("{\"t\":\"live\",\"v\":\"so far so good\"}")!;
    Equal(DictationMessageKind.Live, message.Kind); Equal("so far so good", message.Text);
});
Test("live text tail keeps the newest words", () =>
{
    Equal("short", DictationMessage.Tail("short", 20));
    Equal("…" + new string('b', 10), DictationMessage.Tail(new string('a', 30) + new string('b', 10), 10));
});
Test("dictation level message folds into four bars", () =>
{
    var message = DictationMessage.Parse("{\"t\":\"level\",\"v\":[0,0.1,0.9,0.2,0,0,0,0.5]}")!;
    Equal(DictationMessageKind.Level, message.Kind); Equal(4, message.Levels.Length); Equal(0.9, Math.Round(message.Levels[1], 3)); Equal(0.5, Math.Round(message.Levels[3], 3));
});
Test("dictation levels clamp out-of-range values", () => True(DictationMessage.Parse("{\"t\":\"level\",\"v\":[5,-1,\"x\",1e9]}")!.Levels.All(x => x is >= 0 and <= 1)));
foreach (var bad in new[] { "", "not json", "[]", "{\"t\":\"state\",\"v\":\"exploded\"}", "{\"t\":\"text\",\"v\":5}", "{\"t\":\"level\",\"v\":\"loud\"}", "{\"v\":\"idle\"}" })
{
    string captured = bad; Test("dictation parser ignores [" + bad + "]", () => True(DictationMessage.Parse(captured) is null));
}
Test("dictation ping and hello are recognized", () =>
{
    Equal(DictationMessageKind.Ping, DictationMessage.Parse("{\"t\":\"ping\"}")!.Kind); Equal(DictationMessageKind.Hello, DictationMessage.Parse("{\"t\":\"hello\",\"v\":\"0.9.8\"}")!.Kind);
});
Test("dictation pipe names are random and match the engine's validator", () =>
{
    var a = DictationMessage.NewPipeName(); var b = DictationMessage.NewPipeName();
    True(a != b); True(a.StartsWith("kora-island-") && a.Length == 44 && a[12..].All(Uri.IsHexDigit));
});
byte[] Pixels(int count, byte b, byte g, byte r) => Enumerable.Range(0, count).SelectMany(_ => new byte[] { b, g, r, 255 }).ToArray();
Test("art tint finds the dominant color of a vivid cover", () =>
{
    var tint = ArtColor.Tint(Pixels(64, 20, 20, 200))!.Value;
    True(tint.R > tint.G + 60 && tint.R > tint.B + 60);
});
Test("art tint ignores gray covers", () => True(ArtColor.Tint(Pixels(64, 128, 128, 128)) is null));
Test("art tint stays readable on a dark island", () =>
{
    var tint = ArtColor.Tint(Pixels(64, 10, 0, 40))!.Value; True(tint.R + tint.G + tint.B > 250);
});
Test("art tint handles empty input", () => True(ArtColor.Tint(Array.Empty<byte>()) is null));
Test("mic usage lists only apps recording now", () =>
{
    var apps = MicUsage.ActiveApps(new[] { ("C:#Program Files#Discord#app-1.0#Discord.exe", 5L, 0L), ("C:#Tools#old.exe", 5L, 9L), ("Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe", 3L, 0L), ("C:#x#never.exe", 0L, 0L) });
    Equal("Discord, WindowsSoundRecorder", string.Join(", ", apps));
});
Test("mic usage can exclude Kora's own engine", () =>
    Equal(0, MicUsage.ActiveApps(new[] { ("C:#Users#m#AppData#Local#Programs#Kora Island#voice#KoraVoice.exe", 1L, 0L) }, new[] { "KoraVoice" }).Count));
Test("lrc lyrics parse and sort timestamps", () =>
{
    var lines = Lyrics.Parse("[00:12.50]second\n[ar:Someone]\n[00:01.00]first\n[01:02.3]third\n");
    Equal(3, lines.Count); Equal("first", lines[0].Text); Equal(TimeSpan.FromSeconds(62.3), lines[2].At);
});
Test("lrc lines with several stamps repeat", () => Equal(2, Lyrics.Parse("[00:01.00][00:05.00]chorus").Count));
Test("current lyric line follows playback", () =>
{
    var lines = Lyrics.Parse("[00:01.00]a\n[00:05.00]b\n[00:09.00]c");
    Equal(-1, Lyrics.IndexAt(lines, TimeSpan.FromSeconds(0.5))); Equal(1, Lyrics.IndexAt(lines, TimeSpan.FromSeconds(6))); Equal(2, Lyrics.IndexAt(lines, TimeSpan.FromMinutes(9)));
});
Test("lrc parser ignores junk", () => Equal(0, Lyrics.Parse("no stamps here\n[xx:yy]nope").Count));
Test("weather codes describe conditions", () =>
{
    Equal("Clear", Weather.Describe(0).Text); Equal("Rain", Weather.Describe(63).Text); Equal("Thunderstorm", Weather.Describe(95).Text); Equal("Cloudy", Weather.Describe(12345).Text);
});
Test("fullscreen peek is on by default", () => True(new AppSettings().FullscreenPeek));
Test("clipboard history puts newest first and deduplicates", () =>
{
    var history = new ClipboardHistory(); history.Add("a"); history.Add("b"); history.Add("a");
    Equal(2, history.Items.Count); Equal("a", history.Items[0]);
});
Test("clipboard history ignores blank and oversized text", () =>
{
    var history = new ClipboardHistory(); True(!history.Add("  ")); True(!history.Add(null)); True(!history.Add(new string('x', ClipboardHistory.MaxLength + 1)));
    Equal(0, history.Items.Count);
});
Test("clipboard history is bounded", () =>
{
    var history = new ClipboardHistory(); for (int i = 0; i < ClipboardHistory.Capacity + 5; i++) history.Add("item " + i);
    Equal(ClipboardHistory.Capacity, history.Items.Count); Equal("item " + (ClipboardHistory.Capacity + 4), history.Items[0]);
});
Test("clipboard history remove and clear", () =>
{
    var history = new ClipboardHistory(); history.Add("a"); history.Add("b"); history.Remove("a"); Equal(1, history.Items.Count); history.Clear(); Equal(0, history.Items.Count);
});
Test("audio level bars stay in range and rise with peak", () =>
{
    var quiet = AudioLevels.Bars(0, 0.5); var loud = AudioLevels.Bars(1, 0.5);
    True(quiet.All(x => x >= AudioLevels.MinBar && x <= 1)); True(loud.All(x => x >= AudioLevels.MinBar && x <= 1)); True(loud.Sum() > quiet.Sum());
});
Test("audio level bars reject nonfinite peaks", () => True(AudioLevels.Bars(double.NaN, 0).All(x => x == AudioLevels.MinBar)));
Test("a file landing in another app's package cache is redirected", () =>
    True(PackageRedirect.IsRedirected(@"\\?\C:\Users\M\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\Kora\Island\probe.tmp")));
Test("package cache detection ignores case", () =>
    True(PackageRedirect.IsRedirected(@"c:\users\m\appdata\local\packages\Some.App_8wekyb3d8bbwe\localcache\Roaming\Kora\probe.tmp")));
Test("a file in the real data folder is not redirected", () =>
    True(!PackageRedirect.IsRedirected(@"\\?\C:\Users\M\AppData\Local\Kora\Island\probe.tmp")));
Test("a folder merely named Packages is not redirected", () =>
    True(!PackageRedirect.IsRedirected(@"D:\Packages\LocalCache\probe.tmp") && !PackageRedirect.IsRedirected("")));
WeatherTests.Register(Test);
VoiceTests.Register(Test);
LegacyVoiceDataTests.Register(Test);
PaletteTests.Register(Test);
MotionTests.Register(Test);
ShaderTests.Register(Test);
CompanionTests.Register(Test);
FeatureSettingsTests.Register(Test);
TimerTests.Register(Test);
ClipboardTests.Register(Test);
DropTests.Register(Test);
AudioTests.Register(Test);
EqualizerTests.Register(Test);
BrightnessTests.Register(Test);
AccessoryTests.Register(Test);
TranslationTests.Register(Test);

int failures = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + error.Message); }
}
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed; {failures} failed.");
return failures == 0 ? 0 : 1;

sealed class ManualClock(DateTimeOffset current) : TimeProvider
{
    private DateTimeOffset _current = current;
    public override DateTimeOffset GetUtcNow() => _current;
    public void Advance(TimeSpan elapsed) => _current += elapsed;
}
sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kora-test-" + Guid.NewGuid().ToString("N"));
    public TempFolder() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
}
