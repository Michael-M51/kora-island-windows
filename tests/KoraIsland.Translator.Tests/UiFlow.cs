using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KoraIsland.Core;

internal static class UiFlow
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
    private static void Capture(Window window, string path)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        double width = content.ActualWidth, height = content.ActualHeight;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, width, height), Viewport = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height));
        bitmap.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); png.Save(file);
    }
    private static DataObject FixtureClipboard()
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Translator acceptance clipboard sentinel");
        data.SetData(DataFormats.Html, "<b>Translator acceptance clipboard sentinel</b>");
        data.SetData(DataFormats.Rtf, "{\\rtf1 Translator acceptance clipboard sentinel}");
        data.SetData("KoraIsland.Replay", "1");
        data.SetData("Kora.Translator.Test", new MemoryStream(new byte[] { 1, 2, 3, 4 }));
        return data;
    }
    public static void Run(Assembly assembly, string profile)
    {
        var reader = assembly.GetType("KoraIsland.App.Services.ClipboardReader", true)!;
        var original = (DataObject?)reader.GetMethod("Snapshot")!.Invoke(null, null)
            ?? throw new Exception("Clipboard could not be preserved; desktop flow did not run.");
        var application = (Application)Activator.CreateInstance(assembly.GetType("KoraIsland.App.App", true)!)!;
        Invoke(application, "InitializeComponent");
        Exception? failure = null;
        bool clipboardRestored = false;
        void RestoreClipboard()
        {
            Clipboard.SetDataObject(original, true);
            clipboardRestored = true;
        }
        Window? editor = null;
        Process? externalEditor = null;
        application.Startup += (_, _) => application.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                object? controller = null;
                await Until(() => (controller = application.GetType().GetField("_controller", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(application)) is not null && application.MainWindow is { IsLoaded: true }, "published WPF app startup");
                var app = controller!;
                var island = application.MainWindow;
                var clips = (ClipStore)Get(app, "Clips")!;
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { Path.GetDirectoryName(assembly.Location)!, profile, "editor" }) start.ArgumentList.Add(arg);
                externalEditor = Process.Start(start)!;
                using var pipe = new NamedPipeClientStream(".", EditorFixture.PipeName(profile), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(10000);
                using var remoteReader = new StreamReader(pipe);
                using var remoteWriter = new StreamWriter(pipe) { AutoFlush = true };
                async Task<EditorFixture.State> Remote(EditorFixture.Command command)
                {
                    await remoteWriter.WriteLineAsync(JsonSerializer.Serialize(command));
                    return JsonSerializer.Deserialize<EditorFixture.State>((await remoteReader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!)!;
                }
                async Task Select(string text, bool shortcut = false)
                {
                    var state = await Remote(new(text));
                    FocusTarget(new IntPtr(state.Handle));
                    await Task.Delay(120);
                    File.WriteAllText(Path.Combine(profile, "ui-stage.json"), JsonSerializer.Serialize(new { Stage = "selection", Pid = externalEditor.Id, state.Handle }));
                    await Until(() => GetForegroundWindow() == new IntPtr(state.Handle), "fixture is foreground before reading selection");
                    if (shortcut)
                    {
                        Check((string)Get(app, "TranslateShortcut")! == "Ctrl+Alt+F10", "isolated review shortcut configured");
                        var paste = assembly.GetType("KoraIsland.App.Services.PasteService", true)!;
                        var inputType = paste.GetNestedType("Input", BindingFlags.NonPublic)!;
                        var key = paste.GetMethod("Key", BindingFlags.Static | BindingFlags.NonPublic)!;
                        var send = paste.GetMethod("SendInput", BindingFlags.Static | BindingFlags.NonPublic)!;
                        var sequence = new[] { ((ushort)0x11, false), ((ushort)0x12, false), ((ushort)0x79, false), ((ushort)0x79, true), ((ushort)0x12, true), ((ushort)0x11, true) };
                        var inputs = Array.CreateInstance(inputType, sequence.Length);
                        for (int i = 0; i < sequence.Length; i++) inputs.SetValue(key.Invoke(null, new object[] { sequence[i].Item1, sequence[i].Item2 }), i);
                        Check((uint)send.Invoke(null, new object[] { (uint)sequence.Length, inputs, Marshal.SizeOf(inputType) })! == sequence.Length, "native review shortcut delivered");
                        await Until(() => Live() is { Status: TranslationStatus.Done }, "registered shortcut produces a completed translation card");
                    }
                    else await (Task)Invoke(app, "TranslateSelectionAsync")!;
                }
                LiveTranslation? Live() => (LiveTranslation?)Get(app, "Live");
                Clipboard.SetDataObject(FixtureClipboard(), true);
                await Select("Die Lieferung verzögert sich um zwei Werktage.", shortcut: true);
                Check(Live() is { Status: TranslationStatus.Done, Original: "Die Lieferung verzögert sich um zwei Werktage." } && Live()!.Text.Contains("two", StringComparison.OrdinalIgnoreCase), "selected text translates into a completed live card");
                Check(Clipboard.GetText() == "Translator acceptance clipboard sentinel", "UI Automation leaves clipboard unchanged");
                Capture(island, Path.Combine(profile, "selection-card.png"));
                string translated = Live()!.Text;
                Invoke(app, "CopyLive");
                Check(Clipboard.GetText() == translated && Clipboard.GetDataObject()!.GetDataPresent("KoraIsland.Replay") && Live() is null, "Copy puts translation on clipboard and dismisses card");
                await Select("Votre colis a été remis au point relais.");
                Check(Live() is { Status: TranslationStatus.Done }, "replacement translation finishes before paste");
                translated = Live()!.Text;
                var replaceTarget = (IntPtr)app.GetType().GetField("_liveTarget", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app)!;
                FocusTarget(replaceTarget);
                File.WriteAllText(Path.Combine(profile, "ui-stage.json"), JsonSerializer.Serialize(new { Stage = "replace", Pid = externalEditor.Id, Handle = replaceTarget.ToInt64() }));
                await Until(() => GetForegroundWindow() == replaceTarget, "fixture is foreground before Replace");
                await (Task)Invoke(app, "ReplaceWithLiveAsync")!;
                await Task.Delay(150);
                var pasted = await Remote(new());
                if (pasted.Text.TrimEnd() != translated)
                    Console.WriteLine($"REPLACE diagnostic target={replaceTarget} foreground={GetForegroundWindow()} editor={pasted.Handle} clipboardMatches={Clipboard.GetText() == translated} actual={JsonSerializer.Serialize(pasted.Text)} selected={JsonSerializer.Serialize(pasted.Selection)}");
                Check(pasted.Text.TrimEnd() == translated, "Replace pastes over the selected text in another process");
                await Select("Please send the documents before tomorrow.");
                Check(Live() is { Status: TranslationStatus.Failed } && Live()!.Error.Contains("already in English"), "same-language selection explains why it was skipped");
                await Select(new string('a', 7000));
                Check(Live() is { Status: TranslationStatus.Failed } && Live()!.Error.Contains("too long"), "oversized selection fails clearly");
                await Remote(new("No selection here", Select: false)); await Task.Delay(100);
                await (Task)Invoke(app, "TranslateSelectionAsync")!;
                Check(Live() is { Status: TranslationStatus.Failed } && Live()!.Error.Contains("Select some text first"), "empty selection requests selected text");
                Invoke(app, "DismissLive");
                var fallback = new NoSelectionPatternTextBox { Text = "Die Lieferung verzögert sich um zwei Werktage.", FontSize = 18, Margin = new Thickness(18), Style = null };
                editor = new Window { Title = "Kora translator acceptance", Content = fallback, Width = 550, Height = 230, Left = 120, Top = 380, Topmost = true };
                editor.Show(); editor.Activate(); fallback.Focus(); fallback.SelectAll();
                var editorHandle = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                fallback.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
                    var copied = new DataObject(DataFormats.UnicodeText, fallback.SelectedText);
                    copied.SetData("KoraIsland.Replay", "1");
                    Clipboard.SetDataObject(copied, true); e.Handled = true;
                };
                Clipboard.SetDataObject(FixtureClipboard(), true);
                int before = clips.Recent.Count;
                await Task.Delay(120);
                FocusTarget(editorHandle); fallback.Focus(); fallback.SelectAll();
                await (Task)Invoke(app, "TranslateSelectionAsync")!;
                Check(Live() is { Status: TranslationStatus.Done }, "unsupported UI Automation selection uses Ctrl+C fallback");
                var restored = Clipboard.GetDataObject()!;
                Check(Clipboard.GetText() == "Translator acceptance clipboard sentinel" && restored.GetDataPresent(DataFormats.Html) && restored.GetDataPresent(DataFormats.Rtf) && restored.GetDataPresent("Kora.Translator.Test"), "fallback restores text, HTML, RTF and private clipboard formats");
                Check(restored.GetData(DataFormats.Html) as string == "<b>Translator acceptance clipboard sentinel</b>"
                    && restored.GetData(DataFormats.Rtf) as string == "{\\rtf1 Translator acceptance clipboard sentinel}"
                    && restored.GetData("Kora.Translator.Test") is MemoryStream privateBytes && privateBytes.ToArray().SequenceEqual(new byte[] { 1, 2, 3, 4 }),
                    "fallback preserves rich text and private format values");
                Check(clips.Recent.Count == before, "fallback adds no clipboard history entries");
                Invoke(app, "DismissLive");
                var clip = ClipEntry.ForText("Votre colis a été remis au point relais.", null, null, DateTimeOffset.UtcNow);
                clips.Add(clip);
                Invoke(app, "TranslateClip", clip.Id);
                await Until(() => Invoke(app, "TranslationFor", clip.Id) is ClipTranslation { Status: TranslationStatus.Done }, "manual clip translation completes");
                Invoke(app, "CopyTranslation", clip.Id);
                Check(Clipboard.GetText() == ((ClipTranslation)Invoke(app, "TranslationFor", clip.Id)!).Text, "clip Copy puts the result on the clipboard");
                Invoke(app, "Open", IslandModule.Clipboard, false);
                await Task.Delay(250); Capture(island, Path.Combine(profile, "clipboard-translations.png"));
                var settingsType = assembly.GetType("KoraIsland.App.Views.SettingsWindow", true)!;
                var settings = (Window)Activator.CreateInstance(settingsType, BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { app }, null)!;
                settings.ShowActivated = false;
                settings.Show(); Invoke(settings, "ShowPage", "Translation");
                await Task.Delay(250); Capture(settings, Path.Combine(profile, "translation-settings.png")); settings.Close();
                Console.WriteLine("WPF translator flow passed against " + assembly.Location);
                RestoreClipboard();
                editor?.Close(); editor = null;
                await (Task)Invoke(app, "ExitAsync")!;
            }
            catch (Exception error)
            {
                failure = error;
                Console.Error.WriteLine(error);
                RestoreClipboard();
                application.Shutdown(1);
            }
        });
        try { application.Run(); }
        finally
        {
            editor?.Close();
            if (externalEditor is { HasExited: false }) { externalEditor.Kill(true); externalEditor.WaitForExit(5000); }
            externalEditor?.Dispose();
            if (!clipboardRestored) RestoreClipboard();
        }
        if (failure is not null) throw failure;
    }
    private sealed class NoSelectionPatternTextBox : TextBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    private static void FocusTarget(IntPtr handle)
    {
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint currentThread = GetCurrentThreadId();
        bool attached = foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
        try { SetForegroundWindow(handle); }
        finally { if (attached) AttachThreadInput(currentThread, foregroundThread, false); }
    }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint current, uint other, bool attach);
}
