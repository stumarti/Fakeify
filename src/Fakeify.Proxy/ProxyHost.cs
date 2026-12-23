using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Fakeify.Core;
using Fakeify.Documents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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
///   API port (default 5577):
///     GET  /proxy/https://api.example.com/users/42        → faked response body
///     ANY  /fetch?url=https://api.example.com/users&method=POST
///     POST /fakeify?format=csv                            → fake the request body itself
///   Proxy port (optional, e.g. 5578): agents set HTTP_PROXY / HTTPS_PROXY and use real URLs.
/// </summary>
public sealed class ProxyHost : IAsyncDisposable
{
    /// <summary>Bodies larger than this are not kept in the log (they are still faked and returned).</summary>
    private const int MaxLoggedBody = 2 * 1024 * 1024;

    private readonly WebApplication _app;
    private readonly ProxyEngine _engine;
    private ForwardProxyServer? _forward;

    public ProxySettings Settings { get; }

    /// <summary>The local certificate authority used to fake HTTPS in proxy mode (null when proxy mode or HTTPS faking is off).</summary>
    public CertificateAuthority? CertificateAuthority { get; }

    /// <summary>Raised after every request (on a server thread).</summary>
    public event Action<ProxyLogEntry>? RequestCompleted;

    /// <summary>The base address agents should use, e.g. http://127.0.0.1:5577.</summary>
    public string BaseUrl => Settings.Urls.Split(';')[0].Replace("0.0.0.0", "127.0.0.1").Replace("[::]", "127.0.0.1").Replace("*", "127.0.0.1").Replace("+", "127.0.0.1").TrimEnd('/');

    /// <summary>The proxy address for HTTP_PROXY / HTTPS_PROXY, e.g. http://127.0.0.1:5578 (null when proxy mode is off).</summary>
    public string? ProxyUrl => Settings.ProxyPort is int p ? $"http://127.0.0.1:{p}" : null;

