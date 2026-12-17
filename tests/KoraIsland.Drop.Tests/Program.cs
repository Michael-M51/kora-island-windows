using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KoraIsland.Core;
using KoraIsland.Drop;

var tests = new (string Name, Func<Task> Run)[]
{
    ("phone pairing uses a one-use httponly cookie", async () =>
    {
        await using var server = await TestServer.StartAsync();
        var browser = server.Browser(); var code = server.Context.Pairing.NewCode();
        using var response = await browser.GetAsync("/p/" + code);
        Equal(303, (int)response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(); True(cookie.StartsWith("kora=", StringComparison.Ordinal)); True(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        using var again = await browser.GetAsync("/p/" + code); True((await again.Content.ReadAsStringAsync()).Contains("expired", StringComparison.OrdinalIgnoreCase));
    }),
    ("API calls require pairing and X-Kora intent", async () =>
    {
        await using var server = await TestServer.StartAsync();
        using var browser = server.Browser(); Equal(401, (int)(await browser.GetAsync("/api/state")).StatusCode);
        var paired = await server.PairedAsync(); Equal(200, (int)(await paired.GetAsync("/api/state")).StatusCode);
        paired.DefaultRequestHeaders.Remove("X-Kora"); Equal(403, (int)(await paired.PostAsJsonAsync("/api/text", new { text = "hi" })).StatusCode);
        paired.Dispose();
    }),
    ("browser text reaches the inbox callback", async () =>
    {
        await using var server = await TestServer.StartAsync(); var paired = await server.PairedAsync();
        using var response = await paired.PostAsJsonAsync("/api/text", new { text = "https://example.com" }); response.EnsureSuccessStatusCode();
        Equal(1, server.Received.Count); Equal("https://example.com", server.Received.Single().Text); paired.Dispose();
    }),
    ("a phone can disconnect itself and its token stops authorizing", async () =>
    {
        await using var server = await TestServer.StartAsync(); var paired = await server.PairedAsync();
        using var forgotten = await paired.PostAsync("/api/forget", null); forgotten.EnsureSuccessStatusCode();
        Equal(401, (int)(await paired.GetAsync("/api/state")).StatusCode); Equal(0, server.Context.Pairing.Devices.Count); paired.Dispose();
    }),
    ("browser uploads stream to safe unique names", async () =>
    {
        await using var server = await TestServer.StartAsync(); var paired = await server.PairedAsync();
        for (int i = 0; i < 2; i++)
        {
            using var response = await paired.PostAsync("/api/upload?name=" + Uri.EscapeDataString("../../evil.txt") + "&size=5", new ByteArrayContent("hello"u8.ToArray())); response.EnsureSuccessStatusCode();
        }
        Equal("hello", File.ReadAllText(Path.Combine(server.Folder, "evil.txt"))); True(File.Exists(Path.Combine(server.Folder, "evil (2).txt")));
        Equal(2, server.Received.Count); True(Directory.GetFiles(server.Folder).All(path => !path.EndsWith(".kora-partial", StringComparison.Ordinal))); paired.Dispose();
    }),
    ("invalid upload lengths leave no partial file", async () =>
    {
        await using var server = await TestServer.StartAsync(); var paired = await server.PairedAsync();
        Equal(400, (int)(await paired.PostAsync("/api/upload?name=a.txt&size=10", new ByteArrayContent("abc"u8.ToArray()))).StatusCode);
        Equal(400, (int)(await paired.PostAsync("/api/upload?name=b.txt&size=2", new ByteArrayContent("abc"u8.ToArray()))).StatusCode);
        Equal(0, Directory.GetFiles(server.Folder).Length); Equal(0, server.Received.Count); paired.Dispose();
    }),
    ("host rejects DNS rebinding and sends safety headers", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.Browser(); client.DefaultRequestHeaders.Host = "evil.example";
        using var response = await client.GetAsync("/"); Equal(421, (int)response.StatusCode); True(response.Headers.Contains("Referrer-Policy")); True(response.Headers.Contains("X-Content-Type-Options"));
    }),
    ("LocalSend info and file transfer work end to end", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.LocalSend();
        var info = await client.GetFromJsonAsync<LocalSendInfo>("/api/localsend/v2/info", LocalSendJson.Options); Equal("Kora test", info!.Alias); Equal(server.Context.Self.Fingerprint, info.Fingerprint);
        var bytes = "hello"u8.ToArray(); var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var request = OneFile(sha);
        using var prepared = await client.PostAsJsonAsync("/api/localsend/v2/prepare-upload", request, LocalSendJson.Options); Equal(200, (int)prepared.StatusCode);
        var session = await prepared.Content.ReadFromJsonAsync<LocalSendPrepareUploadResponse>(LocalSendJson.Options); True(session is not null);
        var pair = session!.Files.Single(); var query = $"/api/localsend/v2/upload?sessionId={Uri.EscapeDataString(session.SessionId)}&fileId={Uri.EscapeDataString(pair.Key)}&token={Uri.EscapeDataString(pair.Value)}";
        using var uploaded = await client.PostAsync(query, new ByteArrayContent(bytes)); uploaded.EnsureSuccessStatusCode();
        Equal("hello", File.ReadAllText(Path.Combine(server.Folder, "a.txt"))); Equal("Pixel", server.Received.Single().From);
    }),
    ("LocalSend text can be accepted or declined", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.LocalSend();
        var message = new LocalSendPrepareUpload(new LocalSendInfo("Pixel", "2.1", null, "mobile", "ab", 53317, "https", false, null),
            new() { ["text"] = new("text", "message.txt", 5, "text/plain", null, "hello") });
        using var accepted = await client.PostAsJsonAsync("/api/localsend/v2/prepare-upload", message, LocalSendJson.Options); Equal(204, (int)accepted.StatusCode); Equal("hello", server.Received.Single().Text);
        server.Accept = _ => false; using var declined = await client.PostAsJsonAsync("/api/localsend/v2/prepare-upload", OneFile(), LocalSendJson.Options); Equal(403, (int)declined.StatusCode);
    }),
    ("LocalSend client sends a large file and text to a loopback receiver", async () =>
    {
        await using var server = await TestServer.StartAsync();
        var source = Path.Combine(Path.GetTempPath(), "kora-drop-send-" + Guid.NewGuid().ToString("N") + ".bin");
        var bytes = RandomNumberGenerator.GetBytes(16 * 1024 * 1024); await File.WriteAllBytesAsync(source, bytes);
        try
        {
            var peer = new LocalSendPeer(server.Context.Self with { Port = server.Host.LocalSendPort }, IPAddress.Loopback, DateTimeOffset.UtcNow);
            var sender = server.Context.Self with { Alias = "Sender", Fingerprint = new string('d', 64) };
            var percents = new ProgressLog<int>();
            var sentBytes = new ProgressLog<long>();
            Equal(SendResult.Sent, await LocalSendClient.SendFilesAsync(peer, sender, new[] { source }, sentBytes, CancellationToken.None, percents));
            Equal(bytes.LongLength, sentBytes.Values.Last());
            Equal(100, percents.Values.Last());
            True(percents.Values.Count <= 101 && percents.Values.SequenceEqual(percents.Values.Distinct().Order()));
            Console.WriteLine($"16 MiB transfer: {sentBytes.Values.Count} stream reads, {percents.Values.Count} progress updates");
            var receivedPath = server.Received.Single().Path!; True(File.ReadAllBytes(receivedPath).AsSpan().SequenceEqual(bytes));
            Equal(SendResult.Sent, await LocalSendClient.SendTextAsync(peer, sender, "hello phone", CancellationToken.None));
            Equal("hello phone", server.Received.Single(x => x.Kind == DropItemKind.Text).Text);
            server.Accept = _ => false; Equal(SendResult.Declined, await LocalSendClient.SendTextAsync(peer, sender, "decline this", CancellationToken.None));
        }
        finally { File.Delete(source); }
    }),
    ("trusted sender proof requires the matching TLS certificate fingerprint", async () =>
    {
        await using var server = await TestServer.StartAsync(); var expected = server.Context.Self.Fingerprint;
        True(await LocalSendClient.ProvesFingerprintAsync(IPAddress.Loopback, server.Host.LocalSendPort, expected, CancellationToken.None));
        True(!await LocalSendClient.ProvesFingerprintAsync(IPAddress.Loopback, server.Host.LocalSendPort, new string('a', 64), CancellationToken.None));
    }),
    ("LocalSend send cancellation interrupts a pending approval", async () =>
    {
        await using var server = await TestServer.StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.AcceptTransfer = async (_, _, _, token) => { entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return true; };
        var peer = new LocalSendPeer(server.Context.Self with { Port = server.Host.LocalSendPort }, IPAddress.Loopback, DateTimeOffset.UtcNow);
        using var cancellation = new CancellationTokenSource();
        var send = LocalSendClient.SendTextAsync(peer, server.Context.Self with { Alias = "Sender", Fingerprint = new string('d', 64) }, "cancel me", cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
        try { await send; throw new Exception("Expected cancellation."); } catch (OperationCanceledException) { }
        Equal(0, server.Received.Count);
    }),
    ("LocalSend cancel during upload removes the partial and blocks final commit", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.LocalSend();
        using var prepared = await client.PostAsJsonAsync("/api/localsend/v2/prepare-upload", OneFile(size: 256_001), LocalSendJson.Options);
        prepared.EnsureSuccessStatusCode();
        var session = await prepared.Content.ReadFromJsonAsync<LocalSendPrepareUploadResponse>(LocalSendJson.Options); True(session is not null);
        var pair = session!.Files.Single(); var path = $"/api/localsend/v2/upload?sessionId={Uri.EscapeDataString(session.SessionId)}&fileId={Uri.EscapeDataString(pair.Key)}&token={Uri.EscapeDataString(pair.Value)}";
        using var content = new PausedContent(new byte[256_001]);
        var upload = client.PostAsync(path, content);
        await content.PartialSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var attempt = 0; attempt < 100 && !Directory.GetFiles(server.Folder, "*.kora-partial").Any(); attempt++) await Task.Delay(20);
        True(Directory.GetFiles(server.Folder, "*.kora-partial").Any());
        using var cancelled = await client.PostAsync("/api/localsend/v2/cancel?sessionId=" + Uri.EscapeDataString(session.SessionId), null);
        cancelled.EnsureSuccessStatusCode(); content.Release.TrySetResult();
        using var result = await upload.WaitAsync(TimeSpan.FromSeconds(5)); if ((int)result.StatusCode != 409) throw new Exception($"Expected 409, got {(int)result.StatusCode}: {await result.Content.ReadAsStringAsync()}");
        Equal(0, Directory.GetFiles(server.Folder).Length); Equal(0, server.Received.Count);
    }),
    ("phone can download an offered file and revoked or changed offers fail", async () =>
    {
        await using var server = await TestServer.StartAsync(); var paired = await server.PairedAsync();
        var saved = Path.Combine(server.Folder, "offered.txt"); await File.WriteAllTextAsync(saved, "offered body"); var info = new FileInfo(saved);
        var device = server.Context.Pairing.Devices.Single(); var offer = server.Context.Offers.Offer(device.Id, saved, info.Name, info.Length, info.LastWriteTimeUtc);
        using (var response = await paired.GetAsync("/api/download/" + Uri.EscapeDataString(offer.Id)))
        { response.EnsureSuccessStatusCode(); Equal("offered body", await response.Content.ReadAsStringAsync()); }
        server.Context.Offers.Revoke(device.Id, offer.Id); Equal(404, (int)(await paired.GetAsync("/api/download/" + Uri.EscapeDataString(offer.Id))).StatusCode);
        var changed = server.Context.Offers.Offer(device.Id, saved, info.Name, info.Length, info.LastWriteTimeUtc);
        File.SetLastWriteTimeUtc(saved, info.LastWriteTimeUtc.AddSeconds(4));
        Equal(404, (int)(await paired.GetAsync("/api/download/" + Uri.EscapeDataString(changed.Id))).StatusCode); paired.Dispose();
    }),
    ("LocalSend checksum mismatch removes partial file and returns an error", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.LocalSend();
        using var prepared = await client.PostAsJsonAsync("/api/localsend/v2/prepare-upload", OneFile(new string('a', 64)), LocalSendJson.Options);
        var session = await prepared.Content.ReadFromJsonAsync<LocalSendPrepareUploadResponse>(LocalSendJson.Options); True(session is not null);
        var pair = session!.Files.Single(); var path = $"/api/localsend/v2/upload?sessionId={Uri.EscapeDataString(session.SessionId)}&fileId={Uri.EscapeDataString(pair.Key)}&token={Uri.EscapeDataString(pair.Value)}";
        using var response = await client.PostAsync(path, new ByteArrayContent("hello"u8.ToArray())); Equal(422, (int)response.StatusCode);
        Equal(0, Directory.GetFiles(server.Folder).Length); Equal(0, server.Received.Count);
    }),
    ("oversized LocalSend registration JSON is rejected", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var client = server.LocalSend();
        using var response = await client.PostAsync("/api/localsend/v2/register", new ByteArrayContent(new byte[20_000]));
        True((int)response.StatusCode is 400 or 413); True(server.Received.IsEmpty);
    }),
    ("phone page loads embedded assets", async () =>
    {
        await using var server = await TestServer.StartAsync(); using var browser = server.Browser();
        True((await browser.GetStringAsync("/")).Contains("Kora Drop", StringComparison.Ordinal)); True((await browser.GetStringAsync("/app.js")).Contains("X-Kora", StringComparison.Ordinal));
        True((await browser.GetStringAsync("/app.js")).Contains("/api/forget", StringComparison.Ordinal)); True((await browser.GetStringAsync("/app.css")).Contains("system-ui", StringComparison.Ordinal));
    }),
};

var failed = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL {name}: {e}"); }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static LocalSendPrepareUpload OneFile(string? sha256 = null, long size = 5) => new(
    new LocalSendInfo("Pixel", "2.1", "Google", "mobile", new string('b', 64), 53317, "https", false, null),
    new() { ["f1"] = new("f1", "a.txt", size, "text/plain", sha256, null) });
static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception("Assertion failed"); }
static void True(bool value) { if (!value) throw new Exception("Assertion failed"); }

sealed class ProgressLog<T> : IProgress<T>
{
    public List<T> Values { get; } = new();
    public void Report(T value) => Values.Add(value);
}

sealed class PausedContent(byte[] bytes) : HttpContent
{
    public TaskCompletionSource PartialSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
    {
        await stream.WriteAsync(bytes.AsMemory(0, bytes.Length - 1));
        await stream.FlushAsync();
        PartialSent.TrySetResult();
        await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(bytes.AsMemory(bytes.Length - 1));
    }
    protected override bool TryComputeLength(out long length) { length = bytes.Length; return true; }
}
