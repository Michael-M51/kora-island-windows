using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.App.Views;
using KoraIsland.Core;

namespace KoraIsland.App.Tests;

// Exercise the shipping WPF templates without starting the tray, registering shortcuts or using the system clipboard.
internal static class Program
{
    private static int _passed;

    [STAThread]
    private static void Main()
    {
        var profile = Directory.CreateTempSubdirectory("kora-app-tests-");
        Environment.SetEnvironmentVariable("KORA_ISLAND_DATA_DIR", profile.FullName);
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/KoraIsland;component/Themes/Controls.xaml")
            });
            TestSnapshots();
            TestPins(profile.FullName);
            var settings = new AppSettings
            {
                AlwaysPeek = true, StayDown = true, ReducedMotion = true, SuppressFullscreen = false,
                WeatherEnabled = false, LyricsEnabled = false, DictationEnabled = false, MicIndicator = false,
                AudioEnabled = false, DropEnabled = false
            };
            TestPlainIsland(profile.FullName, settings with { Landscape = "Off" });
            File.WriteAllText(Path.Combine(profile.FullName, "settings.json"), JsonSerializer.Serialize(settings));
            using var controller = new AppController(app.Dispatcher);
            ThemeManager.Apply(controller.Settings);
            controller.InitializeTimers();
            TestFullscreen(controller);
            TestTimers(controller);
            TestClipKeys(controller);
            TestNotes(controller, profile.FullName);
            TestLandscape(controller);
            TestFocusView(controller);
            TestWeatherStrip();
            TestSidebar(controller);
            controller.FlushTimersAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            controller.FlushClipboardAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            controller.Drop.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Console.WriteLine($"{_passed} app checks passed");
        }
        finally { profile.Delete(recursive: true); }
    }

    private static void TestPlainIsland(string profile, AppSettings settings)
    {
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(settings));
        using var app = new AppController(Application.Current.Dispatcher);
        ThemeManager.Apply(app.Settings);
        app.InitializeTimers();
        app.State.PeekRevealed = app.State.Preview = true;
        Check(!app.ViewModel.LakeMark && !app.ViewModel.PreviewLake &&
            app.ViewModel.GenericPreviewVisibility == Visibility.Visible &&
            app.ViewModel.EmptyPlayerVisibility == Visibility.Visible, "Plain island restores the original hover and empty player");
        var window = new SettingsWindow(app);
        try
        {
            Check(window.LandscapeCheck.IsChecked == false && window.SelectedLandscape == "Off" &&
                window.LandscapeRow.Visibility == Visibility.Collapsed, "Plain appearance survives reopening Settings");
        }
        finally { window.Close(); }
        app.State.Open(IslandModule.Timers);
        var focus = app.Timers.Start(TimeSpan.FromMinutes(25), "Focus", FocusPhase.Work)!;
        app.Timers.Pause(focus.Id);
        Check(app.ViewModel.PreviewBody.Contains("Paused"), "Plain hover shows the paused timer status");
        var panel = new TimersPanel(app);
        Layout(panel, 342, 416);
        Check(panel.FocusLake.Visibility == Visibility.Collapsed && panel.PlainCountdown.Visibility == Visibility.Visible &&
            panel.PhaseStatus.Text == "Paused" && panel.PhaseTime.Text.Length > 0 &&
            panel.FocusSummary.Visibility == Visibility.Visible && panel.AddFocus.Visibility == Visibility.Visible &&
            panel.FocusStop.TranslatePoint(new Point(panel.FocusStop.ActualWidth, 0), panel).X <= 342,
            "Plain focus retains the countdown, progress, session controls and break schedule");
        app.Drop.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static void TestSnapshots()
    {
        var audio = new AudioSnapshot(true, 50, false, "Speakers", "Ready")
        {
            Outputs = new[] { new AudioEndpoint("a", "Speakers") }, OutputId = "a", CallOutputId = "a",
            Inputs = new[] { new AudioEndpoint("b", "Microphone") }, InputId = "b", InputVolume = 79
        };
        Check(audio.WithOutputLevel(.25f, true) == (audio with { Volume = 25, Muted = true }), "Volume events preserve all device fields");
        var media = new MediaSnapshot { Available = true, Source = "Browser" };
        Check(media.LyricsTrack is null && media.WithMetadata("Page title", " ").LyricsTrack is null &&
            media.WithMetadata("", "Artist").LyricsTrack is null, "Display fallbacks cannot trigger online lyric requests");
        Check(media.WithMetadata("Song", "Artist").LyricsTrack == ("Song", "Artist"), "Complete metadata remains eligible for lyrics");
    }

    private static void TestPins(string folder)
    {
        string path = Path.Combine(folder, "clips.bin");
        var store = new ClipPinsStore(path);
        var pin = ClipEntry.ForText("Synthetic pin", null, null, DateTimeOffset.UtcNow) with { Pinned = true };
        store.Save(new[] { pin });
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(store.Load().Count == 0 && store.IsReadOnly, "Locked pins load as read only");
        foreach (Action write in new Action[] { () => store.Save(Array.Empty<ClipEntry>()), () => store.Save(new[] { pin }), store.Delete })
        {
            try { write(); throw new Exception("Overwrote unreadable pins"); } catch (IOException) { }
        }
        Check(store.Load().Single() == pin && !store.IsReadOnly, "Exit flush preserves the original encrypted pin until reload");
        store.Save(Array.Empty<ClipEntry>());
        Check(!File.Exists(path), "Clearing pins after a successful load still works");
    }

    private static void TestFullscreen(AppController app)
    {
        app.Alerts.Push("test", "Low battery", "", "", 80, TimeSpan.FromMinutes(1), IslandModule.Controls);
        app.Refresh();
        app.SetFullscreenSuppressed(true);
        Check(app.State.Mode == IslandMode.Peek, "Fullscreen tucks an existing alert away");
        app.SetFullscreenSuppressed(false);
        Check(app.State.Mode == IslandMode.Alert && app.State.PeekRevealed, "Leaving fullscreen restores an active priority alert");
        app.SetFullscreenSuppressed(true);
        app.Alerts.Clear();
        app.Refresh();
        app.SetFullscreenSuppressed(false);
        Check(!app.State.PeekRevealed, "Leaving fullscreen keeps dismissed alerts closed");
    }

    private static void TestTimers(AppController app)
    {
        var entry = app.Timers.Start(TimeSpan.FromHours(12), new string('W', TimerBoard.MaxLabel))!;
        app.Refresh();
        Check(app.State.Mode == IslandMode.Activity && app.State.NotchMode && app.ShowCountdown && !app.TimerPulseRequired,
            "Stay Down shows the independently ticking countdown without refreshing the entire island");
        app.State.Minimized = true;
        Check(app.ShowCountdown && !app.TimerPulseRequired, "A running countdown remains visible when minimized");
        app.State.Minimized = false;
        app.State.Preview = true;
        Check(app.TimerPulseRequired, "The timer preview refreshes while a countdown is running");
        app.State.Preview = false;
        app.State.StayDown = false;
        Check(app.State.Mode == IslandMode.Peek && app.ShowCountdown, "The countdown stays visible below the resting notch");
        app.State.Suppressed = true;
        Check(app.ShowCountdown, "A running countdown stays visible with fullscreen peek");
        app.State.PeekEnabled = false;
        Check(app.State.Mode == IslandMode.Hidden && app.ShowCountdown, "A running countdown survives fullscreen without peek");
        app.Timers.Pause(entry.Id);
        Check(!app.ShowCountdown, "Pausing restores fullscreen suppression");
        app.Timers.Resume(entry.Id);
        app.State.PeekEnabled = true;
        app.State.Suppressed = false;
        app.State.ManuallyHidden = true;
        Check(app.ShowCountdown, "Hiding the island leaves only the running countdown");
        app.State.ManuallyHidden = false;
        app.State.StayDown = true;
        TestCountdown(entry);
        var panel = new TimersPanel(app);
        panel.Rows.Single().Update(entry, entry.CreatedUtc.AddHours(6));
        foreach (int width in new[] { 342, 378, 482 })
        {
            Layout(panel, width, 446);
            var progress = Children(panel.TimerList).OfType<ProgressBar>().Single();
            var time = Children(panel).OfType<TextBlock>().Single(t => t.Text == "6:00:00");
            Check(progress.Value == 0.5 && progress.ActualHeight >= 3 && !(VisualTreeHelper.GetClip(progress)?.Bounds.Height < 3)
                && time.ActualWidth >= 48, $"At {width} DIPs the real template shows progress and time beside a long name");
        }
    }

    private static void TestCountdown(TimerEntry entry)
    {
        using var source = new HwndSource(new HwndSourceParameters("Countdown test") { WindowStyle = 0, Width = 104, Height = 32 });
        var badge = new TimerCountdown();
        source.RootVisual = badge;
        string Digits() => string.Concat(badge.Digits.Children.Cast<IslandClock.Drum>().Select(d => d.Text));
        var paused = entry with { State = TimerState.Paused, DeadlineUtc = null, Remaining = TimeSpan.FromHours(12) };
        badge.Configure(paused, false);
        Layout(badge, 104, 32);
        Check(Digits() == "12:00:00" && badge.PauseMark.IsVisible && badge.Digits.TranslatePoint(
            new Point(badge.Digits.ActualWidth, 0), badge).X <= 104, "Paused hours fit under the narrowest notch");
        badge.Configure(entry with { DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(42) }, false);
        Check(Digits() == "00:42" && !badge.PauseMark.IsVisible && !badge.Ring.HasAnimatedProperties
            && AutomationProperties.GetName(badge).Contains("00:42"), "Reduced motion resumes with accessible, stationary digits");
        badge.Configure(null, false);
        Check(!badge.IsVisible, "Removing the timer hides the countdown");
    }

    private static void TestLandscape(AppController app)
    {
        Check(IslandLandscape.IsNight("Auto", 5) && !IslandLandscape.IsNight("Auto", 6)
            && !IslandLandscape.IsNight("Auto", 17) && IslandLandscape.IsNight("Auto", 18),
            "Daylight starts at 6 AM and moonlight at 6 PM local time");
        Check(!IslandLandscape.IsNight("Day", 23) && IslandLandscape.IsNight("Night", 11),
            "Pinned daylight and moonlight override the clock");
        var day = IslandLandscape.Artwork(false);
        var night = IslandLandscape.Artwork(true);
        Check(day.IsFrozen && night.IsFrozen && day.ImageSource.Width > 0 && night.ImageSource.Width > 0
            && !ReferenceEquals(day, night) && ReferenceEquals(day, IslandLandscape.Artwork(false)),
            "Both packaged illustrations decode once and use separate frozen brushes");
        var scene = new IslandLandscape();
        var now = DateTimeOffset.UtcNow;
        var work = new TimerEntry("test", "Focus", TimeSpan.FromMinutes(25), TimerState.Running,
            now.AddMinutes(25), TimeSpan.Zero, FocusPhase.Work, now);
        scene.ShowTimer(app, work, now);
        Layout(scene, 342, 112);
        double left = Canvas.GetLeft(scene.Boat);
        scene.ShowTimer(app, work, now.AddMinutes(16));
        double middle = Canvas.GetLeft(scene.Boat);
        var paused = work with { State = TimerState.Paused, DeadlineUtc = null, Remaining = TimeSpan.FromMinutes(9) };
        scene.ShowTimer(app, paused, now.AddHours(3));
        Check(middle > left && Math.Abs(Canvas.GetLeft(scene.Boat) - middle) < 0.01
            && scene.SceneText.Text == "9:00" && scene.Detail.Text.Contains("Paused"),
            "The crossing advances with the deadline and freezes while paused");
        scene.ShowIdle(app);
        Check(scene.Boat.Visibility == Visibility.Collapsed,
            "Idle preview clears the timer boat");
        app.State.Collapse();
        app.State.Preview = app.State.PeekRevealed = true;
        app.Refresh();
        Check(app.ViewModel.PreviewLake && app.ViewModel.PreviewHeight == 158, "Hover makes room for the illustrated timer");
        app.Alerts.Push("temp", "Priority alert", "", "!", 90, TimeSpan.FromMinutes(1), IslandModule.Controls);
        app.Refresh();
        Check(!app.ViewModel.PreviewLake && app.ViewModel.GenericPreviewVisibility == Visibility.Visible,
            "A priority alert replaces the illustrated preview");
        app.Alerts.Clear();
        app.State.Collapse();
    }

    private static void TestFocusView(AppController app)
    {
        app.State.Open(IslandModule.Timers);
        var panel = new TimersPanel(app);
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Press(panel.FocusAction);
        Layout(panel, 342, 416);
        Check(app.ActiveFocus is { Phase: FocusPhase.Work } && panel.FocusSummary.Visibility == Visibility.Visible
            && panel.TimerComposer.Visibility == Visibility.Collapsed && panel.FocusStop.TranslatePoint(
                new Point(panel.FocusStop.ActualWidth, 0), panel).X <= 342, "Starting focus opens a dedicated view at minimum width");
        Press(panel.FocusAction);
        Check(app.ActiveFocus?.State == TimerState.Paused && panel.FocusLake.Detail.Text.Contains("Paused"), "Pause updates the lake");
        Press(panel.AddFocus);
        Check(app.ActiveFocus?.Remaining > TimeSpan.FromMinutes(25), "The focus view can add a minute while paused");
        Press(panel.FocusAction);
        Press(panel.RestartFocus);
        Check(app.ActiveFocus?.State == TimerState.Running, "Resume and restart keep the focus session running");
        Press(panel.ViewToggle);
        Check(panel.TimerRows.Visibility == Visibility.Visible && panel.Rows.Count == 2, "All timers exposes the existing countdown alongside focus");
        Press(panel.ViewToggle);
        Press(panel.FocusStop);
        Check(app.ActiveFocus is null && panel.TimerComposer.Visibility == Visibility.Visible && panel.Rows.Count == 1,
            "Stopping focus keeps the other timer");
        app.State.Collapse();
    }

    private static void TestWeatherStrip()
    {
        var weather = new WeatherPanel { Visibility = Visibility.Collapsed };
        var host = new Grid();
        host.Children.Add(weather);
        Layout(host, 342, 440);
        weather.DataContext = new
        {
            WeatherHours = Enumerable.Range(0, 24).Select(i => new HourForecast($"Hour {i}", i, Weather.Describe(71), 50)).ToArray(),
            WeatherHoursVisibility = Visibility.Visible
        };
        weather.Visibility = Visibility.Visible;
        Layout(host, 342, 440);
        Layout(host, 342, 440);
        Check(weather.HourScroller.ActualHeight >= 60 && weather.HourScroller.ScrollableWidth > 0,
            "Hourly forecasts loaded in a collapsed tab become visible and scroll horizontally");
    }

    private static void TestClipKeys(AppController app)
    {
        var pin = ClipEntry.ForText("Synthetic pin", null, null, DateTimeOffset.UtcNow);
        var recent = ClipEntry.ForText("Synthetic recent", null, null, DateTimeOffset.UtcNow);
        app.Clips.Add(pin); app.Clips.Pin(pin.Id); app.Clips.Add(recent);
        var panel = new ClipboardPanel(app);
        panel.Refresh(); Layout(panel, 378, 330);
        panel.PinnedList.SelectedIndex = panel.RecentList.SelectedIndex = 0;
        using var source = new HwndSource(new HwndSourceParameters("Kora test") { WindowStyle = 0, Width = 1, Height = 1 });
        void Delete(UIElement origin) => origin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Delete(panel.SearchBox);
        Delete(panel.ClearHistoryButton);
        Check(app.Clips.Get(pin.Id) != null && app.Clips.Get(recent.Id) != null, "Delete in search or on a button leaves selected clips alone");
        Delete((ListBoxItem)panel.RecentList.ItemContainerGenerator.ContainerFromIndex(0));
        Check(app.Clips.Get(pin.Id) != null && app.Clips.Get(recent.Id) == null, "Delete targets the active recent row even with a pin selected");
    }

    private static void TestNotes(AppController app, string folder)
    {
        var settings = Path.Combine(folder, "settings.json");
        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            app.Notes = "Synthetic notes";
            app.SaveNotesAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        var store = new AtomicJsonStore<NotesSnapshot>(Path.Combine(folder, "notes.json"));
        Check(store.Load(() => new("")).Value.Text == app.Notes, "Notes autosave is independent of settings and shelf writes");
    }

    private static void TestSidebar(AppController app)
    {
        var window = new SettingsWindow(app);
        void Arrange() => Layout(window.Root, (int)window.MinWidth, (int)window.MinHeight);
        static SidebarIcon Icon(RadioButton button) => (SidebarIcon)button.Template.FindName("Symbol", button);
        try
        {
            Arrange();
            Check(window.SidebarScroll.ScrollableHeight == 0 && window.NavVoiceDebug.Visibility == Visibility.Collapsed,
                "Standard settings navigation fits at minimum window size");
            window.LandscapeCheck.IsChecked = false;
            Check(window.SelectedLandscape == "Off" && window.LandscapeRow.Visibility == Visibility.Collapsed &&
                window.BrandLake.Visibility == Visibility.Collapsed && window.BrandPill.Visibility == Visibility.Visible,
                "Turning off the landscape restores the plain island mark");
            window.LandscapeCheck.IsChecked = true;
            window.LandscapeSelect.SelectedValue = "Night";
            Check(window.SelectedLandscape == "Night" && window.LandscapeRow.Visibility == Visibility.Visible &&
                window.BrandLake.Visibility == Visibility.Visible && window.BrandLake.Background == IslandLandscape.Artwork(true),
                "The sidebar follows the landscape preview before saving");
            window.NavVoiceGeneral.IsChecked = true;
            Arrange();
            Check(window.VoiceScroller.Visibility == Visibility.Visible && !window.SaveButton.IsDefault &&
                Icon(window.NavVoiceGeneral).Selected && !Icon(window.NavAppearance).Selected,
                "Selecting Voice updates its icon and switches away from the Island form");
            window.ShowPage("AppearanceColors");
            Arrange();
            Check(Icon(window.NavAppearance).Selected && !Icon(window.NavVoiceGeneral).Selected &&
                window.BackButton.Visibility == Visibility.Visible && window.SaveButton.IsDefault,
                "Advanced colors highlights its parent and restores Island keyboard behavior");
            window.NavVoiceDebug.Visibility = Visibility.Visible;
            Arrange();
            Check(window.SidebarScroll.ScrollableHeight == 0, "Debug also fits at minimum window size");
            var rows = Children(window.Sidebar).OfType<RadioButton>().ToArray();
            Check(rows.Length == 10 && rows.All(row => row.Focusable && row.IsTabStop && row.FocusVisualStyle != null &&
                AutomationProperties.GetName(row) == (string)row.Content && !Icon(row).Focusable),
                "All sidebar rows have keyboard focus, accessible labels and decorative icons");
            Check(rows.All(row => VisualTreeHelper.GetDrawing(Icon(row))?.Bounds.IsEmpty == false) &&
                rows.Count(row => Icon(row).Selected) == 1, "Every page including Debug draws an icon and only one is selected");
        }
        finally { window.Close(); }
    }

    private static void Layout(FrameworkElement element, int width, int height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject element)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            yield return child;
            foreach (var descendant in Children(child)) yield return descendant;
        }
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new Exception(description);
        Console.WriteLine("PASS " + description);
        _passed++;
    }
}
