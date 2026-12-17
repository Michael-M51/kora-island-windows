using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using KoraIsland.Core;
using KoraIsland.Drop;

internal sealed class TestServer : IAsyncDisposable
{
    public DropHost Host { get; private set; } = null!;
    public DropContext Context { get; private set; } = null!;
    public string Folder { get; private init; } = "";
    public required X509Certificate2 Certificate { get; init; }
    public ConcurrentBag<DropItem> Received { get; } = new();
    public Func<IReadOnlyList<LocalSendFile>, bool> Accept { get; set; } = _ => true;
    public Func<LocalSendInfo, IReadOnlyList<LocalSendFile>, IPAddress, CancellationToken, Task<bool>>? AcceptTransfer { get; set; }
    private TestServer() { }

    public static async Task<TestServer> StartAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "KoraDropTest-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Kora Drop test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
        var server = new TestServer { Folder = folder, Certificate = cert };
        var self = new LocalSendInfo("Kora test", LocalSendRules.ProtocolVersion, "Test device", "desktop", LocalSendRules.Fingerprint(cert.RawData), 53317, "https", false, null);
        var context = new DropContext
        {
            Pairing = new DropPairing(Array.Empty<DropDevice>()), Offers = new DropOffers(), Receive = new LocalSendReceive(),
            ReceiveFolder = () => folder, Self = self, ReceivedAsync = item => { server.Received.Add(item); return ValueTask.CompletedTask; },
            AcceptAsync = (info, files, ip, token) => server.AcceptTransfer is { } accept ? accept(info, files, ip, token) : Task.FromResult(server.Accept(files)),
        };
        var options = new DropHostOptions(new[] { IPAddress.Loopback }, FreePort(), FreePort(), cert);
        server.Context = context;
        server.Host = await DropHost.StartAsync(options, context);
        return server;
    }
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    public HttpClient Browser()
    {
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true, AllowAutoRedirect = false };
        return new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{Host.BrowserPort}") };
    }
    public async Task<HttpClient> PairedAsync()
    {
        var client = Browser(); var code = Context.Pairing.NewCode();
        using var response = await client.GetAsync("/p/" + code);
        if ((int)response.StatusCode != 303) throw new Exception("Test pairing did not return 303.");
        client.DefaultRequestHeaders.Add("X-Kora", "1");
        return client;
    }
    public HttpClient LocalSend()
    {
        var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseProxy = false };
        return new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{Host.LocalSendPort}") };
    }
    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync(); Certificate.Dispose();
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
    }
}
