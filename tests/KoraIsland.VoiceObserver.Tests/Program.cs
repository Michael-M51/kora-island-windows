using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KoraIsland.VoiceObserver.Tests;

internal static class Program
{
    internal const string Original = "I met Corra today";
    internal static void Check(bool ok, string code) { if (!ok) throw new ScenarioFailure(code); }
    internal static bool Ok(JsonElement reply) => reply.TryGetProperty("ok", out var ok) && ok.GetBoolean();
    internal static string Type(JsonElement reply) => reply.GetProperty("t").GetString()!;
    internal static string Reason(JsonElement reply) => reply.TryGetProperty("reason", out var value) ? value.GetString() ?? "none" : "none";
    internal static string FailureCode(Exception error) => error is ScenarioFailure ? error.Message : "scenario_failed";

    [MTAThread]
    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("probe")) return await Probe.Run();
        if (args.Contains("wait-for-focus")) Fixture.FocusWaitMs = 30000;
        var tests = new List<(string Id, Func<Task> Run)>
        {
            ("S1", () => Happy(false, false)), ("S2", () => Happy(false, true)),
            ("S3", Undo), ("S4", () => Happy(true, true)),
            ("S5", () => NoInsertion(false)), ("S6", () => NoInsertion(true)),
            ("S7", OutsideEdit), ("S8", FocusMoves),
            ("S9", () => Refused("password", password: true)),
            ("S10", () => Refused("read_only", readOnly: true)),
            ("S11", () => Refused("not_collapsed", selection: true)),
            ("S12", UnicodeSpan), ("S13", LargeDocument), ("S14", Hang),
            ("S15", Oversize), ("S16", BadProtocol), ("S17", Latency),
            ("R1", ReadRate), ("R2", ReadBatchBudget),
            ("R3", ErrorRedaction),
        };
        var selected = args.FirstOrDefault(a => a.StartsWith("S", StringComparison.Ordinal) || a.StartsWith("R", StringComparison.Ordinal));
        if (selected is not null) tests = tests.Where(t => t.Id == selected).ToList();
        int failed = 0;
        foreach (var test in tests)
        {
            var timer = Stopwatch.StartNew();
            try { await test.Run().WaitAsync(TimeSpan.FromSeconds(110)); Console.WriteLine($"PASS {test.Id} ms={timer.ElapsedMilliseconds}"); }
            catch (Exception error)
            {
                failed++;
                // Only our fixed failure codes may reach the console.
                string code = FailureCode(error);
                Console.WriteLine($"FAIL {test.Id} code={code} ms={timer.ElapsedMilliseconds}");
            }
        }
        Console.WriteLine($"passed={tests.Count - failed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static async Task Armed(Client client, Fixture fixture, string text = Original)
    {
        await client.Hello();
        var prepared = await client.Prepare(fixture, text);
        Check(Ok(prepared), "prepare_" + Reason(prepared));
        await client.Send("dispatching", 1);
        fixture.Replace(fixtureInitial, fixtureInitial, text);
        var inserted = await client.Read();
        Check(Type(inserted) == "inserted" && Ok(inserted), "insertion_" + Reason(inserted));
    }
    private const int fixtureInitial = 0;

    private static async Task Happy(bool wpf, bool correction)
    {
        using var client = new Client(); using var fixture = new Fixture(wpf);
        await Armed(client, fixture);
        if (correction) fixture.Replace(6, 11, "Kora");
        await Task.Delay(2200);
        await client.Send("finish", 1);
        var final = await client.Read();
        Check(Type(final) == "final", "final_" + Reason(final));
        Check(final.GetProperty("edited").GetString() == (correction ? "I met Kora today" : Original), "edited_mismatch");
        Check(final.GetProperty("stable_ms").GetUInt64() > 0, "not_stable");
    }

    private static async Task Undo()
    {
        using var client = new Client(); using var fixture = new Fixture(); await Armed(client, fixture);
        fixture.Replace(6, 11, "Kora"); await Task.Delay(400);
        fixture.Replace(6, 10, "Corra"); await Task.Delay(400);
        await client.Send("finish", 1); var final = await client.Read();
        Check(Type(final) == "final" && final.GetProperty("edited").GetString() == Original, "undo_not_original");
    }

    private static async Task NoInsertion(bool earlyEdit)
    {
        using var client = new Client(); using var fixture = new Fixture(); await client.Hello();
        Check(Ok(await client.Prepare(fixture, Original)), "prepare_failed");
        if (earlyEdit) fixture.Replace(0, 0, "changed ");
        var timer = Stopwatch.StartNew(); await client.Send("dispatching", 1);
        var reply = await client.Read();
        Check(Type(reply) == "inserted" && !Ok(reply) && Reason(reply) == "insertion_not_verified", "insertion_refusal_missing");
        Check(timer.ElapsedMilliseconds <= 1250, "insertion_deadline_exceeded");
    }

    private static async Task OutsideEdit()
    {
        using var client = new Client(); using var fixture = new Fixture(initial: "before "); await client.Hello();
        Check(Ok(await client.Prepare(fixture, Original)), "prepare_failed");
        await client.Send("dispatching", 1); fixture.Replace(7, 7, Original);
        Check(Ok(await client.Read()), "insertion_failed");
        fixture.Replace(0, 6, "BEFORE"); await Task.Delay(400);
        await client.Send("finish", 1); var reply = await client.Read();
        Check(Type(reply) == "abandoned" && Reason(reply) == "anchor_changed", "outside_edit_not_abandoned");
    }

    private static async Task FocusMoves()
    {
        using var client = new Client(); using var fixture = new Fixture(); await Armed(client, fixture);
        var before = client.LastReads; fixture.FocusSecond(); await client.Send("finish", 1);
        var reply = await client.Read();
        Check(Type(reply) == "abandoned" && Reason(reply) == "focus_lost", "focus_not_abandoned");
        Check(reply.GetProperty("reads").GetUInt32() == before, "read_after_focus_loss");
    }

    private static async Task Refused(string reason, bool password = false, bool readOnly = false, bool selection = false)
    {
        using var client = new Client(); using var fixture = new Fixture(initial: "context", password: password, readOnly: readOnly);
        if (selection) fixture.Select(0, 3);
        await client.Hello(); var reply = await client.Prepare(fixture, Original);
        Check(Type(reply) == "prepared" && !Ok(reply) && Reason(reply) == reason, "wrong_refusal_" + Reason(reply));
        Check(reply.GetProperty("reads").GetUInt32() == 0, "read_before_refusal");
    }

    private static async Task UnicodeSpan()
    {
        using var client = new Client(); using var fixture = new Fixture(); const string text = "Kora \U0001F600 cafe\u0301";
        await client.Hello(); var prepared = await client.Prepare(fixture, text);
        Check(Ok(prepared), "unicode_prepare_failed");
        await client.Send("dispatching", 1); fixture.Replace(0, 0, text);
        var inserted = await client.Read();
        Console.WriteLine("S12 insertion=" + (Ok(inserted) ? "verified" : Reason(inserted)));
        if (Ok(inserted))
        {
            await client.Send("finish", 1); var final = await client.Read();
            Check(Type(final) == "final", "unicode_final_failed");
            Check(ValidUtf16(final.GetProperty("edited").GetString()!), "invalid_utf16");
        }
    }
    internal static bool ValidUtf16(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (char.IsSurrogate(text[i]) && (!char.IsHighSurrogate(text[i]) || ++i >= text.Length || !char.IsLowSurrogate(text[i]))) return false;
        return true;
    }

    private static async Task LargeDocument()
    {
        string document = string.Concat(Enumerable.Repeat("context line\r\n", 75000))[..(1 << 20)];
        using var client = new Client(); using var fixture = new Fixture(initial: document);
        await client.Hello(); var timer = Stopwatch.StartNew(); var reply = await client.Prepare(fixture, Original);
        Check(Ok(reply), "large_prepare_" + Reason(reply));
        Check(timer.ElapsedMilliseconds <= 250, "large_prepare_over_budget");
        Check(client.LargestFrame <= 65536, "frame_over_limit");
        Console.WriteLine($"S13 prepare_ms={timer.ElapsedMilliseconds} largest_frame={client.LargestFrame}");
    }

    private static async Task Hang()
    {
        using var client = new Client(); using var fixture = new Fixture(); await client.Hello();
        using var entered = new ManualResetEventSlim(); fixture.HangForFiveSeconds(entered);
        Check(entered.Wait(1000), "fixture_hang_not_started");
        await client.SendPrepare(fixture, Original);
        var read = client.Read(); var timer = Stopwatch.StartNew();
        if (await Task.WhenAny(read, Task.Delay(250)) == read) throw new ScenarioFailure("fixture_did_not_block_observer");
        client.Kill(); Check(client.Exited, "orphan_helper");
        try { await read; } catch { }
        Console.WriteLine($"S14 killed_ms={timer.ElapsedMilliseconds} orphan_count=0");
    }

    private static async Task Oversize()
    {
        using var client = new Client(); await client.Header(70000);
        Check(await client.WaitForExit(2000), "oversize_hung");
        Check(client.ExitCode != 0 && client.OutputBytes == 0, "oversize_accepted");
    }

    private static async Task BadProtocol()
    {
        using var client = new Client(); await client.Raw(Encoding.UTF8.GetBytes("{"));
        Check(Type(await client.Read()) == "error", "malformed_not_rejected");
        await client.Hello();
        await client.Raw(Encoding.UTF8.GetBytes("{\"t\":\"cancel\",\"seq\":9,\"obs\":1}"));
        Check(Type(await client.Read()) == "error", "sequence_not_rejected");
        await client.Send("finish", 99);
        Check(Type(await client.Read()) == "error", "wrong_obs_not_rejected");
        Check(await client.WaitForExit(2000), "protocol_limit_hung");
    }

    private static async Task Latency()
    {
        using var client = new Client(); using var fixture = new Fixture(); await client.Hello();
        Check(Ok(await client.Prepare(fixture, Original)), "warmup_failed");
        await client.Send("cancel", 1); await Task.Delay(150);
        var values = new List<long>();
        for (ulong i = 2; i < 32; i++)
        {
            var timer = Stopwatch.StartNew(); var reply = await client.Prepare(fixture, Original, i);
            values.Add(timer.ElapsedMilliseconds); Check(Ok(reply), "latency_prepare_" + Reason(reply));
            await client.Send("cancel", i); await Task.Delay(150);
        }
        values.Sort(); var p50 = values[14]; var p95 = values[28];
        Console.WriteLine($"S17 samples=30 p50_ms={p50} p95_ms={p95}");
        Check(p95 <= 200, "prepare_p95_over_budget");
    }

    private static Task ReadRate()
    {
        var budget = new SampleReadBudget();
        for (int i = 0; i < 4; i++)
        {
            Check(budget.CanRead(1, i), "read_refused_below_limit");
            budget.Record(i);
        }
        Check(!budget.CanRead(1, 999), "fifth_read_allowed");
        Check(budget.CanRead(1, 1000), "read_not_expired");
        budget.Record(1000);
        Check(!budget.CanRead(1, 1000), "rolling_window_overflow");
        Check(budget.CanRead(4, 2000), "rolling_window_not_released");
        return Task.CompletedTask;
    }

    private static Task ReadBatchBudget()
    {
        var budget = new SampleReadBudget();
        Check(budget.CanRead(3, 0), "initial_sample_refused");
        for (int i = 0; i < 3; i++) budget.Record(0);
        Check(!budget.CanRead(3, 250), "sample_batch_over_limit");
        Check(budget.CanRead(1, 250), "fourth_read_refused");
        budget.Record(250);
        Check(budget.CanRead(3, 1000), "sample_batch_not_released");
        for (int i = 0; i < 3; i++) budget.Record(1000);
        Check(!budget.CanRead(1, 1000), "sample_batch_overflow");
        return Task.CompletedTask;
    }

    private static Task ErrorRedaction()
    {
        Check(FailureCode(new InvalidOperationException("CANARY_DO_NOT_LOG")) == "scenario_failed", "external_exception_not_redacted");
        Check(FailureCode(new ScenarioFailure("fixture_not_foreground")) == "fixture_not_foreground", "fixed_outcome_code_lost");
        return Task.CompletedTask;
    }
}

