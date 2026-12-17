using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;

/// <summary>The model's reply: the text and the log probability of each token it chose.</summary>
internal sealed record TranslatorReply(string Text, IReadOnlyList<double> Logprobs, bool Truncated);

/// <summary>
/// Runs llama.cpp's server for the translation model only while it's in use. It listens on 127.0.0.1 alone, on a
/// random port, behind a key made fresh for each start; it lives in a job object, so it ends with Kora no matter how
/// Kora ends, and it exits after <see cref="IdleTime"/> without requests to give back the memory.
/// </summary>
internal sealed class TranslatorServer : IDisposable
{
    public static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(5), StreamTimeout = TimeSpan.FromSeconds(60);
    private readonly TranslatorPackage _package;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _idle;
    private JobObject? _job;
    private Process? _process;
    private HttpClient? _http;
    private bool _disposed;

    public TranslatorServer(TranslatorPackage package)
    {
        _package = package;
        _idle = new Timer(_ => _ = StopWhenIdleAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool Running => _process is { HasExited: false };

    /// <param name="onText">Called with the reply so far as each piece arrives, on a worker thread.</param>
    public async Task<TranslatorReply> CompleteAsync(string prompt, int maxTokens, CancellationToken cancel, Action<string>? onText = null)
    {
        await _gate.WaitAsync(cancel);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _idle.Change(Timeout.Infinite, Timeout.Infinite);
            var http = await EnsureStartedAsync(cancel);
            try { return await PostAsync(http, prompt, maxTokens, onText, cancel); }
            catch (HttpRequestException e) when (!Running && !_disposed)
            {
                // It crashed mid-request (out of memory, a driver reset). Start it again once.
                AppLog.Write("Translator.Crashed", e);
                StopCore();
                return await PostAsync(await EnsureStartedAsync(cancel), prompt, maxTokens, onText, cancel);
            }
        }
        finally
        {
            if (!_disposed) _idle.Change(IdleTime, Timeout.InfiniteTimeSpan);
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try { StopCore(); }
        finally { _gate.Release(); }
    }

    private async Task StopWhenIdleAsync()
    {
        if (!await _gate.WaitAsync(0)) return; // busy: the request that holds it resets the timer
        try { StopCore(); }
        finally { _gate.Release(); }
    }

    private async Task<HttpClient> EnsureStartedAsync(CancellationToken cancel)
    {
        // Never start a server after Dispose: the job that would end it is already closed.
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Running && _http is not null) return _http;
        StopCore();
        if (!_package.Installed) throw new TranslatorException("Download the translator in Settings first.");
        int port = FreePort();
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo(_package.ServerPath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = System.IO.Path.GetDirectoryName(_package.ServerPath)!,
        };
        foreach (var arg in new[]
        {
            "--model", _package.ModelPath, "--host", "127.0.0.1", "--port", port.ToString(), "--api-key", key,
            "--ctx-size", KoraIsland.Core.TranslationGate.ContextTokens.ToString(), "--parallel", "1", "--cache-ram", "0", "--jinja", "--no-webui", "--log-disable",
            // Processor only, even if a GPU build is ever swapped in: the translator stays off the graphics card.
            "--device", "none", "--reasoning", "off", "--reasoning-budget", "0",
        }) start.ArgumentList.Add(arg);
        Process process;
        try
        {
            _job ??= new JobObject();
            process = Process.Start(start) ?? throw new TranslatorException("The translator couldn't start.");
        }
        catch (System.ComponentModel.Win32Exception e) { throw new TranslatorException("The translator couldn't start. Try downloading it again.", e); }
        try { _job.Add(process); }
        catch (System.ComponentModel.Win32Exception e)
        {
            // Outside the job it could outlive Kora holding gigabytes of memory, so it doesn't run at all.
            AppLog.Write("Translator.Job", e);
            try { process.Kill(); } catch (InvalidOperationException) { }
            process.Dispose();
            throw new TranslatorException("The translator couldn't start safely. Restart Kora and try again.", e);
        }
        _process = process;
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        _http = http;
        // Until the model has loaded, there's no server to reuse: a cancelled or failed start is cleaned up whole.
        try { await WaitReadyAsync(http, process, cancel); }
        catch { StopCore(); throw; }
        AppLog.Write("Translator.Started");
        return http;
    }

    /// <summary>The server answers 503 while it loads the model and 200 once it can translate.</summary>
    private static async Task WaitReadyAsync(HttpClient http, Process process, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited) throw new TranslatorException("The translator stopped while loading. Try again; if it keeps happening, your PC may be short on memory.");
            try
            {
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                probe.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await http.GetAsync("health", probe.Token);
                if (response.StatusCode == HttpStatusCode.OK) return;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            await Task.Delay(300, cancel);
        }
        throw new TranslatorException("The translator took too long to load.");
    }

    /// <summary>Streams the reply, so the island can show the words as the model writes them.</summary>
    private static async Task<TranslatorReply> PostAsync(HttpClient http, string prompt, int maxTokens, Action<string>? onText, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(RequestTimeout);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        stall.CancelAfter(StreamTimeout);
        try
        {
            var body = new
            {
                messages = new[] { new { role = "user", content = prompt } },
                temperature = 0, max_tokens = maxTokens, stream = true, logprobs = true, top_logprobs = 1, // 0 drops the log probabilities altogether
                chat_template_kwargs = new { enable_thinking = false },
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions") { Content = JsonContent.Create(body) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (!response.IsSuccessStatusCode) throw new TranslatorException($"The translator refused the text ({(int)response.StatusCode}).");
            using var reader = new System.IO.StreamReader(await response.Content.ReadAsStreamAsync(stall.Token), System.Text.Encoding.UTF8);
            var text = new System.Text.StringBuilder();
            var logprobs = new List<double>();
            string? finish = null;
            while (await reader.ReadLineAsync(stall.Token) is { } line)
            {
                stall.CancelAfter(StreamTimeout);
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                var data = line.AsSpan(6).Trim();
                if (data.SequenceEqual("[DONE]")) break;
                var chunk = JsonSerializer.Deserialize<Chunk>(data);
                if (chunk?.Choices?.FirstOrDefault() is not { } choice) continue;
                if (choice.Logprobs?.Content is { } tokens) logprobs.AddRange(tokens.Select(t => t.Logprob));
                if (choice.FinishReason is { } reason) finish = reason;
                if (choice.Delta?.Content is { Length: > 0 } piece) { text.Append(piece); onText?.Invoke(text.ToString()); }
            }
            if (finish is null) throw new TranslatorException("The translator stopped before it finished.");
            return new TranslatorReply(text.ToString(), logprobs, finish == "length");
        }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new TranslatorException("The translator took too long to answer. Try a shorter selection.", e);
        }
    }

    private void StopCore()
    {
        _http?.Dispose(); _http = null;
        if (_process is { } process)
        {
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { AppLog.Write("Translator.Stop", e); }
            process.Dispose();
            _process = null;
            AppLog.Write("Translator.Stopped");
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _idle.Dispose();
        StopCore();
        _job?.Dispose();
    }

    private sealed record Chunk([property: JsonPropertyName("choices")] Choice[]? Choices);
    private sealed record Choice(
        [property: JsonPropertyName("delta")] Delta? Delta,
        [property: JsonPropertyName("logprobs")] Logprobs? Logprobs,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);
    private sealed record Delta([property: JsonPropertyName("content")] string? Content);
    private sealed record Logprobs([property: JsonPropertyName("content")] Token[]? Content);
    private sealed record Token([property: JsonPropertyName("logprob")] double Logprob);
}
