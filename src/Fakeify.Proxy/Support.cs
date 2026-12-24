using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace Fakeify.Proxy;

[JsonSerializable(typeof(Dictionary<string, object?>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string[]))]
internal partial class ProxyJson : JsonSerializerContext;

public sealed class ProxySettings
{
    public string Urls { get; init; } = "http://127.0.0.1:5577";
    public string? ApiKey { get; init; }
    public string[] AllowedHosts { get; init; } = Array.Empty<string>();
    public bool AllowPrivate { get; init; }
    public long MaxBytes { get; init; } = 10 * 1024 * 1024;
    public int TimeoutSeconds { get; init; } = 30;

    /// <summary>Fake PDF, Word, Excel and PowerPoint responses (returned as a fake copy of the file) instead of refusing them.</summary>
    public bool FakeDocuments { get; init; } = true;

    /// <summary>Largest file accepted by POST /fakeify/file.</summary>
    public long MaxFileBytes { get; init; } = 50 * 1024 * 1024;

    // ── Outgoing connections ──────────────────────────────────

    /// <summary>"system" (Windows proxy settings / HTTP(S)_PROXY, default), "none", or a proxy URL like http://proxy.corp:8080.</summary>
    public string UpstreamProxy { get; init; } = "system";

    /// <summary>Proxy login. Leave empty to use the current Windows login (see <see cref="UpstreamProxyWindowsLogin"/>). "DOMAIN\user" works.</summary>
    public string? UpstreamProxyUser { get; init; }
    public string? UpstreamProxyPassword { get; init; }

    /// <summary>Log in to the upstream proxy as the current Windows user when no user name is given (default on).</summary>
    public bool UpstreamProxyWindowsLogin { get; init; } = true;

    // ── Signing in to sites ───────────────────────────────────

    /// <summary>Sign in as the current Windows user (Kerberos / NTLM) when an intranet site — or one in <see cref="WindowsLoginHosts"/> — asks.</summary>
    public bool WindowsLogin { get; init; }

    /// <summary>Hosts that may receive the Windows login ("intranet", "*.corp.example.com"). Empty = intranet names and private addresses only.</summary>
    public string[] WindowsLoginHosts { get; init; } = Array.Empty<string>();

    /// <summary>Forward the agent's Cookie header and pass Set-Cookie back to it (same site only).</summary>
    public bool PassCookies { get; init; }

    /// <summary>Saved per-site logins, added when the agent didn't send its own.</summary>
    public IReadOnlyList<SiteCredential> Credentials { get; init; } = Array.Empty<SiteCredential>();

    // ── Proxy mode (agents set HTTP_PROXY / HTTPS_PROXY to Fakeify) ──

    /// <summary>Port for proxy mode, e.g. 5578. Null = off.</summary>
    public int? ProxyPort { get; init; }

    /// <summary>Fake HTTPS too, using a local Fakeify certificate the agent must trust. Off: HTTPS requests are refused (never tunnelled unfaked).</summary>
    public bool InterceptHttps { get; init; } = true;

    /// <summary>Where the local certificate authority is kept. Null = the Windows certificate store (Windows) or ~/.fakeify/fakeify-ca.pfx.</summary>
    public string? CaFile { get; init; }

    /// <summary>Address the proxy port listens on — the same as the API (127.0.0.1 unless other computers are allowed).</summary>
    public System.Net.IPAddress BindAddress =>
        Urls.Contains("0.0.0.0") || Urls.Contains("://*") || Urls.Contains("://+") || Urls.Contains("[::]") ? System.Net.IPAddress.Any : System.Net.IPAddress.Loopback;

    /// <summary>When set (the Windows app), supplies the current switches for requests that don't pass ?level=.</summary>
    public Func<Fakeify.Core.FakeOptions>? OptionsProvider { get; init; }

    /// <summary>Default aggressiveness for requests that don't pass ?level= (1–5).</summary>
    public int Level { get; init; } = Fakeify.Core.Aggressiveness.Default;