internal sealed class ScenarioFailure(string code) : Exception(code) { }

internal sealed class Client : IDisposable
{
    private readonly Process _process;
    private readonly Stream _input, _output;
    private readonly Task<string> _errors;
    private uint _seq, _replySeq;
    public uint LastReads { get; private set; }
    public int LargestFrame { get; private set; }
    public long OutputBytes => _output.ReadByte() < 0 ? 0 : 1;
    public int ExitCode => _process.ExitCode;
    public bool Exited => _process.HasExited;
    public Client()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KoraIsland.slnx"))) dir = dir.Parent;
        var exe = Path.Combine(dir?.FullName ?? "", "src/KoraIsland.VoiceObserver/bin/Release/net10.0-windows10.0.19041.0/win-x64/KoraVoiceObserver.exe");
        if (!File.Exists(exe)) throw new ScenarioFailure("helper_missing");
        _process = Process.Start(new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        }) ?? throw new ScenarioFailure("helper_start_failed");
        _input = _process.StandardInput.BaseStream; _output = _process.StandardOutput.BaseStream;
        _errors = _process.StandardError.ReadToEndAsync();
    }
    public async Task Hello()
    {
        await Send("hello", v: 1); var reply = await Read();
        Program.Check(Program.Type(reply) == "ready" && reply.GetProperty("v").GetInt32() == 1, "handshake_failed");
    }
    public async Task Send(string type, ulong obs = 0, int v = 0) => await Raw(JsonSerializer.SerializeToUtf8Bytes(new { t = type, seq = ++_seq, obs, v }));
    public Task SendPrepare(Fixture fixture, string text, ulong obs = 1) => PrepareTarget(fixture.Hwnd, fixture.Pid, fixture.Started, text, obs);
    public Task PrepareTarget(nint hwnd, int pid, ulong started, string text, ulong obs = 1) => Raw(JsonSerializer.SerializeToUtf8Bytes(new { t = "prepare", seq = ++_seq, obs, hwnd = (long)hwnd, pid, pstart = started, text }));
    public async Task<JsonElement> Prepare(Fixture fixture, string text, ulong obs = 1) { await SendPrepare(fixture, text, obs); return await Read(); }
    public async Task Header(uint length)
    {
        byte[] header = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(header, length); await _input.WriteAsync(header); await _input.FlushAsync();
    }
    public async Task Raw(byte[] body) { await Header((uint)body.Length); await _input.WriteAsync(body); await _input.FlushAsync(); }
    public async Task<JsonElement> Read()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var header = new byte[4]; await _output.ReadExactlyAsync(header, deadline.Token);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        Program.Check(length is > 0 and <= 65536, "invalid_reply_length");
        LargestFrame = Math.Max(LargestFrame, (int)length);
        var body = new byte[length]; await _output.ReadExactlyAsync(body, deadline.Token);
        using var document = JsonDocument.Parse(body); var reply = document.RootElement.Clone();
        Program.Check(reply.GetProperty("seq").GetUInt32() == ++_replySeq, "reply_sequence_invalid");
        if (reply.TryGetProperty("reads", out var reads)) LastReads = reads.GetUInt32();
        if (reply.TryGetProperty("edited", out var edited)) Program.Check(Program.ValidUtf16(edited.GetString()!), "invalid_utf16");
        return reply;
    }
    public async Task<bool> WaitForExit(int ms)
    {
        using var deadline = new CancellationTokenSource(ms);
        try { await _process.WaitForExitAsync(deadline.Token); return true; } catch (OperationCanceledException) { return false; }
    }
    public void Kill() { if (!_process.HasExited) { _process.Kill(true); Program.Check(_process.WaitForExit(2000), "helper_kill_timeout"); } }
    public void Dispose()
    {
        try
        {
            _input.Dispose(); if (!_process.WaitForExit(700)) Kill();
            var errors = _errors.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Program.Check(errors.Length == 0, "unexpected_helper_stderr");
        }
        finally { _output.Dispose(); _process.Dispose(); }
    }
}
