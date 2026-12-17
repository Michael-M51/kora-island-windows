using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace KoraIsland.Drop;

public sealed record DropHostOptions(IReadOnlyList<IPAddress> Addresses, int BrowserPort, int LocalSendPort, X509Certificate2 Certificate, bool EnableLocalSend = true);

/// <summary>Kestrel host bound only to the explicit IPv4 addresses supplied by the app.</summary>
public sealed class DropHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private DropHost(WebApplication app, int browserPort, int localSendPort) { _app = app; BrowserPort = browserPort; LocalSendPort = localSendPort; }
    public int BrowserPort { get; }
    public int LocalSendPort { get; }

    public static async Task<DropHost> StartAsync(DropHostOptions options, DropContext context, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);
        if (options.Addresses.Count == 0 || options.Addresses.Any(a => a.AddressFamily != AddressFamily.InterNetwork || IPAddress.Any.Equals(a) || IPAddress.IPv6Any.Equals(a)))
            throw new ArgumentException("Drop requires one or more explicit IPv4 addresses.", nameof(options));
        if (options.BrowserPort is < 1024 or > 65535 || (options.EnableLocalSend && (options.LocalSendPort is < 1024 or > 65535 || options.BrowserPort == options.LocalSendPort)))
            throw new ArgumentOutOfRangeException(nameof(options), "Drop ports must be distinct user ports.");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(DropHost).Assembly.GetName().Name, ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxConcurrentConnections = 32;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
            foreach (var address in options.Addresses.Distinct())
            {
                kestrel.Listen(address, options.BrowserPort);
                if (options.EnableLocalSend) kestrel.Listen(address, options.LocalSendPort, listen => listen.UseHttps(options.Certificate));
            }
        });
        var app = builder.Build();
        var hosts = options.Addresses.Select(a => a.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        app.Use(async (http, next) =>
        {
            var headers = http.Response.Headers;
            headers.CacheControl = "no-store";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; form-action 'self'";
            if (!hosts.Contains(http.Request.Host.Host)) { http.Response.StatusCode = StatusCodes.Status421MisdirectedRequest; return; }
            await next(http);
        });
        BrowserEndpoints.Map(app, context, options.BrowserPort);
        LocalSendEndpoints.Map(app, context, options.LocalSendPort);
        try { await app.StartAsync(token); return new DropHost(app, options.BrowserPort, options.LocalSendPort); }
        catch { await app.DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await _app.StopAsync(deadline.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
    }
}
