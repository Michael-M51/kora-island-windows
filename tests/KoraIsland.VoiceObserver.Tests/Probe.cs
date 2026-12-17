using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace KoraIsland.VoiceObserver.Tests;

internal static class Probe
{
    public static async Task<int> Run()
    {
        Console.WriteLine("Focus a simple text field within 5 seconds. The probe uses a fixed test sentence and never prints editor text.");
        await Task.Delay(5000);
        var hwnd = Native.GetForegroundWindow(); Native.GetWindowThreadProcessId(hwnd, out int pid);
        try
        {
            using var process = Process.GetProcessById(pid);
            using var client = new Client(); await client.Hello();
            var timer = Stopwatch.StartNew();
            await client.PrepareTarget(hwnd, pid, (ulong)process.StartTime.ToUniversalTime().ToFileTimeUtc(), Program.Original);
            var prepared = await client.Read();
            Console.WriteLine($"prepare={(Program.Ok(prepared) ? "ok" : Program.Reason(prepared))} ms={timer.ElapsedMilliseconds}");
            if (!Program.Ok(prepared)) return 1;
            Console.WriteLine("[Enter] I pasted the test sentence documented in VOICE_LEARNING_VERIFICATION.md");
            if (!await Enter()) return 1;
            await client.Send("dispatching", 1); var inserted = await client.Read();
            Console.WriteLine("insertion=" + (Program.Ok(inserted) ? "ok" : Program.Reason(inserted)));
            if (!Program.Ok(inserted)) return 1;
            Console.WriteLine("[Enter] I corrected one word");
            if (!await Enter()) return 1;
            await client.Send("finish", 1); var final = await client.Read();
            Console.WriteLine("finish=" + Program.Type(final) + " reason=" + Program.Reason(final));
            return 0;
        }
        catch { Console.WriteLine("probe_failed"); return 1; }
    }
    private static async Task<bool> Enter()
    {
        var input = Task.Run(Console.ReadLine);
        return await Task.WhenAny(input, Task.Delay(25000)) == input && await input is not null;
    }
}