    public bool HostAllowed(string host) =>
        AllowedHosts.Length == 0 || AllowedHosts.Any(p =>
            p.StartsWith("*.") ? host.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase) || host.Equals(p[2..], StringComparison.OrdinalIgnoreCase)
                               : host.Equals(p, StringComparison.OrdinalIgnoreCase));

    public static ProxySettings Load(string[] args)
    {
        string? Get(string name)
        {
            // --api-key value  or  FAKEIFY_API_KEY
            string flag = "--" + name.ToLowerInvariant().Replace('_', '-');
            int i = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < args.Length) return args[i + 1];
            return Environment.GetEnvironmentVariable("FAKEIFY_" + name);
        }
        string? port = Get("PORT");
        return new ProxySettings
        {
            Urls = Get("URLS") ?? (port != null ? $"http://127.0.0.1:{port}" : "http://127.0.0.1:5577"),
            ApiKey = Get("API_KEY"),
            AllowedHosts = (Get("ALLOWED_HOSTS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            AllowPrivate = Get("ALLOW_PRIVATE") is "1" or "true" or "True" or "yes",
            MaxBytes = long.TryParse(Get("MAX_BYTES"), out var mb) ? mb : 10 * 1024 * 1024,
            TimeoutSeconds = int.TryParse(Get("TIMEOUT"), out var t) ? t : 30,
            FakeDocuments = Get("FAKE_DOCUMENTS") is not ("0" or "false" or "False" or "no"),
            MaxFileBytes = long.TryParse(Get("MAX_FILE_BYTES"), out var mfb) ? mfb : 50 * 1024 * 1024,
            Level = int.TryParse(Get("LEVEL"), out var lv) ? Math.Clamp(lv, 1, 5) : Fakeify.Core.Aggressiveness.Default,
            UpstreamProxy = Get("UPSTREAM_PROXY") ?? "system",
            UpstreamProxyUser = Get("UPSTREAM_PROXY_USER"),
            UpstreamProxyPassword = Get("UPSTREAM_PROXY_PASSWORD"),
            UpstreamProxyWindowsLogin = Get("UPSTREAM_PROXY_WINDOWS_LOGIN") is not ("0" or "false" or "False" or "no"),
            WindowsLogin = Get("WINDOWS_LOGIN") is "1" or "true" or "True" or "yes",
            WindowsLoginHosts = (Get("WINDOWS_LOGIN_HOSTS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            PassCookies = Get("PASS_COOKIES") is "1" or "true" or "True" or "yes",
            Credentials = Get("CREDENTIALS") is { Length: > 0 } credFile ? SiteCredential.LoadFile(credFile) : Array.Empty<SiteCredential>(),
            ProxyPort = int.TryParse(Get("PROXY_PORT"), out var pp) ? pp : null,
            InterceptHttps = Get("INTERCEPT_HTTPS") is not ("0" or "false" or "False" or "no"),
            CaFile = Get("CA_FILE"),
        };
    }
}

internal static class ProxyNet
{
    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding", "TE", "Trailer", "Upgrade",
        "Content-Length", "Accept-Encoding", "X-Fakeify-Key", "Cookie",
    };

    // Response headers worth passing back. Everything else (cookies, tracking ids, server details) is dropped.
    private static readonly HashSet<string> PassThrough = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache-Control", "Content-Language", "Link", "X-Total-Count", "X-RateLimit-Limit", "X-RateLimit-Remaining", "Retry-After",
    };

    public static bool SkipRequestHeader(string name) =>
        HopByHop.Contains(name) || name.StartsWith("X-Forwarded", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase);

    public static bool PassResponseHeader(string name) => PassThrough.Contains(name);

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)            // link-local / cloud metadata
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // carrier-grade NAT
            || b[0] >= 224;                             // multicast / reserved
    }

    public static async Task<byte[]?> ReadLimited(Stream s, long max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > max) return null;
        }
        return ms.ToArray();
    }

    public static bool IsTextual(string? contentType, byte[] body)
    {
        string c = (contentType ?? "").ToLowerInvariant();
        if (c.StartsWith("text/") || c.Contains("json") || c.Contains("xml") || c.Contains("yaml") || c.Contains("csv")
            || c.Contains("x-www-form-urlencoded") || c.Contains("graphql") || c.Contains("sql") || c.Contains("toml"))
            return true;
        if (c.StartsWith("image/") || c.StartsWith("audio/") || c.StartsWith("video/") || c.Contains("octet-stream") || c.Contains("pdf") || c.Contains("zip"))
            return false;
        // Unknown type: sniff for binary bytes.
        int sample = Math.Min(body.Length, 4096);
        for (int i = 0; i < sample; i++) if (body[i] == 0) return false;
        return true;
    }

    public static string Decode(byte[] bytes, string? charset)
    {
        try { if (!string.IsNullOrEmpty(charset)) return Encoding.GetEncoding(charset.Trim('"')).GetString(bytes); }
        catch { /* fall back to UTF-8 */ }
        return Encoding.UTF8.GetString(bytes);
    }
}

internal static class ProxyHelp
{
    public static string Text(HttpRequest r)
    {
        string b = $"{r.Scheme}://{r.Host}";
        return $"""
            Fakeify web service
            ===================
            Call live URLs through Fakeify and get the response back with every value replaced by realistic
            fake data (same structure, same types). Built for giving AI agents realistic data without real data.

            Proxy a URL (any method; request body and headers are forwarded):
              GET  {b}/proxy/https://api.example.com/users/42
              POST {b}/fetch?url=https://api.example.com/search&method=POST

            Fake something you already have:
              POST {b}/fakeify?format=csv        (body = your data; format optional, auto-detected)

            Options (query string):
              seed=42          reproducible output
              consistent=false don't map repeated values to the same fake value
              keys=fake        also fake keys that are data (emails, IDs, UUIDs…)
              level=1..5       aggressiveness: 1 Light, 2 Gentle, 3 Balanced, 4 Aggressive, 5 Maximum
              replaceAllWords=on, renameAllKeys=on, …   flip single switches (see the manual)
              format=json      force a format (json, jsonl, xml, html, csv, tsv, yaml, env, sql, md, query, text)
              envelope=json    return an object with url, status, contentType, format, replaced and body as JSON

            Response headers: X-Fakeify-Format, X-Fakeify-Replaced, X-Fakeify-Upstream-Status.
            Documents (PDF, Word, Excel, PowerPoint) are faked too and come back as a fake copy of the file.
            Other binary responses (images, zips) are refused rather than passed through.

            Fake a document you have (download the fake copy, or open {b}/documents in a browser):
              POST {b}/fakeify/file?name=statement.pdf   (body = the file, or a multipart form with a "file" field)
                   removeImages=1, watermark=0, amounts=random, envelope=json (JSON with summary, warnings, text, base64 data)
            Private/local network targets are blocked unless FAKEIFY_ALLOW_PRIVATE=true.

            """;
    }
}
