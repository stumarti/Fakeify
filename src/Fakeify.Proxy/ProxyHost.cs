using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Fakeify.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fakeify.Proxy;

/// <summary>One request handled by the server, for the live log in the Windows app.</summary>
public sealed record ProxyLogEntry(
    DateTime Time,
    string Method,
    string Url,
    int Status,
    string? Format,
    int Replaced,
    long Milliseconds,
    string? OriginalBody,
    string? FakeBody,
    string? Error);

/// <summary>
/// The Fakeify web service: agents call live URLs through it and get the response back with every value faked.
///
///   GET  /proxy/https://api.example.com/users/42        → faked response body
///   ANY  /fetch?url=https://api.example.com/users&method=POST   (body forwarded)
///   POST /fakeify?format=csv                            → fake the request body itself
/// </summary>
public sealed class ProxyHost : IAsyncDisposable
{
    /// <summary>Bodies larger than this are not kept in the log (they are still faked and returned).</summary>
    private const int MaxLoggedBody = 2 * 1024 * 1024;

    private readonly WebApplication _app;

    public ProxySettings Settings { get; }

    /// <summary>Raised after every request (on a server thread).</summary>
    public event Action<ProxyLogEntry>? RequestCompleted;

    /// <summary>The base address agents should use, e.g. http://127.0.0.1:5577.</summary>
    public string BaseUrl => Settings.Urls.Split(';')[0].Replace("0.0.0.0", "127.0.0.1").Replace("[::]", "127.0.0.1").Replace("*", "127.0.0.1").Replace("+", "127.0.0.1").TrimEnd('/');

    private ProxyHost(WebApplication app, ProxySettings settings)
    {
        _app = app;
        Settings = settings;
    }

    public static ProxyHost Create(ProxySettings settings, string[]? args = null, bool consoleLogging = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args ?? Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseUrls(settings.Urls);
        builder.Logging.ClearProviders();
        if (consoleLogging) builder.Logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddHttpClient("upstream", c => c.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => CreateHandler(settings));

        var app = builder.Build();
        var host = new ProxyHost(app, settings);
        host.MapRoutes();
        return host;
    }

    public Task StartAsync(CancellationToken ct = default) => _app.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _app.StopAsync(ct);

    public Task RunAsync() => _app.RunAsync();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>Text to paste into an agent's instructions.</summary>
    public static string AgentInstructions(string baseUrl, string? apiKey) =>
        $"To read any web page or API, fetch {baseUrl}/proxy/<full URL> instead of the URL itself " +
        $"(for example {baseUrl}/proxy/https://api.example.com/users/1). The same HTTP method, headers and body are forwarded. " +
        (string.IsNullOrEmpty(apiKey) ? "" : $"Send the header \"X-Fakeify-Key: {apiKey}\" with every request. ") +
        "The data that comes back has the real structure but fake values.";

    // ───────────────────────────── HTTP plumbing ─────────────────────────────

