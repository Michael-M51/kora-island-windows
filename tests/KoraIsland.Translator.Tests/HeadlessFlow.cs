using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KoraIsland.Core;

internal static class HeadlessFlow
{
    private static object? Invoke(object target, string method, params object?[] args)
    {
        try { return target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
    }
    private static object? Get(object target, string property) => target.GetType().GetProperty(property)!.GetValue(target);
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    private static async Task Until(Func<bool> ready, string name)
    {
        var until = DateTime.UtcNow.AddSeconds(45);
        while (!ready() && DateTime.UtcNow < until) await Task.Delay(50);
        Check(ready(), name);
    }
    public static void Run(Assembly assembly, string profile)
    {
        Directory.CreateDirectory(profile);
        var settings = new AppSettings
        {
            TranslationEnabled = true, ClipboardEnabled = true, TranslationAuto = false, TranslationTarget = "en",
            ToggleShortcut = "", Hotkeys = new() { [LiveTranslation.ShortcutAction] = "Ctrl+Alt+F10" },
            StartWithWindows = false, AudioEnabled = false, MediaEnabled = false, BatteryEnabled = false,
            DictationEnabled = false, DropEnabled = false, CompanionsEnabled = false, ControlsEnabled = false,
            WeatherEnabled = false, MicIndicator = false, ReducedMotion = true
        };
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(settings));
        // Load published resources without running App.OnStartup, creating windows, or registering shortcuts.
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/KoraIsland;component/Themes/Controls.xaml", UriKind.Relative)
        });
        assembly.GetType("KoraIsland.App.Services.ThemeManager", true)!.GetMethod("Apply")!.Invoke(null, new object[] { settings });
        object? controller = null;
        Exception? failure = null;
        application.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                controller = Activator.CreateInstance(assembly.GetType("KoraIsland.App.AppController", true)!, application.Dispatcher)!;
                var app = controller;
                Check(application.Windows.Count == 0, "headless controller creates no desktop windows");
                Check((bool)Get(app, "TranslatorReady")!, "published controller uses installed review package");
                var clips = (ClipStore)Get(app, "Clips")!;
                ClipTranslation? Translation(ClipEntry clip) => (ClipTranslation?)Invoke(app, "TranslationFor", clip.Id);
                ClipEntry Add(string text)
                {
                    var clip = ClipEntry.ForText(text, null, null, DateTimeOffset.UtcNow);
                    clips.Add(clip);
                    return clip;
                }
                void Apply(AppSettings next)
                {
                    var old = (AppSettings)Get(app, "Settings")!;
                    app.GetType().GetProperty("Settings")!.SetValue(app, next);
                    Invoke(app, "ApplyTranslatorSettings", old);
                }
                var manual = Add("Votre colis a été remis au point relais.");
                Invoke(app, "TranslateClip", manual.Id);
                await Until(() => Translation(manual) is { Status: TranslationStatus.Done }, "manual clip translation completes through published controller");
                Console.WriteLine("MANUAL " + Translation(manual)!.Text);
                var auto = Add("请于周五前回复这封邮件。");
                Invoke(app, "OnTextClipCaptured", auto);
                Check(Translation(auto) is null && !((AppSettings)Get(app, "Settings")!).TranslationAuto, "automatic translation starts off and leaves captured text alone");
                Apply(settings with { TranslationAuto = true });
                var detector = app.GetType().GetField("_languageDetector", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app)!;
                var guess = (LanguageGuess?)Invoke(detector, "Detect", auto.Text!);
                Console.WriteLine($"DETECTION {guess?.Code} {guess?.Probability:F3}");
                Check(TranslationGate.Check(auto.Text!, guess, TranslationLanguages.Find("en")!) == TranslationSkip.None, "published detector accepts Chinese prose");
                Invoke(app, "OnTextClipCaptured", auto);
                await Until(() => Translation(auto) is { Status: TranslationStatus.Done }, "opt-in foreign clip translation completes through published controller");
                Console.WriteLine("AUTO " + Translation(auto)!.Text);
                foreach (var text in new[] { "https://example.com", "hT9#kq2!Zx", "Thank you for your help today." })
                {
                    var skipped = Add(text);
                    Invoke(app, "OnTextClipCaptured", skipped);
                    Check(Translation(skipped) is null, "automatic gate skips " + text);
                }
                var running = Add(string.Concat(System.Linq.Enumerable.Repeat("Die Lieferung verzögert sich um zwei Werktage. ", 60)));
                Invoke(app, "TranslateClip", running.Id);
                Check(Translation(running) is { Status: TranslationStatus.Working }, "long manual clip starts a cancellable request");
                Apply(settings with { TranslationEnabled = false });
                await Until(() => !(bool)app.GetType().GetField("_translationRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app)!, "disabling translation cancels active clip work");
                Check(Translation(running) is null && Translation(auto) is null, "disable clears in-memory translations");
                Apply(settings with { TranslationAuto = true });
                var afterCancel = Add("Die Lieferung verzögert sich um zwei Werktage.");
                Invoke(app, "TranslateClip", afterCancel.Id);
                await Until(() => Translation(afterCancel) is { Status: TranslationStatus.Done }, "translation works after disable and re-enable");
                clips.Remove(afterCancel.Id); Invoke(app, "PruneTranslations");
                Check(Translation(afterCancel) is null, "removed clip releases its translation");
                Check(application.Windows.Count == 0, "controller checks finish without desktop windows");
                Console.WriteLine("Headless translator controller checks passed against " + assembly.Location);
            }
            catch (Exception error) { failure = error; Console.Error.WriteLine(error); }
            finally
            {
                if (controller is IDisposable disposable) disposable.Dispose();
                application.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        });
        Dispatcher.Run();
        if (failure is not null) throw failure;
    }
}
