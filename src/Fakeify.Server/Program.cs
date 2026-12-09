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

var settings = ProxySettings.Load(args);
await using var host = ProxyHost.Create(settings, args, consoleLogging: true);
host.RequestCompleted += e =>
    Console.WriteLine($"{e.Time:HH:mm:ss} {e.Status} {e.Method,-6} {e.Url}  {(e.Error ?? $"{e.Format}, {e.Replaced} values faked")} ({e.Milliseconds} ms)");

Console.WriteLine($"Fakeify server listening on {settings.Urls}");
Console.WriteLine($"  Agents: {host.BaseUrl}/proxy/https://<any url>");
if (string.IsNullOrEmpty(settings.ApiKey) && !settings.Urls.Contains("127.0.0.1") && !settings.Urls.Contains("localhost"))
    Console.WriteLine("  Warning: listening beyond this computer without an API key (set FAKEIFY_API_KEY).");
Console.WriteLine("  Press Ctrl+C to stop.");
await host.RunAsync();