    private ProxyHost(WebApplication app, ProxySettings settings, ProxyEngine engine, CertificateAuthority? ca)
    {
        _app = app;
        Settings = settings;
        _engine = engine;
        CertificateAuthority = ca;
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

        var app = builder.Build();
        var ca = settings.ProxyPort != null && settings.InterceptHttps ? CertificateAuthority.LoadOrCreate(settings.CaFile) : null;
        var host = new ProxyHost(app, settings, new ProxyEngine(settings), ca);
        host.MapRoutes();
        return host;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _app.StartAsync(ct);
        try { StartForward(); }
        catch { await _app.StopAsync(CancellationToken.None); throw; }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_forward != null) await _forward.StopAsync();
        _forward = null;
        await _app.StopAsync(ct);
    }

    public async Task RunAsync()
    {
        StartForward();
        try { await _app.RunAsync(); }
        finally { if (_forward != null) await _forward.StopAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_forward != null) await _forward.StopAsync();
        _engine.Dispose();
        await _app.DisposeAsync();
    }

    private void StartForward()
    {
        if (Settings.ProxyPort is not int port || _forward != null) return;
        var forward = new ForwardProxyServer(_engine, Settings, CertificateAuthority, () => DefaultOptions(null), Publish);
        try { forward.Start(Settings.BindAddress, port); }
        catch (System.Net.Sockets.SocketException ex)
        {
            throw new IOException($"Proxy port {port} is already in use ({ex.Message}).", ex);
        }
        _forward = forward;
    }

    /// <summary>Text to paste into an agent's instructions.</summary>
    public static string AgentInstructions(string baseUrl, string? apiKey, string? proxyUrl = null, string? caPemPath = null)
    {
        var sb = new StringBuilder();
        sb.Append($"To read any web page or API, fetch {baseUrl}/proxy/<full URL> instead of the URL itself ");
        sb.Append($"(for example {baseUrl}/proxy/https://api.example.com/users/1). The same HTTP method, headers and body are forwarded. ");
        if (!string.IsNullOrEmpty(apiKey)) sb.Append($"Send the header \"X-Fakeify-Key: {apiKey}\" with every request. ");
        if (proxyUrl != null)
        {
            string auth = string.IsNullOrEmpty(apiKey) ? proxyUrl : proxyUrl.Replace("http://", $"http://fakeify:{Uri.EscapeDataString(apiKey)}@");
            sb.Append($"Alternatively use {auth} as your HTTP and HTTPS proxy (HTTP_PROXY / HTTPS_PROXY) and call real URLs directly");
            sb.Append(caPemPath != null ? $"; trust the certificate in {caPemPath} for HTTPS (e.g. NODE_EXTRA_CA_CERTS, REQUESTS_CA_BUNDLE, SSL_CERT_FILE). " : ". ");
        }
        sb.Append("The data that comes back has the real structure but fake values.");
        return sb.ToString();
    }

    // ───────────────────────────── routes ─────────────────────────────

    private void MapRoutes()
    {
        var app = _app;
        var settings = Settings;

        app.Use(async (ctx, next) =>
        {
            bool open = ctx.Request.Path == "/" || ctx.Request.Path == "/health" || ctx.Request.Path == "/documents" && HttpMethods.IsGet(ctx.Request.Method);
            if (settings.ApiKey is { Length: > 0 } key && !open)
            {
                string? given = ctx.Request.Headers["X-Fakeify-Key"].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault();
                if (given != key)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync("Missing or wrong X-Fakeify-Key header.\n");
                    Publish(new ProxyLogEntry(DateTime.Now, ctx.Request.Method, ctx.Request.Path + ctx.Request.QueryString, 401, null, 0, 0, null, null, "Missing or wrong API key"));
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
                var opts = Options(ctx);
                r = fmt == DataFormat.Auto ? FakeEngine.FakeBody(body, ctx.Request.ContentType, opts) : FakeEngine.Fakeify(body, fmt, opts);
            }
            catch (Exception ex)
            {
                Log(ctx.Request.Method, "(body sent to /fakeify)", 400, null, 0, sw, body, null, ex.Message);
                return Results.Text("Could not fakeify: " + ex.Message + "\n", statusCode: 400);
            }
            ctx.Response.Headers["X-Fakeify-Format"] = r.Format.ToString();
            ctx.Response.Headers["X-Fakeify-Replaced"] = r.ReplacedCount.ToString();
            if (r.Warning != null) ctx.Response.Headers["X-Fakeify-Warning"] = r.Warning.Replace("\n", " ");
            Log(ctx.Request.Method, "(body sent to /fakeify)", 200, r.Format.ToString(), r.ReplacedCount, sw, body, r.Output, r.Warning);
            return Results.Text(r.Output, ctx.Request.ContentType ?? "text/plain; charset=utf-8");
        });

        app.MapGet("/documents", () => Results.Content(DocumentsPage.Html(settings.ApiKey is { Length: > 0 }), "text/html; charset=utf-8"));
        app.MapPost("/fakeify/file", (Delegate)FakeFile);

        // Cast to Delegate so the returned IResult is written (a plain HttpContext lambda would be a RequestDelegate).
        app.Map("/fetch", (Delegate)((HttpContext ctx) =>
            Forward(ctx, ctx.Request.Query["url"].FirstOrDefault(), ctx.Request.Query["method"].FirstOrDefault())));

        app.Map("/proxy/{**target}", (HttpContext ctx, string target) =>
        {
            // Kestrel can collapse "https://" to "https:/" in paths — put it back, and pass the query string through.
            target = Regex.Replace(target, @"^(https?):/+", "$1://");
            if (!target.Contains("://")) target = "https://" + target;
            var drop = new[] { "key", "seed", "consistent", "format", "envelope", "keys", "level" }.Concat(Aggressiveness.Switches.Select(s => s.Id)).ToArray();
            return Forward(ctx, target + QueryWithout(ctx.Request.Query, drop), null);
        });
    }

    /// <summary>POST /fakeify/file: the body (or a multipart "file" field) is a document; the answer is its fake copy.</summary>
    private async Task<IResult> FakeFile(HttpContext ctx)
    {
        var sw = Stopwatch.StartNew();
        var q = ctx.Request.Query;
        var sizeFeature = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = Settings.MaxFileBytes;

        string? name = q["name"].FirstOrDefault();
        byte[] data;
        try
        {
            if (ctx.Request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true)
            {
                var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                var f = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                if (f == null) return Results.Text("Send the document as the request body, or as a multipart form field called \"file\".\n", statusCode: 400);
                if (f.Length > Settings.MaxFileBytes) return Results.Text($"The file is larger than the limit ({Settings.MaxFileBytes:N0} bytes).\n", statusCode: 413);
                name ??= f.FileName;
                using var ms = new MemoryStream();
                await f.CopyToAsync(ms, ctx.RequestAborted);
                data = ms.ToArray();
            }
            else
            {
                var read = await ProxyNet.ReadLimited(ctx.Request.Body, Settings.MaxFileBytes, ctx.RequestAborted);
                if (read == null) return Results.Text($"The file is larger than the limit ({Settings.MaxFileBytes:N0} bytes).\n", statusCode: 413);
                data = read;
            }
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) { return Results.Text(ex.Message + "\n", statusCode: ex.StatusCode); }

        bool envelope = q["envelope"].FirstOrDefault() is "1" or "true" or "json";
        DocumentResult r;
        try
        {
            var docOptions = new DocumentOptions
            {
                RemoveImages = q["removeImages"].FirstOrDefault() is "1" or "true" or "on",
                Watermark = q["watermark"].FirstOrDefault() is not ("0" or "false" or "off"),
                KeepTotals = q["amounts"].FirstOrDefault() is not "random",
            };
            string? password = ctx.Request.Headers["X-Fakeify-Password"].FirstOrDefault() ?? q["password"].FirstOrDefault();
            r = DocumentFakeifier.Fakeify(data, name, Options(ctx), docOptions, password);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or InvalidOperationException or IOException or System.Xml.XmlException)
        {
            Log("POST", "(file sent to /fakeify/file) " + name, 400, null, 0, sw, null, null, ex.Message);
            if (envelope)
            {
#pragma warning disable CS8620
                return Results.Json(new Dictionary<string, object?> { ["error"] = ex.Message }, ProxyJson.Default.DictionaryStringObject, statusCode: 400);
#pragma warning restore CS8620
            }
            return Results.Text("Could not fakeify the file: " + ex.Message + "\n", statusCode: 400);
        }

        string outName = DocumentFakeifier.FakeFileName(Path.GetFileName(name ?? "document"), r.Extension);
        if (Path.GetExtension(outName).Length == 0) outName += r.Extension;
        string type = ProxyEngine.DocumentContentType(r.Kind);
        Log("POST", "(file sent to /fakeify/file) " + (name ?? ""), 200, r.Kind.ToString(), r.Replaced, sw, Short(r.OriginalText), Short(r.FakeText), r.Warnings.Count > 0 ? string.Join(" ", r.Warnings) : null);

        if (envelope)
        {
            var env = new Dictionary<string, object?>
            {
                ["fileName"] = outName,
                ["contentType"] = type,
                ["format"] = r.Kind.ToString(),
                ["replaced"] = r.Replaced,
                ["summary"] = r.Summary(),
                ["warnings"] = r.Warnings.ToArray(),
                ["notes"] = r.Notes.ToArray(),
                ["originalText"] = r.OriginalText,
                ["text"] = r.FakeText,
                ["data"] = Convert.ToBase64String(r.Output),
            };
#pragma warning disable CS8620
            return Results.Json(env, ProxyJson.Default.DictionaryStringObject);
#pragma warning restore CS8620
        }
        ctx.Response.Headers["X-Fakeify-Format"] = r.Kind.ToString();
        ctx.Response.Headers["X-Fakeify-Replaced"] = r.Replaced.ToString();
        ctx.Response.Headers["X-Fakeify-Summary"] = Uri.EscapeDataString(r.Summary());
        if (r.Warnings.Count > 0) ctx.Response.Headers["X-Fakeify-Warning"] = Uri.EscapeDataString(string.Join(" ", r.Warnings));
        return Results.File(r.Output, type, outName);
    }

    private static string? Short(string s) => s.Length <= 200_000 ? s : null;

    private async Task<IResult> Forward(HttpContext ctx, string? url, string? methodOverride)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Log(ctx.Request.Method, url ?? "(no url)", 400, null, 0, sw, null, null, "Not a full http(s) URL");
            return Results.Text("Give a full http(s) URL, e.g. /proxy/https://api.example.com/items or /fetch?url=...\n", statusCode: 400);
        }

        byte[]? body = null;
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            body = ms.ToArray();
        }

        var headers = ctx.Request.Headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v ?? ""))).ToList();
        FakeOptions opts;
        DataFormat format;
        try
        {
            opts = Options(ctx);
            format = FakeEngine.ParseFormat(ctx.Request.Query["format"].FirstOrDefault());
        }
        catch (ArgumentException ex) { return Results.Text(ex.Message + "\n", statusCode: 400); }

        var call = new ProxyCall(methodOverride ?? ctx.Request.Method, uri, headers, body, ctx.Request.ContentType, opts, format);
        var result = await _engine.ForwardAsync(call, ctx.RequestAborted);

        Log(call.Method.ToUpperInvariant(), uri.ToString(), result.Status, result.Fake?.Format.ToString(), result.Fake?.ReplacedCount ?? 0, sw,
            result.OriginalBody, result.Fake != null ? result.Body : null, result.Fake == null ? result.Error : result.Fake.Warning);

        if (ctx.Request.Query["envelope"].FirstOrDefault() is "1" or "true" or "json" && result.Fake != null)
        {
            // Everything in one JSON object — handy for agents that don't see response headers.
            var env = new Dictionary<string, object?>
            {
                ["url"] = result.FinalUrl.ToString(),
                ["status"] = result.Status,
                ["contentType"] = result.ContentType,
                ["format"] = result.Fake.Format.ToString(),
                ["replaced"] = result.Fake.ReplacedCount,
                ["body"] = result.Body,
            };
#pragma warning disable CS8620 // nullability of the dictionary value type
            return Results.Json(env, ProxyJson.Default.DictionaryStringObject, statusCode: 200);
#pragma warning restore CS8620
        }

        foreach (var (k, v) in result.Headers)
        {
            if (ctx.Response.Headers.TryGetValue(k, out var existing)) ctx.Response.Headers[k] = Microsoft.Extensions.Primitives.StringValues.Concat(existing, v);
            else ctx.Response.Headers[k] = v;
        }
        // 204 No Content / 304 Not Modified (and HEAD) must not have a body — writing one throws and drops the connection.
        if (result.Status is 204 or 304 || HttpMethods.IsHead(ctx.Request.Method)) return Results.StatusCode(result.Status);
        if (result.BinaryBody != null)
        {
            ctx.Response.StatusCode = result.Status;
            ctx.Response.ContentType = result.ContentType ?? "application/octet-stream";
            ctx.Response.ContentLength = result.BinaryBody.Length;
            await ctx.Response.Body.WriteAsync(result.BinaryBody, ctx.RequestAborted);
            return Results.Empty;
        }
        return Results.Text(result.Body, result.ContentType ?? "text/plain; charset=utf-8", Encoding.UTF8, result.Status);
    }

    private void Log(string method, string url, int status, string? format, int replaced, Stopwatch sw, string? original, string? fake, string? error) =>
        Publish(new ProxyLogEntry(DateTime.Now, method, url, status, format, replaced, sw.ElapsedMilliseconds,
            original is { Length: <= MaxLoggedBody } ? original : null,
            fake is { Length: <= MaxLoggedBody } ? fake : null,
            error));

    private void Publish(ProxyLogEntry entry)
    {
        var handler = RequestCompleted;
        if (handler == null) return;
        try { handler(entry); }
        catch { /* A broken log listener must never break a request. */ }
    }

    /// <summary>The faking options: the app's current switches, or the server's default level, plus ?seed=.</summary>
    private FakeOptions DefaultOptions(int? seed)
    {
        if (Settings.OptionsProvider?.Invoke() is { } current) { current.Seed = seed; return current; }
        return Aggressiveness.ForLevel(Settings.Level, seed);
    }

    private FakeOptions Options(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        int? seed = int.TryParse(q["seed"].FirstOrDefault(), out var s) ? s : null;
        var o = int.TryParse(q["level"].FirstOrDefault(), out var l) ? Aggressiveness.ForLevel(Math.Clamp(l, 1, 5), seed) : DefaultOptions(seed);
        if (q["consistent"].FirstOrDefault() is "false" or "0") o.ConsistentValues = false;
        if (q["keys"].FirstOrDefault() is "fake" or "false" or "0") o.PreserveKeys = false;
        foreach (var sw in Aggressiveness.Switches)
            if (q[sw.Id].FirstOrDefault() is { } v) sw.Set(o, v is "1" or "true" or "on");
        return o;
    }

    private static string QueryWithout(IQueryCollection q, params string[] drop)
    {
        var parts = q.Where(kv => !drop.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            .SelectMany(kv => kv.Value.Select(v => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(v ?? "")));
        var s = string.Join("&", parts);
        return s.Length == 0 ? "" : "?" + s;
    }
}