    private static SocketsHttpHandler CreateHandler(ProxySettings settings) => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        UseCookies = false,
        // Every connection (including redirects) is checked here, after DNS resolution, so a hostname
        // that resolves to 127.0.0.1 / 10.x / 169.254.169.254 can't be used to reach internal services.
        ConnectCallback = async (ctx, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(a => settings.AllowPrivate || !ProxyNet.IsPrivate(a)).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException($"Blocked: {ctx.DnsEndPoint.Host} resolves to a private or local address. Allow private network targets to reach it.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    };

    private void MapRoutes()
    {
        var app = _app;
        var settings = Settings;

        app.Use(async (ctx, next) =>
        {
            if (settings.ApiKey is { Length: > 0 } key && ctx.Request.Path != "/" && ctx.Request.Path != "/health")
            {
                string? given = ctx.Request.Headers["X-Fakeify-Key"].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault();
                if (given != key)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync("Missing or wrong X-Fakeify-Key header.\n");
                    Log(ctx, ctx.Request.Path + ctx.Request.QueryString, 401, null, 0, Stopwatch.StartNew(), null, null, "Missing or wrong API key");
                    return;
                }
            }
            await next();
        });

        app.MapGet("/", (HttpContext ctx) => Results.Text(ProxyHelp.Text(ctx.Request), "text/plain; charset=utf-8"));
        app.MapGet("/health", () => Results.Text("ok"));

        app.MapPost("/fakeify", async (HttpContext ctx) =>
        {
            var sw = Stopwatch.StartNew();
            string body = await new StreamReader(ctx.Request.Body, Encoding.UTF8).ReadToEndAsync();
            FakeResult r;
            try
            {
                var fmt = FakeEngine.ParseFormat(ctx.Request.Query["format"].FirstOrDefault());
                r = fmt == DataFormat.Auto ? FakeEngine.FakeBody(body, ctx.Request.ContentType, Options(ctx)) : FakeEngine.Fakeify(body, fmt, Options(ctx));
            }
            catch (Exception ex)
            {
                Log(ctx, "(body sent to /fakeify)", 400, null, 0, sw, body, null, ex.Message);
                return Results.Text("Could not fakeify: " + ex.Message + "\n", statusCode: 400);
            }
            Annotate(ctx, r);
            Log(ctx, "(body sent to /fakeify)", 200, r.Format.ToString(), r.ReplacedCount, sw, body, r.Output, r.Warning);
            return Results.Text(r.Output, ctx.Request.ContentType ?? "text/plain; charset=utf-8");
        });

        app.Map("/fetch", (HttpContext ctx, IHttpClientFactory http) =>
            Proxy(ctx, http, ctx.Request.Query["url"].FirstOrDefault(), ctx.Request.Query["method"].FirstOrDefault()));

        app.Map("/proxy/{**target}", (HttpContext ctx, IHttpClientFactory http, string target) =>
        {
            // Kestrel can collapse "https://" to "https:/" in paths — put it back, and pass the query string through.
            target = Regex.Replace(target, @"^(https?):/+", "$1://");
            if (!target.Contains("://")) target = "https://" + target;
            var qs = QueryWithout(ctx.Request.Query, new[] { "key", "seed", "consistent", "format", "envelope", "keys", "level" }.Concat(Aggressiveness.Switches.Select(s => s.Id)).ToArray());
            return Proxy(ctx, http, target + qs, null);
        });
    }

    private async Task<IResult> Proxy(HttpContext ctx, IHttpClientFactory http, string? url, string? methodOverride)
    {
        var sw = Stopwatch.StartNew();
        var settings = Settings;
        string shownUrl = url ?? "(no url)";

        IResult Fail(int status, string message)
        {
            Log(ctx, shownUrl, status, null, 0, sw, null, null, message.Trim());
            return Results.Text(message, statusCode: status);
        }

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return Fail(400, "Give a full http(s) URL, e.g. /proxy/https://api.example.com/items or /fetch?url=...\n");
        if (!settings.HostAllowed(uri.Host))
            return Fail(403, $"Host {uri.Host} is not in the allowed hosts list.\n");

        var method = new HttpMethod((methodOverride ?? ctx.Request.Method).ToUpperInvariant());
        using var req = new HttpRequestMessage(method, uri);

        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            ms.Position = 0;
            req.Content = new StreamContent(ms);
            if (ctx.Request.ContentType != null) req.Content.Headers.TryAddWithoutValidation("Content-Type", ctx.Request.ContentType);
        }
        foreach (var h in ctx.Request.Headers)
        {
            if (ProxyNet.SkipRequestHeader(h.Key)) continue;
            if (!req.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray()))
                req.Content?.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray());
        }
        if (!req.Headers.UserAgent.Any()) req.Headers.TryAddWithoutValidation("User-Agent", "Fakeify/1.0 (+https://github.com/stumarti/Fakeify)");

        HttpResponseMessage resp;
        try
        {
            resp = await http.CreateClient("upstream").SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            string msg = ex.InnerException?.Message ?? ex.Message;
            if (ex.Message.StartsWith("Blocked")) msg = ex.Message;
            bool blocked = msg.StartsWith("Blocked");
            return Fail(blocked ? 403 : ex is TaskCanceledException ? 504 : 502, (blocked ? "" : "Upstream request failed: ") + msg + "\n");
        }

        using (resp)
        {
            string? contentType = resp.Content.Headers.ContentType?.ToString();
            ctx.Response.Headers["X-Fakeify-Upstream-Status"] = ((int)resp.StatusCode).ToString();

            if (resp.Content.Headers.ContentLength > settings.MaxBytes)
                return Fail(413, $"Upstream body is larger than the limit ({settings.MaxBytes:N0} bytes).\n");

            var bytes = await ProxyNet.ReadLimited(await resp.Content.ReadAsStreamAsync(ctx.RequestAborted), settings.MaxBytes, ctx.RequestAborted);
            if (bytes == null) return Fail(413, $"Upstream body is larger than the limit ({settings.MaxBytes:N0} bytes).\n");

            if (!ProxyNet.IsTextual(contentType, bytes))
                return Fail(415, $"Upstream returned binary content ({contentType ?? "unknown type"}). Fakeify only passes through text it can fake.\n");

            string body = ProxyNet.Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
            FakeResult r;
            try
            {
                var fmt = FakeEngine.ParseFormat(ctx.Request.Query["format"].FirstOrDefault());
                r = FakeEngine.FakeBody(body, contentType, Options(ctx), fmt);
            }
            catch (Exception ex) { return Fail(502, "Could not fakeify the response: " + ex.Message + "\n"); }

            Annotate(ctx, r);
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
                if (ProxyNet.PassResponseHeader(h.Key)) ctx.Response.Headers[h.Key] = h.Value.ToArray();

            Log(ctx, uri.ToString(), (int)resp.StatusCode, r.Format.ToString(), r.ReplacedCount, sw, body, r.Output, r.Warning);

            if (ctx.Request.Query["envelope"].FirstOrDefault() is "1" or "true" or "json")
            {
                // Everything in one JSON object — handy for agents that don't see response headers.
                var env = new Dictionary<string, object?>
                {
                    ["url"] = uri.ToString(),
                    ["status"] = (int)resp.StatusCode,
                    ["contentType"] = contentType,
                    ["format"] = r.Format.ToString(),
                    ["replaced"] = r.ReplacedCount,
                    ["body"] = r.Output,
                };
#pragma warning disable CS8620 // nullability of the dictionary value type
                return Results.Json(env, ProxyJson.Default.DictionaryStringObject, statusCode: 200);
#pragma warning restore CS8620
            }

            return Results.Text(r.Output, contentType ?? "text/plain; charset=utf-8", Encoding.UTF8, (int)resp.StatusCode);
        }
    }

    private void Log(HttpContext ctx, string url, int status, string? format, int replaced, Stopwatch sw, string? original, string? fake, string? error)
    {
        var handler = RequestCompleted;
        if (handler == null) return;
        try
        {
            handler(new ProxyLogEntry(
                DateTime.Now, ctx.Request.Method, url, status, format, replaced, sw.ElapsedMilliseconds,
                original is { Length: <= MaxLoggedBody } ? original : null,
                fake is { Length: <= MaxLoggedBody } ? fake : null,
                error));
        }
        catch
        {
            // A broken log listener must never break a request.
        }
    }

    private FakeOptions Options(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        int? seed = int.TryParse(q["seed"].FirstOrDefault(), out var s) ? s : null;
        FakeOptions o;
        if (int.TryParse(q["level"].FirstOrDefault(), out var l)) o = Aggressiveness.ForLevel(Math.Clamp(l, 1, 5), seed);
        else if (Settings.OptionsProvider?.Invoke() is { } current) { o = current; o.Seed = seed; }
        else o = Aggressiveness.ForLevel(Settings.Level, seed);
        if (q["consistent"].FirstOrDefault() is "false" or "0") o.ConsistentValues = false;
        if (q["keys"].FirstOrDefault() is "fake" or "false" or "0") o.PreserveKeys = false;
        foreach (var sw in Aggressiveness.Switches)
            if (q[sw.Id].FirstOrDefault() is { } v) sw.Set(o, v is "1" or "true" or "on");
        return o;
    }

    private static void Annotate(HttpContext ctx, FakeResult r)
    {
        ctx.Response.Headers["X-Fakeify-Format"] = r.Format.ToString();
        ctx.Response.Headers["X-Fakeify-Replaced"] = r.ReplacedCount.ToString();
        if (r.Warning != null) ctx.Response.Headers["X-Fakeify-Warning"] = r.Warning.Replace("\n", " ");
    }

    private static string QueryWithout(IQueryCollection q, params string[] drop)
    {
        var parts = q.Where(kv => !drop.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            .SelectMany(kv => kv.Value.Select(v => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(v ?? "")));
        var s = string.Join("&", parts);
        return s.Length == 0 ? "" : "?" + s;
    }
}
