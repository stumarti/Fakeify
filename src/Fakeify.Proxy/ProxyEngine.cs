using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Fakeify.Core;
using Fakeify.Documents;

namespace Fakeify.Proxy;

/// <summary>A request an agent wants to make, as received by the API endpoints or the proxy port.</summary>
public sealed record ProxyCall(
    string Method,
    Uri Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    byte[]? Body,
    string? ContentType,
    FakeOptions Options,
    DataFormat Format = DataFormat.Auto);

/// <summary>What to send back to the agent.</summary>
public sealed record ProxyResult(
    int Status,
    string? ContentType,
    string Body,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    FakeResult? Fake,
    string? OriginalBody,
    string? Error,
    Uri FinalUrl,
    long Milliseconds)
{
    /// <summary>Set instead of <see cref="Body"/> when the response was a document (PDF, Word, Excel …) that was faked.</summary>
    public byte[]? BinaryBody { get; init; }

    /// <summary>What was done to the document, when <see cref="BinaryBody"/> is set.</summary>
    public string? DocumentSummary { get; init; }
}

/// <summary>
/// Sends agents' requests to live sites and fakes the responses. Handles the upstream proxy (system, custom or none,
/// with Windows or explicit login), signing in as the current Windows user, saved per-site logins, cookies, redirects
/// (followed here so every hop is checked) and the private-network block.
/// </summary>
public sealed class ProxyEngine : IDisposable
{
    private static readonly HashSet<string> SkipRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authorization", "Proxy-Authenticate", "Transfer-Encoding",
        "TE", "Trailer", "Upgrade", "Content-Length", "Content-Type", "Accept-Encoding", "X-Fakeify-Key", "Expect",
    };

    // Response headers worth passing back. Everything else (tracking ids, server details) is dropped.
    private static readonly HashSet<string> PassResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache-Control", "Content-Language", "Link", "X-Total-Count", "X-RateLimit-Limit", "X-RateLimit-Remaining", "Retry-After",
        "WWW-Authenticate",
    };

    private readonly ProxySettings _settings;
    private readonly HttpClient _client;
    private readonly IWebProxy? _upstreamProxy;

    // Hosts of upstream proxies in use. Connections to them are allowed even on private addresses
    // (company proxies usually are); the real target was checked before the request was sent.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _proxyHosts = new(StringComparer.OrdinalIgnoreCase);

    public ProxyEngine(ProxySettings settings)
    {
        _settings = settings;
        var handler = CreateHandler(settings, _proxyHosts);
        _upstreamProxy = handler.UseProxy ? handler.Proxy ?? HttpClient.DefaultProxy : null;
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds) };
    }

    private void NoteUpstreamProxy(Uri target)
    {
        if (_upstreamProxy == null) return;
        try
        {
            if (_upstreamProxy.IsBypassed(target)) return;
            if (_upstreamProxy.GetProxy(target) is { } p && p != target) _proxyHosts[p.IdnHost] = true;
        }
        catch { /* PAC script errors etc.: the connection check still applies */ }
    }

    public void Dispose() => _client.Dispose();

    public async Task<ProxyResult> ForwardAsync(ProxyCall call, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var uri = call.Url;

        ProxyResult Fail(int status, string message, string? original = null) =>
            new(status, "text/plain; charset=utf-8", message.TrimEnd() + "\n", Array.Empty<KeyValuePair<string, string>>(), null, original, message.Trim(), uri, sw.ElapsedMilliseconds);

        if (uri.Scheme is not ("http" or "https"))
            return Fail(400, "Only http and https URLs can be fetched.");

        var method = new HttpMethod(call.Method.ToUpperInvariant());
        byte[]? body = call.Body;
        string firstOrigin = uri.GetLeftPart(UriPartial.Authority);
        HttpResponseMessage? resp = null;

        try
        {
            for (int hop = 0; ; hop++)
            {
                if (!_settings.HostAllowed(uri.Host)) return Fail(403, $"Host {uri.Host} is not in the allowed hosts list.");
                if (await CheckTargetAsync(uri, ct) is { } blocked) return Fail(403, blocked);

                NoteUpstreamProxy(uri);
                using var req = BuildRequest(method, uri, call, body, sameOrigin: uri.GetLeftPart(UriPartial.Authority) == firstOrigin);
                resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

                int code = (int)resp.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null && hop < 5)
                {
                    var next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(uri, resp.Headers.Location);
                    if (code == 303 || (code is 301 or 302 && method == HttpMethod.Post)) { method = HttpMethod.Get; body = null; }
                    resp.Dispose();
                    resp = null;
                    uri = next;
                    continue;
                }
                break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or SocketException)
        {
            resp?.Dispose();
            string msg = ex.InnerException?.Message ?? ex.Message;
            if (ex.Message.StartsWith("Blocked")) msg = ex.Message;
            if (msg.StartsWith("Blocked")) return Fail(403, msg);
            if (ex is TaskCanceledException && !ct.IsCancellationRequested) return Fail(504, $"The site didn't answer within {_settings.TimeoutSeconds} s.");
            if (resp == null && msg.Contains("407")) return Fail(502, "The upstream proxy refused the login (407). Check the proxy user name/password, or the Windows login setting.");
            return Fail(502, "Upstream request failed: " + msg);
        }

        using (resp)
        {
            string? contentType = resp.Content.Headers.ContentType?.ToString();
            if (resp.Content.Headers.ContentLength > _settings.MaxBytes)
                return Fail(413, $"The response is larger than the limit ({_settings.MaxBytes:N0} bytes).");

            var bytes = await ProxyNet.ReadLimited(await resp.Content.ReadAsStreamAsync(ct), _settings.MaxBytes, ct);
            if (bytes == null) return Fail(413, $"The response is larger than the limit ({_settings.MaxBytes:N0} bytes).");
            if (!ProxyNet.IsTextual(contentType, bytes))
            {
                if (_settings.FakeDocuments && DocumentFakeifier.Detect(bytes, uri.AbsolutePath) != DocumentKind.Unknown)
                    return FakeDocumentResponse(resp, uri, bytes, contentType, call, sw);
                return Fail(415, $"The site returned binary content ({contentType ?? "unknown type"}). Fakeify only passes on text it can fake.");
            }

            string original = ProxyNet.Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
            FakeResult r;
            try { r = FakeEngine.FakeBody(original, contentType, call.Options, call.Format); }
            catch (Exception ex) { return Fail(502, "Could not fakeify the response: " + ex.Message, original); }

            var headers = new List<KeyValuePair<string, string>>
            {
                new("X-Fakeify-Format", r.Format.ToString()),
                new("X-Fakeify-Replaced", r.ReplacedCount.ToString()),
                new("X-Fakeify-Upstream-Status", ((int)resp.StatusCode).ToString()),
            };
            if (r.Warning != null) headers.Add(new("X-Fakeify-Warning", r.Warning.Replace("\n", " ")));
            if (uri != call.Url) headers.Add(new("X-Fakeify-Final-Url", uri.ToString()));
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            {
                if (PassResponseHeaders.Contains(h.Key) || (_settings.PassCookies && h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)))
                    foreach (var v in h.Value) headers.Add(new(h.Key, v));
            }

            return new ProxyResult((int)resp.StatusCode, contentType, r.Output, headers, r, original, r.Warning, uri, sw.ElapsedMilliseconds);
        }
    }

    private ProxyResult FakeDocumentResponse(HttpResponseMessage resp, Uri uri, byte[] bytes, string? contentType, ProxyCall call, Stopwatch sw)
    {
        DocumentResult d;
        try { d = DocumentFakeifier.Fakeify(bytes, Path.GetFileName(uri.AbsolutePath), call.Options); }
        catch (Exception ex)
        {
            return new ProxyResult(502, "text/plain; charset=utf-8", "Could not fakeify the document: " + ex.Message + "\n", Array.Empty<KeyValuePair<string, string>>(),
                null, null, ex.Message, uri, sw.ElapsedMilliseconds);
        }
        var headers = new List<KeyValuePair<string, string>>
        {
            new("X-Fakeify-Format", d.Kind.ToString()),
            new("X-Fakeify-Replaced", d.Replaced.ToString()),
            new("X-Fakeify-Upstream-Status", ((int)resp.StatusCode).ToString()),
        };
        if (d.Warnings.Count > 0) headers.Add(new("X-Fakeify-Warning", string.Join(" ", d.Warnings).Replace("\n", " ")));
        if (uri != call.Url) headers.Add(new("X-Fakeify-Final-Url", uri.ToString()));
        var name = Path.GetFileName(uri.AbsolutePath);
        if (name.Length > 0) headers.Add(new("Content-Disposition", $"inline; filename=\"{DocumentFakeifier.FakeFileName(name, d.Extension).Replace("\"", "")}\""));
        var fake = new FakeResult(d.FakeText, DataFormat.PlainText, d.Replaced, d.Warnings.Count > 0 ? string.Join(" ", d.Warnings) : null);
        return new ProxyResult((int)resp.StatusCode, contentType ?? DocumentContentType(d.Kind), "", headers, fake, d.OriginalText, fake.Warning, uri, sw.ElapsedMilliseconds)
        {
            BinaryBody = d.Output,
            DocumentSummary = d.Summary(),
        };
    }

    public static string DocumentContentType(DocumentKind kind) => kind switch
    {
        DocumentKind.Pdf => "application/pdf",
        DocumentKind.Word => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        DocumentKind.Excel => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        DocumentKind.PowerPoint => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    // ───────────────────────────── request building ─────────────────────────────

    private HttpRequestMessage BuildRequest(HttpMethod method, Uri uri, ProxyCall call, byte[]? body, bool sameOrigin)
    {
        var req = new HttpRequestMessage(method, uri);
        if (body is { Length: > 0 } && method != HttpMethod.Get && method != HttpMethod.Head)
        {
            req.Content = new ByteArrayContent(body);
            if (call.ContentType != null) req.Content.Headers.TryAddWithoutValidation("Content-Type", call.ContentType);
        }

        foreach (var (name, value) in call.Headers)
        {
            if (SkipRequestHeaders.Contains(name) || name.StartsWith("X-Forwarded", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("X-Fakeify", StringComparison.OrdinalIgnoreCase))
                continue;
            // The agent's own credentials only go to the site it asked for, never to a site it was redirected to.
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && !sameOrigin) continue;
            if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) && (!_settings.PassCookies || !sameOrigin)) continue;
            if (!req.Headers.TryAddWithoutValidation(name, value)) req.Content?.Headers.TryAddWithoutValidation(name, value);
        }

        // Saved logins for this site, unless the agent already sent its own.
        var saved = _settings.Credentials.FirstOrDefault(c => c.Kind != SiteCredentialKind.WindowsLogin && c.Matches(uri));
        if (saved != null)
        {
            switch (saved.Kind)
            {
                case SiteCredentialKind.Bearer when req.Headers.Authorization == null:
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saved.ResolvedSecret);
                    break;
                case SiteCredentialKind.Basic when req.Headers.Authorization == null:
                    req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{saved.Name}:{saved.ResolvedSecret}")));
                    break;
                case SiteCredentialKind.Header when !string.IsNullOrWhiteSpace(saved.Name) && !req.Headers.Contains(saved.Name):
                    req.Headers.TryAddWithoutValidation(saved.Name, saved.ResolvedSecret);
                    break;
            }
        }

        if (!req.Headers.UserAgent.Any()) req.Headers.TryAddWithoutValidation("User-Agent", "Fakeify/1.0 (+https://github.com/stumarti/Fakeify)");
        return req;
    }

    /// <summary>Refuse localhost / private targets unless allowed. Returns a reason, or null if the target is fine.</summary>
    private async Task<string?> CheckTargetAsync(Uri uri, CancellationToken ct)
    {
        if (_settings.AllowPrivate) return null;
        string host = uri.IdnHost;
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) addresses = new[] { literal };
        else
        {
            try { addresses = await Dns.GetHostAddressesAsync(host, ct); }
            catch (SocketException)
            {
                // Through an upstream proxy the name may only resolve there; let the proxy decide.
                // Without one, the connection fails anyway.
                return null;
            }
        }
        if (addresses.Length > 0 && addresses.All(ProxyNet.IsPrivate))
            return $"Blocked: {uri.Host} is a private or local address. Allow localhost / private sites to reach it.";
        return null;
    }

    // ───────────────────────────── handler ─────────────────────────────

    private static SocketsHttpHandler CreateHandler(ProxySettings s, System.Collections.Concurrent.ConcurrentDictionary<string, bool> proxyHosts)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = false,              // followed in ForwardAsync so every hop is checked
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(Math.Min(15, s.TimeoutSeconds)),
            Credentials = new SiteSignIn(s),
            PreAuthenticate = false,
        };

        ICredentials? proxyLogin = !string.IsNullOrEmpty(s.UpstreamProxyUser)
            ? MakeCredential(s.UpstreamProxyUser!, s.UpstreamProxyPassword ?? "")
            : s.UpstreamProxyWindowsLogin ? CredentialCache.DefaultCredentials : null;

        string mode = (s.UpstreamProxy ?? "system").Trim();
        if (mode.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            handler.UseProxy = false;
        }
        else if (mode.Length == 0 || mode.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            // Windows proxy settings (including auto-config scripts) and HTTP(S)_PROXY / NO_PROXY.
            handler.UseProxy = true;
            handler.DefaultProxyCredentials = proxyLogin;
        }
        else
        {
            if (!mode.Contains("://")) mode = "http://" + mode;
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(new Uri(mode)) { BypassProxyOnLocal = true, Credentials = proxyLogin };
        }

        handler.ConnectCallback = async (ctx, ct) =>
        {
            // Direct connections are checked after DNS so a public name pointing at 10.x / 127.x / 169.254.x is blocked too.
            // Connections to the upstream proxy itself (often on a private address) are allowed; the target was checked before.
            bool toProxy = proxyHosts.ContainsKey(ctx.DnsEndPoint.Host);
            var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(a => toProxy || s.AllowPrivate || !ProxyNet.IsPrivate(a)).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException($"Blocked: {ctx.DnsEndPoint.Host} resolves to a private or local address. Allow localhost / private sites to reach it.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        };
        return handler;
    }

    private static NetworkCredential MakeCredential(string user, string password)
    {
        int slash = user.IndexOf('\\');
        return slash > 0 ? new NetworkCredential(user[(slash + 1)..], password, user[..slash]) : new NetworkCredential(user, password);
    }

    /// <summary>
    /// Offers the current Windows user's login (Kerberos / NTLM) — only to intranet sites or the hosts you listed,
    /// never to any site that happens to ask, so your login can't be harvested by an arbitrary page.
    /// </summary>
    private sealed class SiteSignIn : ICredentials
    {
        private static readonly string[] IntranetSuffixes = { ".local", ".lan", ".corp", ".internal", ".intranet", ".home.arpa", ".localdomain" };
        private readonly ProxySettings _s;

        public SiteSignIn(ProxySettings s) => _s = s;

        public NetworkCredential? GetCredential(Uri uri, string authType)
        {
            if (!authType.Equals("Negotiate", StringComparison.OrdinalIgnoreCase)
                && !authType.Equals("NTLM", StringComparison.OrdinalIgnoreCase)
                && !authType.Equals("Kerberos", StringComparison.OrdinalIgnoreCase))
                return null;
            bool allowed = (_s.WindowsLogin && WindowsLoginAllowed(uri.Host))
                           || _s.Credentials.Any(c => c.Kind == SiteCredentialKind.WindowsLogin && c.Matches(uri));
            return allowed ? CredentialCache.DefaultNetworkCredentials : null;
        }

        private bool WindowsLoginAllowed(string host)
        {
            if (_s.WindowsLoginHosts.Length > 0) return _s.WindowsLoginHosts.Any(p => SiteCredential.HostMatches(p, host));
            if (!host.Contains('.')) return true;                                   // http://intranet/
            if (IntranetSuffixes.Any(sfx => host.EndsWith(sfx, StringComparison.OrdinalIgnoreCase))) return true;
            return IPAddress.TryParse(host, out var ip) && ProxyNet.IsPrivate(ip);
        }
    }
}
