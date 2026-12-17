using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

// Runs the services from the specified published assembly, against disposable Island data.
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
if (args.Length is < 2 or > 3) throw new ArgumentException("Pass the publish directory and a disposable profile directory, optionally headless, idle, or ui.");
if (args.Length == 3 && args[2] is not ("headless" or "idle" or "lifetime" or "ui" or "editor" or "languages")) throw new ArgumentException("Unknown verification mode.");
var publish = Path.GetFullPath(args[0]);
var profile = Path.GetFullPath(args[1]);
var normalProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kora", "Island");
if (Path.TrimEndingDirectorySeparator(profile).Equals(normalProfile, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Verification requires a disposable profile, not the normal Island data folder.");
Environment.SetEnvironmentVariable("KORA_ISLAND_DATA_DIR", profile);
if (args.Length == 3 && args[2] == "editor")
{
    var editorThread = new Thread(() => EditorFixture.Run(profile));
    editorThread.SetApartmentState(ApartmentState.STA);
    editorThread.Start();
    if (!editorThread.Join(TimeSpan.FromMinutes(4))) throw new TimeoutException("Editor fixture exceeded four minutes.");
    return;
}
AssemblyLoadContext.Default.Resolving += (_, name) =>
    File.Exists(Path.Combine(publish, name.Name + ".dll"))
        ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(publish, name.Name + ".dll")) : null;
var app = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(publish, "KoraIsland.dll"));
if (args.Length == 3 && args[2] is "ui" or "headless" or "languages")
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            if (args[2] == "headless") HeadlessFlow.Run(app, profile);
            else if (args[2] == "languages") LanguagePickerFlow.Run(app, profile);
            else UiFlow.Run(app, profile);
        }
        catch (Exception error) { failure = error; }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    if (!thread.Join(TimeSpan.FromMinutes(4))) throw new TimeoutException("WPF flow exceeded four minutes.");
    if (failure is not null) throw failure;
    return;
}
Type Service(string name) => app.GetType("KoraIsland.App.Services." + name, throwOnError: true)!;
var packageType = Service("TranslatorPackage");
var serverType = Service("TranslatorServer");
var folder = Path.Combine(profile, "translator");
var package = Activator.CreateInstance(packageType, folder)!;
object? Call(object target, string method, params object?[] values)
{
    try { return target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, values); }
    catch (TargetInvocationException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
}
object? Get(object target, string property) => target.GetType().GetProperty(property)!.GetValue(target);
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
}
async Task<object?> Complete(object server, string text, string from = "es", string into = "en", CancellationToken cancel = default, Action<string>? stream = null)
{
    var task = (Task)Call(server, "CompleteAsync", TranslationPrompt.Build(text, TranslationLanguages.Find(from), TranslationLanguages.Find(into)!), TranslationGate.MaxReplyTokens(text), cancel, stream)!;
    await task.WaitAsync(TimeSpan.FromSeconds(90));
    return task.GetType().GetProperty("Result")!.GetValue(task);
}
var model = packageType.GetField("Model")!.GetValue(null)!;
var modelSize = (long)Get(model, "Size")!;
Check((string)packageType.GetField("Version")!.GetValue(null)! == "3", "published package version 3");
Check((string)Get(model, "Url")! == "https://huggingface.co/IndexTeam/Index-Translate-2B-GGUF/resolve/449c9e6457b3632d328c6cbb78ae8e8e0c8059a5/Index-Translate-2B.Q4_K_M.gguf", "published publisher model pin");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
var progressType = Service("TranslatorProgress");
object Progress(Action<object> report) => typeof(ProgressFactory).GetMethod("Create")!.MakeGenericMethod(progressType).Invoke(null, new object[] { report })!;
async Task Install(object progress, CancellationToken token) => await ((Task)Call(package, "InstallAsync", progress, token)!).WaitAsync(TimeSpan.FromMinutes(10));
if (!(bool)Get(package, "Installed")!)
{
    using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
    var partialPath = Path.Combine(folder, "model.gguf.partial");
    var cancelProgress = Progress(p =>
    {
        if ((string)Get(p, "Stage")! == "translation model" && (long)Get(p, "Done")! > 32 * 1024 * 1024) interrupted.Cancel();
    });
    try { await Install(cancelProgress, interrupted.Token); throw new Exception("Download did not cancel."); }
    catch (OperationCanceledException) { }
    Check(File.Exists(partialPath) && new FileInfo(partialPath).Length > 0, "interrupted download retains partial");
    Check(!(bool)Get(package, "Installed")!, "partial package stays unavailable");
    long resumeAt = new FileInfo(partialPath).Length;
    long firstProgress = 0;
    await Install(Progress(p =>
    {
        if ((string)Get(p, "Stage")! == "translation model" && firstProgress == 0) firstProgress = (long)Get(p, "Done")!;
    }), deadline.Token);
    var runtime = packageType.GetField("Runtime")!.GetValue(null)!;
    Check(firstProgress - (long)Get(runtime, "Size")! >= resumeAt, "download resumes and checksum install succeeds");
}
Check((bool)Get(package, "Installed")! && new FileInfo(Path.Combine(folder, "model.gguf")).Length == modelSize, "verified CPU package installed");
var server = Activator.CreateInstance(serverType, package)!;
try
{
    if (args.Length == 3 && args[2] is "idle" or "lifetime")
    {
        await Complete(server, "¿Me pasas la sal, por favor?");
        var child = (Process)serverType.GetField("_process", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(server)!;
        int wallIdlePid = child.Id;
        Console.WriteLine("SERVER_PID " + wallIdlePid);
        if (args[2] == "lifetime")
        {
            await Task.Delay(TimeSpan.FromSeconds(60), deadline.Token);
            return;
        }
        var idleWatch = Stopwatch.StartNew();
        while ((bool)Get(server, "Running")! && idleWatch.Elapsed < TimeSpan.FromSeconds(630)) await Task.Delay(1000, deadline.Token);
        Check(!(bool)Get(server, "Running")! && idleWatch.Elapsed >= TimeSpan.FromSeconds(590), "real ten-minute idle wait releases server");
        Check(!Process.GetProcessesByName("llama-server").Any(p => p.Id == wallIdlePid), "idle shutdown leaves no server process");
        Console.WriteLine($"IDLE elapsed={idleWatch.Elapsed.TotalSeconds:F1}s");
        return;
    }
    using (var coldCancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(1)))
    {
        try { await Complete(server, "¿Me pasas la sal, por favor?", cancel: coldCancel.Token); throw new Exception("Cold start did not cancel."); }
        catch (OperationCanceledException) { }
    }
    Check(!(bool)Get(server, "Running")!, "cancelled cold start leaves no server");
    var snippets = new[] {
        ("es", "¿Me pasas la sal, por favor?"),
        ("de", "Kannst du mir bitte kurz Bescheid geben, wenn du da bist?"),
        ("ja", "お疲れ様です。資料を共有します。明日の会議は10時からです。"),
        ("fr", "Votre colis a été remis au point relais. Vous pouvez le récupérer pendant 14 jours avec une pièce d'identité et le code reçu par SMS.")
    };
    foreach (var (from, text) in snippets)
    {
        var watch = Stopwatch.StartNew();
        double? first = null;
        var reply = (await Complete(server, text, from, stream: _ => first ??= watch.Elapsed.TotalSeconds))!;
        string translated = (string)Get(reply, "Text")!;
        Check(translated.Length > 0 && !translated.Contains("<think>") && !(bool)Get(reply, "Truncated")!, from + " produces a complete streamed translation without thinking");
        Check(((IReadOnlyList<double>)Get(reply, "Logprobs")!).Count > 0, from + " supplies confidence data");
        Console.WriteLine($"TIMING {from} first={first:F2}s done={watch.Elapsed.TotalSeconds:F2}s | {translated.Trim()}");
    }
    var process = (Process)serverType.GetField("_process", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(server)!;
    var info = process.StartInfo;
    Check(info.ArgumentList.Contains("none") && info.ArgumentList.Contains("off") && info.ArgumentList.Contains("--reasoning-budget"), "CPU-only process, reasoning off, zero reasoning budget");
    using (var interrupted = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
    {
        try { await Complete(server, string.Concat(Enumerable.Repeat("Bonjour, la réunion sera demain à dix heures. ", 60)), "fr", cancel: interrupted.Token); throw new Exception("Request did not cancel."); }
        catch (OperationCanceledException) { }
    }
    await Complete(server, "Die Lieferung verzögert sich um zwei Werktage.", "de");
    Check((bool)Get(server, "Running")!, "request cancellation permits the next translation");
    foreach (var into in new[] { "es", "ja", "zh-Hans", "zh-Hant" })
    {
        var reply = (await Complete(server, "Please reply to this email before Friday.", "en", into))!;
        Check(((string)Get(reply, "Text")!).Length > 0 && !(bool)Get(reply, "Truncated")!, "target " + into);
        Console.WriteLine("TARGET " + into + " | " + ((string)Get(reply, "Text")!).Trim());
    }
    Check((TimeSpan)serverType.GetField("IdleTime")!.GetValue(null)! == TimeSpan.FromMinutes(10), "production idle timeout is ten minutes");
    // Exercise the real idle callback now; the ten-minute wall-clock run is recorded separately.
    int idlePid = process.Id;
    await ((Task)Call(server, "StopWhenIdleAsync")!).WaitAsync(TimeSpan.FromSeconds(10));
    Check(!(bool)Get(server, "Running")! && !Process.GetProcessesByName("llama-server").Any(p => p.Id == idlePid), "idle callback releases server process");
    await Complete(server, "¿Me pasas la sal, por favor?");
    process = (Process)serverType.GetField("_process", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(server)!;
    int pid = process.Id;
    ((IDisposable)server).Dispose();
    Check(!Process.GetProcessesByName("llama-server").Any(p => p.Id == pid), "disposing translator releases its process");
}
finally { ((IDisposable)server).Dispose(); }
var lifetimeStart = new ProcessStartInfo(Environment.ProcessPath!)
{
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
};
foreach (var value in new[] { publish, profile, "lifetime" }) lifetimeStart.ArgumentList.Add(value);
using (var lifetime = Process.Start(lifetimeStart)!)
{
    int childPid = 0;
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (childPid == 0)
        {
            var line = await lifetime.StandardOutput.ReadLineAsync(timeout.Token);
            if (line is null) throw new Exception("Lifetime helper exited before starting the translator.");
            if (line.StartsWith("SERVER_PID ")) childPid = int.Parse(line[11..]);
        }
        // Kill only the parent; the production kill-on-close job must terminate llama-server.
        lifetime.Kill();
        await lifetime.WaitForExitAsync(timeout.Token);
        var until = Stopwatch.StartNew();
        while (Process.GetProcessesByName("llama-server").Any(p => p.Id == childPid) && until.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(50);
        Check(!Process.GetProcessesByName("llama-server").Any(p => p.Id == childPid), "abrupt parent exit releases server through job object");
    }
    finally
    {
        if (!lifetime.HasExited) { lifetime.Kill(true); lifetime.WaitForExit(5000); }
        if (childPid != 0)
        {
            try { using var orphan = Process.GetProcessById(childPid); if (!orphan.HasExited) orphan.Kill(); }
            catch (ArgumentException) { }
        }
    }
}
// Copying avoids removing the main review model so the app flow can use this same verified package.
var removalFolder = Path.Combine(profile, "remove-fixture");
Directory.CreateDirectory(Path.Combine(removalFolder, "runtime"));
File.WriteAllText(Path.Combine(removalFolder, "runtime", "llama-server.exe"), "fixture");
File.WriteAllText(Path.Combine(removalFolder, "model.gguf"), "fixture");
File.WriteAllText(Path.Combine(removalFolder, "installed.txt"), "3");
var removal = Activator.CreateInstance(packageType, removalFolder)!;
Call(removal, "MarkRemoved");
Check(!(bool)Get(removal, "Installed")!, "remove invalidates package immediately");
Call(removal, "Remove");
Check(!Directory.Exists(removalFolder), "remove deletes only the fixture download folder");
Console.WriteLine("Translator service checks passed against " + publish);

public static class ProgressFactory
{
    public static object Create<T>(Action<object> report) => new DirectProgress<T>(report);
    private sealed class DirectProgress<T>(Action<object> report) : IProgress<T>
    {
        public void Report(T value) => report(value!);
    }
}
