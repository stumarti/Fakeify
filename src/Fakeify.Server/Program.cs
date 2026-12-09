using Fakeify.Proxy;

// Standalone Fakeify web service. The same server can also be started from the Windows app.
//
// Settings (environment variables or --name value arguments):
//   FAKEIFY_URLS           listen address, default http://127.0.0.1:5577   (--urls)
//   FAKEIFY_PORT           shortcut for http://127.0.0.1:<port>               (--port)
//   FAKEIFY_API_KEY        if set, callers must send header "X-Fakeify-Key"   (--api-key)
//   FAKEIFY_ALLOWED_HOSTS  optional comma list of upstream hosts (e.g. api.github.com,*.example.com)
//   FAKEIFY_ALLOW_PRIVATE  "true" to allow localhost / private network targets (off by default)
//   FAKEIFY_MAX_BYTES      largest upstream body to read, default 10485760 (10 MB)
//   FAKEIFY_TIMEOUT        upstream timeout in seconds, default 30
//   FAKEIFY_LEVEL          default aggressiveness 1-5
//   FAKEIFY_PROXY_PORT     also act as an HTTP/HTTPS proxy on this port (agents set HTTP_PROXY / HTTPS_PROXY)
//   FAKEIFY_INTERCEPT_HTTPS  "false" to refuse HTTPS in proxy mode instead of faking it (default true)
//   FAKEIFY_CA_FILE        where to keep the local certificate authority (default: Windows store, or ~/.fakeify/)
//   FAKEIFY_UPSTREAM_PROXY "system" (default), "none" or http://proxy:port
//   FAKEIFY_UPSTREAM_PROXY_USER / _PASSWORD   proxy login (default: current Windows login)
//   FAKEIFY_WINDOWS_LOGIN  "true" to sign in to intranet sites as the current Windows user
//   FAKEIFY_WINDOWS_LOGIN_HOSTS  hosts allowed to receive that login (default: intranet names / private IPs)
//   FAKEIFY_PASS_COOKIES   "true" to pass cookies both ways
//   FAKEIFY_CREDENTIALS    JSON file of saved logins: [{"site":"api.x.com","kind":"Bearer","secret":"env:X_TOKEN"}]

var settings = ProxySettings.Load(args);
await using var host = ProxyHost.Create(settings, args, consoleLogging: true);
host.RequestCompleted += e =>
    Console.WriteLine($"{e.Time:HH:mm:ss} {e.Status} {e.Method,-6} {e.Url}  {(e.Error ?? $"{e.Format}, {e.Replaced} values faked")} ({e.Milliseconds} ms)");

Console.WriteLine($"Fakeify server listening on {settings.Urls}");
Console.WriteLine($"  Agents: {host.BaseUrl}/proxy/https://<any url>");
if (host.ProxyUrl != null)
{
    Console.WriteLine($"  Proxy mode: HTTP_PROXY / HTTPS_PROXY = {host.ProxyUrl}{(string.IsNullOrEmpty(settings.ApiKey) ? "" : "  (log in as fakeify:<API key>)")}");
    if (host.CertificateAuthority is { } ca)
    {
        string pem = ca.ExportPemFile(settings.CaFile != null ? Path.ChangeExtension(settings.CaFile, ".pem") : null);
        Console.WriteLine($"  HTTPS: agents must trust {pem}");
        Console.WriteLine("         (NODE_EXTRA_CA_CERTS, REQUESTS_CA_BUNDLE, SSL_CERT_FILE, curl --cacert …)");
    }
    else Console.WriteLine("  HTTPS faking is off: HTTPS requests through the proxy are refused.");
}
Console.WriteLine($"  Upstream proxy: {settings.UpstreamProxy}{(settings.WindowsLogin ? " · Windows login for intranet sites" : "")}{(settings.Credentials.Count > 0 ? $" · {settings.Credentials.Count} saved login(s)" : "")}");
if (string.IsNullOrEmpty(settings.ApiKey) && !settings.Urls.Contains("127.0.0.1") && !settings.Urls.Contains("localhost"))
    Console.WriteLine("  Warning: listening beyond this computer without an API key (set FAKEIFY_API_KEY).");
Console.WriteLine("  Press Ctrl+C to stop.");
await host.RunAsync();
