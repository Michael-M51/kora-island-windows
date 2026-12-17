using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KoraIsland.Core;

internal static class LanguagePickerFlow
{
    private static object? Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, args);
    private static object? Get(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target);
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    private static void Capture(FrameworkElement element, string path, double width, double height)
    {
        element.Measure(new Size(width, height)); element.Arrange(new Rect(0, 0, width, height)); element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); png.Save(file);
    }
    public static void Run(Assembly assembly, string profile)
    {
        Directory.CreateDirectory(profile);
        var settings = new AppSettings
        {
            TranslationEnabled = true, TranslationTarget = "en", TranslationAuto = false,
            StartWithWindows = false, ToggleShortcut = "", Hotkeys = new(),
            AudioEnabled = false, MediaEnabled = false, BatteryEnabled = false, DictationEnabled = false,
            DropEnabled = false, CompanionsEnabled = false, ControlsEnabled = false, WeatherEnabled = false,
            MicIndicator = false, ReducedMotion = true, HoverPreview = false, SuppressFullscreen = false
        };
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(settings));
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/KoraIsland;component/Themes/Controls.xaml", UriKind.Relative) });
        assembly.GetType("KoraIsland.App.Services.ThemeManager", true)!.GetMethod("Apply")!.Invoke(null, new object[] { settings });
        Exception? failure = null;
        object? controller = null;
        application.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                controller = Activator.CreateInstance(assembly.GetType("KoraIsland.App.AppController", true)!, application.Dispatcher)!;
                var app = controller;
                var island = (Window)Activator.CreateInstance(assembly.GetType("KoraIsland.App.Views.IslandWindow", true)!,
                    BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { app }, null)!;
                app.GetType().GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, island);
                var targetField = app.GetType().GetField("_liveTarget", BindingFlags.Instance | BindingFlags.NonPublic)!;
                targetField.SetValue(app, new IntPtr(1234));
                LiveTranslation? Live() => (LiveTranslation?)Get(app, "Live");
                Task Change(string code) => ((Task)Invoke(app, "ChangeLiveTargetAsync", code)!).WaitAsync(TimeSpan.FromSeconds(45));
                void Seed(string original, string target = "en") => Invoke(app, "ShowLive",
                    LiveTranslation.Start(original, "en", target).Finish(original, TranslationQuality.Good), "");
                var search = (TextBox)island.FindName("LiveLanguageSearch");
                var list = (ListBox)island.FindName("LiveLanguageList");
                var popup = (Popup)island.FindName("LiveLanguagePopup");
                var menu = (Border)island.FindName("LiveLanguageMenu");
                var button = (Button)island.FindName("LiveLanguageButton");
                const string original = "Please reply to this email before Friday.";
                Seed(original);
                var state = (IslandState)Get(app, "State")!;
                Invoke(app, "SetFullscreenSuppressed", true);
                Check(state.Mode == IslandMode.Peek, "entering fullscreen tucks the existing translation away");
                Invoke(app, "SetFullscreenSuppressed", false);
                Check(state.Mode == IslandMode.Preview, "leaving fullscreen restores the active translation card");
                Check(button.IsEnabled, "captured selection enables the picker");
                Invoke(island, "FilterLiveLanguages");
                Check(list.Items.Count == 20 && ((TranslationLanguage)list.SelectedItem).Code == "en", "menu offers all twenty languages and marks the current target");
                search.Text = "span";
                Check(list.Items.Count == 1 && ((TranslationLanguage)list.Items[0]).Code == "es", "search finds an English language name");
                search.Text = "日本";
                Check(list.Items.Count == 1 && ((TranslationLanguage)list.Items[0]).Code == "ja", "search finds a native language name");
                search.Text = "zh-Hant";
                Check(list.Items.Count == 1 && ((TranslationLanguage)list.Items[0]).Code == "zh-Hant", "search distinguishes Chinese variants by code");
                search.Text = "no-such-language";
                Check(list.Items.Count == 0 && ((TextBlock)island.FindName("LiveLanguageEmpty")).Visibility == Visibility.Visible, "unmatched search displays an empty state");
                search.Text = "";
                Check(list.Items.Count == 20, "clearing search restores the languages");

                await Change("es");
                Check(Live() is { Status: TranslationStatus.Done, Target: "es", Original: original } && Live()!.Text.Contains("viernes", StringComparison.OrdinalIgnoreCase), "real model retranslates the captured English text into Spanish");
                Console.WriteLine("SPANISH " + Live()!.Text);
                var saved = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(profile, "settings.json")))!;
                Check(saved.TranslationTarget == "es" && !saved.TranslationAuto && !saved.StartWithWindows, "target is saved without changing other settings");
                Check((IntPtr)targetField.GetValue(app)! == new IntPtr(1234), "changing language preserves the original Replace destination");
                var first = Change("ja");
                var second = Change("fr");
                await Task.WhenAll(first, second);
                Check(Live() is { Status: TranslationStatus.Done, Target: "fr", Original: original } && Live()!.Text.Contains("vendredi", StringComparison.OrdinalIgnoreCase), "rapid language changes finish in the most recently selected language");
                await Change("en");
                Check(Live() is { Status: TranslationStatus.Failed, Original: original, Target: "en" } && Live()!.Error.Contains("already"), "choosing the source language retains text and explains why it was skipped");
                search.Text = "日本";
                Invoke(island, "ChooseLiveLanguage");
                var until = DateTime.UtcNow.AddSeconds(45);
                while (Live() is { Status: TranslationStatus.Working } && DateTime.UtcNow < until) await Task.Delay(50);
                Check(Live() is { Status: TranslationStatus.Done, Target: "ja", Original: original }, "menu selection recovers from the source-language message and translates into Japanese");
                Console.WriteLine("JAPANESE " + Live()!.Text);

                Seed(original, "zh-Hant");
                await Task.Delay(80);
                Invoke(island, "RenderMode");
                Capture((FrameworkElement)island.Content, Path.Combine(profile, "translation-card.png"), island.Width, island.Height);
                Check(button.ActualWidth > 40 && button.ActualWidth <= 156 && button.ActualHeight >= 30, "long language names fit a usable compact control");
                var copy = (Button)island.FindName("LiveCopyButton");
                var replace = (Button)island.FindName("LiveReplaceButton");
                Check(copy.Visibility == Visibility.Visible && copy.ActualWidth >= 40 && replace.ActualWidth >= 50
                    && replace.TranslatePoint(new Point(replace.ActualWidth, 0), (UIElement)island.Content).X <= island.Width,
                    "Copy and Replace remain visible beside the language picker");
                // Render the real menu independently so verification never opens or focuses a desktop window.
                popup.Child = null;
                var host = new Border { Child = menu };
                search.Text = "";
                Capture(host, Path.Combine(profile, "language-menu.png"), 280, 310);
                search.Text = "no-such-language";
                Capture(host, Path.Combine(profile, "language-menu-empty.png"), 280, 88);
                host.Child = null; popup.Child = menu;
                Invoke(app, "ShowLive", LiveTranslation.Start("", "", "en"), "Reading the selection…");
                Check(!button.IsEnabled, "picker waits until original text has been captured");
                Invoke(app, "DismissLive");
                await Change("de");
                Check(Live() is null, "late target changes cannot revive a dismissed card");
                Check(!application.Windows.Cast<Window>().Any(window => window.IsVisible), "language verification opens no desktop windows");
                Console.WriteLine("Translation language picker checks passed against " + assembly.Location);
            }
            catch (Exception e) { failure = e; Console.Error.WriteLine(e); }
            finally { (controller as IDisposable)?.Dispose(); application.Shutdown(); }
        });
        application.Run();
        if (failure is not null) throw failure;
    }
}
