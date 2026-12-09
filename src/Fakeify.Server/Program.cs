using System.Net;
using System.Net.Sockets;
using System.Text;
using Fakeify.Core;
using Fakeify.Server;

// Fakeify web service: agents call live URLs *through* Fakeify and get back a response with
// the same structure and types, but every value replaced with realistic fake data.
//
//   GET  /proxy/https://api.example.com/users/42        → faked response body
//   ANY  /fetch?url=https://api.example.com/users&method=POST   (body forwarded)
//   POST /fakeify?format=csv                            → fake the request body itself
//
// Settings (environment variables or --key value arguments):
//   FAKEIFY_URLS           listen address, default http://127.0.0.1:5577
//   FAKEIFY_API_KEY        if set, callers must send header "X-Fakeify-Key" (or ?key=)
//   FAKEIFY_ALLOWED_HOSTS  optional comma list of upstream hosts (e.g. api.github.com,*.example.com)
//   FAKEIFY_ALLOW_PRIVATE  "true" to allow localhost / private network targets (off by default)
//   FAKEIFY_MAX_BYTES      largest upstream body to read, default 10485760 (10 MB)
//   FAKEIFY_TIMEOUT        upstream timeout in seconds, default 30

var settings = Settings.Load(args);
var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls(settings.Urls);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(settings);
builder.Services.AddHttpClient("upstream", c => c.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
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
            var allowed = addresses.Where(a => settings.AllowPrivate || !Net.IsPrivate(a)).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException($"Blocked: {ctx.DnsEndPoint.Host} resolves to a private or local address. Set FAKEIFY_ALLOW_PRIVATE=true to allow it.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    });

var app = builder.Build();

// ── API key check ─────────────────────────────────────────────
app.Use(async (ctx, next) =>
{
    if (settings.ApiKey is { Length: > 0 } key && ctx.Request.Path != "/" && ctx.Request.Path != "/health")
    {
        string? given = ctx.Request.Headers["X-Fakeify-Key"].FirstOrDefault() ?? ctx.Request.Query["key"].FirstOrDefault();
        if (given != key)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("Missing or wrong X-Fakeify-Key header.\n");
            return;
        }
    }
    await next();
});

app.MapGet("/", (HttpContext ctx) => Results.Text(Help.Text(ctx.Request), "text/plain; charset=utf-8"));
app.MapGet("/health", () => Results.Text("ok"));

// ── Fake a body you send ──────────────────────────────────────
app.MapPost("/fakeify", async (HttpContext ctx) =>
{
    string body = await new StreamReader(ctx.Request.Body, Encoding.UTF8).ReadToEndAsync();
    var opts = Options(ctx);
    FakeResult r;
    try
    {
        var fmt = FakeEngine.ParseFormat(ctx.Request.Query["format"].FirstOrDefault());
        r = fmt == DataFormat.Auto ? FakeEngine.FakeBody(body, ctx.Request.ContentType, opts) : FakeEngine.Fakeify(body, fmt, opts);
    }
    catch (Exception ex) { return Results.Text("Could not fakeify: " + ex.Message + "\n", statusCode: 400); }
    Annotate(ctx, r);
    return Results.Text(r.Output, ctx.Request.ContentType ?? "text/plain; charset=utf-8");
});

// ── Proxy a live URL and fake the response ───────────────────
app.Map("/fetch", (HttpContext ctx, IHttpClientFactory http) =>
    Proxy(ctx, http, ctx.Request.Query["url"].FirstOrDefault(), ctx.Request.Query["method"].FirstOrDefault()));

app.Map("/proxy/{**target}", (HttpContext ctx, IHttpClientFactory http, string target) =>
{
    // Kestrel can collapse "https://" to "https:/" in paths — put it back, and pass the query string through.
    target = System.Text.RegularExpressions.Regex.Replace(target, @"^(https?):/+", "$1://");
    if (!target.Contains("://")) target = "https://" + target;
    var qs = QueryWithout(ctx.Request.Query, "key", "seed", "consistent", "format", "envelope");
    return Proxy(ctx, http, target + qs, null);
});

app.Run();

// ───────────────────────────── helpers ─────────────────────────────

async Task<IResult> Proxy(HttpContext ctx, IHttpClientFactory http, string? url, string? methodOverride)
{
    if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        return Results.Text("Give a full http(s) URL, e.g. /proxy/https://api.example.com/items or /fetch?url=...\n", statusCode: 400);
    if (!settings.HostAllowed(uri.Host))
        return Results.Text($"Host {uri.Host} is not in FAKEIFY_ALLOWED_HOSTS.\n", statusCode: 403);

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
        if (Net.SkipRequestHeader(h.Key)) continue;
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
        var msg = ex.InnerException?.Message ?? ex.Message;
        bool blocked = msg.StartsWith("Blocked") || ex.Message.StartsWith("Blocked");
        return Results.Text((blocked ? "" : "Upstream request failed: ") + (blocked ? (ex.InnerException?.Message ?? ex.Message) : msg) + "\n",
            statusCode: blocked ? 403 : ex is TaskCanceledException ? 504 : 502);
    }

    using (resp)
    {
        string? contentType = resp.Content.Headers.ContentType?.ToString();
        ctx.Response.Headers["X-Fakeify-Upstream-Status"] = ((int)resp.StatusCode).ToString();

        if (resp.Content.Headers.ContentLength > settings.MaxBytes)
            return Results.Text($"Upstream body is larger than FAKEIFY_MAX_BYTES ({settings.MaxBytes:N0} bytes).\n", statusCode: 413);

        var bytes = await Net.ReadLimited(await resp.Content.ReadAsStreamAsync(ctx.RequestAborted), settings.MaxBytes, ctx.RequestAborted);
        if (bytes == null) return Results.Text($"Upstream body is larger than FAKEIFY_MAX_BYTES ({settings.MaxBytes:N0} bytes).\n", statusCode: 413);

        if (!Net.IsTextual(contentType, bytes))
            return Results.Text($"Upstream returned binary content ({contentType ?? "unknown type"}). Fakeify only passes through text it can fake.\n", statusCode: 415);

        string body = Net.Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
        var opts = Options(ctx);
        FakeResult r;
        try
        {
            var fmt = FakeEngine.ParseFormat(ctx.Request.Query["format"].FirstOrDefault());
            r = FakeEngine.FakeBody(body, contentType, opts, fmt);
        }
        catch (Exception ex) { return Results.Text("Could not fakeify the response: " + ex.Message + "\n", statusCode: 502); }

        Annotate(ctx, r);
        foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            if (Net.PassResponseHeader(h.Key)) ctx.Response.Headers[h.Key] = h.Value.ToArray();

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
            return Results.Json(env, ServerJson.Default.DictionaryStringObject, statusCode: 200);
#pragma warning restore CS8620
        }

        return Results.Text(r.Output, contentType ?? "text/plain; charset=utf-8", Encoding.UTF8, (int)resp.StatusCode);
    }
}

FakeOptions Options(HttpContext ctx) => new()
{
    Seed = int.TryParse(ctx.Request.Query["seed"].FirstOrDefault(), out var s) ? s : null,
    ConsistentValues = ctx.Request.Query["consistent"].FirstOrDefault() is not ("false" or "0"),
};

static void Annotate(HttpContext ctx, FakeResult r)
{
    ctx.Response.Headers["X-Fakeify-Format"] = r.Format.ToString();
    ctx.Response.Headers["X-Fakeify-Replaced"] = r.ReplacedCount.ToString();
    if (r.Warning != null) ctx.Response.Headers["X-Fakeify-Warning"] = r.Warning.Replace("\n", " ");
}

static string QueryWithout(IQueryCollection q, params string[] drop)
{
    var parts = q.Where(kv => !drop.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
        .SelectMany(kv => kv.Value.Select(v => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(v ?? "")));
    var s = string.Join("&", parts);
    return s.Length == 0 ? "" : "?" + s;
}
