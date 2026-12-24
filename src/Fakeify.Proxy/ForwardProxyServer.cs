using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Fakeify.Core;

namespace Fakeify.Proxy;

/// <summary>
/// Proxy mode: agents set HTTP_PROXY / HTTPS_PROXY to this port and use real URLs. Plain HTTP is forwarded and faked.
/// HTTPS (CONNECT) is decrypted with a certificate from the local <see cref="CertificateAuthority"/>, faked and
/// re-encrypted; it is never tunnelled through unfaked. Speaks HTTP/1.1 with keep-alive.
/// </summary>
internal sealed class ForwardProxyServer
{
    private const int MaxHeaderBytes = 64 * 1024;

    private readonly ProxyEngine _engine;
    private readonly ProxySettings _settings;
    private readonly CertificateAuthority? _ca;
    private readonly Func<FakeOptions> _options;
    private readonly Action<ProxyLogEntry> _log;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;

    public ForwardProxyServer(ProxyEngine engine, ProxySettings settings, CertificateAuthority? ca, Func<FakeOptions> options, Action<ProxyLogEntry> log)
    {
        _engine = engine;
        _settings = settings;
        _ca = ca;
        _options = options;
        _log = log;
    }

    public void Start(IPAddress address, int port)
    {
        _listener = new TcpListener(address, port);
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        if (_acceptLoop != null) { try { await _acceptLoop; } catch { } }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        try
        {
            using var network = client.GetStream();
            var conn = new HttpConnection(network);
            while (!_cts.IsCancellationRequested)
            {
                var head = await conn.ReadHeadAsync(_cts.Token);
                if (head == null) return;

                if (!Authorized(head))
                {
                    // Many clients (.NET HttpClient, Windows tools) send the first request without proxy credentials and
                    // retry after the 407. The body of that first request must be read and thrown away, otherwise it
                    // would be parsed as the next request and the retried POST/PUT fails.
                    bool keepOpen = true;
                    if (head.Header("Expect")?.Equals("100-continue", StringComparison.OrdinalIgnoreCase) == true) keepOpen = false; // body not sent yet
                    else
                    {
                        try { await conn.ReadBodyAsync(head, _settings.MaxBytes, _cts.Token); }
                        catch (InvalidDataException) { keepOpen = false; }
                    }
                    var challenge = new List<KeyValuePair<string, string>> { new("Proxy-Authenticate", "Basic realm=\"Fakeify\"") };
                    if (!keepOpen) challenge.Add(new("Connection", "close"));
                    await conn.WriteResponseAsync(407, "Proxy Authentication Required", challenge,
                        "Fakeify needs the API key: use http://fakeify:<API key>@host:port as the proxy address.\n", head.Method == "HEAD", _cts.Token);
                    if (!keepOpen) return;
                    continue;
                }

                if (head.Method == "CONNECT")
                {
                    await HandleConnectAsync(conn, network, head);
                    return; // the TLS session owned the connection
                }

                if (!Uri.TryCreate(head.Target, UriKind.Absolute, out var url) || url.Scheme != "http")
                {
                    await conn.WriteResponseAsync(400, "Bad Request", null,
                        "This is Fakeify's proxy port. Set it as HTTP_PROXY / HTTPS_PROXY, or call the API port with /proxy/<url>.\n", false, _cts.Token);
                    return;
                }

                if (!await HandleRequestAsync(conn, head, url)) return;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or AuthenticationException or InvalidDataException)
        {
            // Client went away or sent garbage: nothing to report back.
        }
    }

    private async Task HandleConnectAsync(HttpConnection conn, NetworkStream network, RequestHead head)
    {
        var sw = Stopwatch.StartNew();
        string authority = head.Target;
        string host = authority;
        int port = 443;
        int colon = authority.LastIndexOf(':');
        if (colon > 0 && !authority.EndsWith(']') && int.TryParse(authority[(colon + 1)..], out var p)) { host = authority[..colon]; port = p; }
        host = host.Trim('[', ']');

        if (_ca == null || !_settings.InterceptHttps)
        {
            await conn.WriteResponseAsync(403, "Forbidden", null,
                "HTTPS faking is off in Fakeify, and HTTPS is never passed through unfaked. Turn on \"Fake HTTPS too\".\n", false, _cts.Token);
            _log(new ProxyLogEntry(DateTime.Now, "CONNECT", "https://" + authority, 403, null, 0, sw.ElapsedMilliseconds, null, null, "HTTPS faking is off"));
            return;
        }

        await conn.WriteRawAsync("HTTP/1.1 200 Connection Established\r\nProxy-Agent: Fakeify\r\n\r\n", _cts.Token);
        await using var ssl = new SslStream(new PrefixedStream(conn.TakeBuffered(), network), leaveInnerStreamOpen: true);
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _ca.IssueFor(host),
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 },
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            }, _cts.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            _log(new ProxyLogEntry(DateTime.Now, "CONNECT", "https://" + authority, 495, null, 0, sw.ElapsedMilliseconds, null, null,
                "The agent didn't accept Fakeify's certificate — trust the Fakeify certificate (or point the agent at the exported PEM file)."));
            return;
        }

        var inner = new HttpConnection(ssl);
        while (!_cts.IsCancellationRequested)
        {
            var req = await inner.ReadHeadAsync(_cts.Token);
            if (req == null) return;
            string path = req.Target.StartsWith('/') ? req.Target : Uri.TryCreate(req.Target, UriKind.Absolute, out var abs) ? abs.PathAndQuery : "/" + req.Target;
            var url = new Uri($"https://{(host.Contains(':') ? "[" + host + "]" : host)}{(port == 443 ? "" : ":" + port)}{path}");
            if (!await HandleRequestAsync(inner, req, url)) return;
        }
    }

    /// <summary>Forward one request and write the faked response. Returns false when the connection should close.</summary>
    private async Task<bool> HandleRequestAsync(HttpConnection conn, RequestHead head, Uri url)
    {
        var sw = Stopwatch.StartNew();
        if (head.Header("Expect")?.Equals("100-continue", StringComparison.OrdinalIgnoreCase) == true)
            await conn.WriteRawAsync("HTTP/1.1 100 Continue\r\n\r\n", _cts.Token);

        byte[]? body;
        try { body = await conn.ReadBodyAsync(head, _settings.MaxBytes, _cts.Token); }
        catch (InvalidDataException ex)
        {
            await conn.WriteResponseAsync(413, "Payload Too Large", null, ex.Message + "\n", false, _cts.Token);
            return false;
        }

        if (head.Header("Upgrade") != null)
        {
            await conn.WriteResponseAsync(501, "Not Implemented", null, "WebSockets and other upgrades can't be faked.\n", false, _cts.Token);
            return false;
        }

        var headers = head.Headers.Where(h => !h.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)).ToList();
        var call = new ProxyCall(head.Method, url, headers, body, head.Header("Content-Type"), _options());
        var result = await _engine.ForwardAsync(call, _cts.Token);

        _log(new ProxyLogEntry(DateTime.Now, head.Method, url.ToString(), result.Status, result.Fake?.Format.ToString(), result.Fake?.ReplacedCount ?? 0,
            sw.ElapsedMilliseconds, Limit(result.OriginalBody), result.Fake != null ? Limit(result.Body) : null, result.Fake == null ? result.Error : result.Fake.Warning));

        var outHeaders = result.Headers.ToList();
        if (result.ContentType != null && result.BinaryBody != null) outHeaders.Add(new("Content-Type", result.ContentType));
        else if (result.ContentType != null)
        {
            // The faked body is always written as UTF-8.
            string type = result.ContentType;
            type = type.Contains("charset=", StringComparison.OrdinalIgnoreCase)
                ? System.Text.RegularExpressions.Regex.Replace(type, @"charset=[^;]+", "charset=utf-8", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                : type + "; charset=utf-8";
            outHeaders.Add(new("Content-Type", type));
        }
        bool close = head.Header("Connection")?.Equals("close", StringComparison.OrdinalIgnoreCase) == true || head.Version == "HTTP/1.0";
        if (close) outHeaders.Add(new("Connection", "close"));
        if (result.BinaryBody != null) await conn.WriteResponseAsync(result.Status, Reason(result.Status), outHeaders, result.BinaryBody, head.Method == "HEAD", _cts.Token);
        else await conn.WriteResponseAsync(result.Status, Reason(result.Status), outHeaders, result.Body, head.Method == "HEAD", _cts.Token);
        return !close;
    }

    private static string? Limit(string? s) => s is { Length: <= 2 * 1024 * 1024 } ? s : null;

    private bool Authorized(RequestHead head)
    {
        if (string.IsNullOrEmpty(_settings.ApiKey)) return true;
        string? auth = head.Header("Proxy-Authorization");
        if (auth == null) return false;
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return auth[7..].Trim() == _settings.ApiKey;
        if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth[6..].Trim()));
                int colon = decoded.IndexOf(':');
                return colon >= 0 && decoded[(colon + 1)..] == _settings.ApiKey;
            }
            catch (FormatException) { return false; }
        }
        return false;
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 201 => "Created", 202 => "Accepted", 204 => "No Content", 301 => "Moved Permanently", 302 => "Found",
        304 => "Not Modified", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
        405 => "Method Not Allowed", 409 => "Conflict", 413 => "Payload Too Large", 415 => "Unsupported Media Type",
        422 => "Unprocessable Entity", 429 => "Too Many Requests", 500 => "Internal Server Error", 502 => "Bad Gateway",
        503 => "Service Unavailable", 504 => "Gateway Timeout", _ => "Status",
    };

    // ───────────────────────────── minimal HTTP/1.1 ─────────────────────────────

    internal sealed record RequestHead(string Method, string Target, string Version, List<KeyValuePair<string, string>> Headers)
    {
        public string? Header(string name) => Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    internal sealed class HttpConnection
    {
        private readonly Stream _stream;
        private byte[] _buf = new byte[16 * 1024];
        private int _start, _end;

        public HttpConnection(Stream stream) => _stream = stream;

        /// <summary>Bytes already read past the request head (handed to TLS after CONNECT).</summary>
        public byte[] TakeBuffered()
        {
            var rest = _buf.AsSpan(_start, _end - _start).ToArray();
            _start = _end = 0;
            return rest;
        }

        public async Task<RequestHead?> ReadHeadAsync(CancellationToken ct)
        {
            while (true)
            {
                int idx = IndexOf(_buf, _start, _end, "\r\n\r\n"u8);
                if (idx >= 0)
                {
                    string text = Encoding.Latin1.GetString(_buf, _start, idx - _start);
                    _start = idx + 4;
                    var lines = text.Split("\r\n");
                    var first = lines[0].Split(' ');
                    if (first.Length < 3) throw new InvalidDataException("Bad request line");
                    var headers = new List<KeyValuePair<string, string>>();
                    foreach (var line in lines.Skip(1))
                    {
                        int c = line.IndexOf(':');
                        if (c > 0) headers.Add(new(line[..c].Trim(), line[(c + 1)..].Trim()));
                    }
                    return new RequestHead(first[0].ToUpperInvariant(), first[1], first[2], headers);
                }
                if (_end - _start >= MaxHeaderBytes) throw new InvalidDataException("Request head too large");
                if (!await FillAsync(ct)) return null;
            }
        }

        public async Task<byte[]?> ReadBodyAsync(RequestHead head, long max, CancellationToken ct)
        {
            if (head.Header("Transfer-Encoding")?.Contains("chunked", StringComparison.OrdinalIgnoreCase) == true)
            {
                using var ms = new MemoryStream();
                while (true)
                {
                    string sizeLine = await ReadLineAsync(ct);
                    int semi = sizeLine.IndexOf(';');
                    long size = Convert.ToInt64((semi >= 0 ? sizeLine[..semi] : sizeLine).Trim(), 16);
                    if (size == 0)
                    {
                        while ((await ReadLineAsync(ct)).Length > 0) { } // trailers
                        return ms.ToArray();
                    }
                    if (ms.Length + size > max) throw new InvalidDataException("Request body too large");
                    ms.Write(await ReadExactAsync((int)size, ct));
                    await ReadLineAsync(ct);
                }
            }
            if (long.TryParse(head.Header("Content-Length"), out long length) && length > 0)
            {
                if (length > max) throw new InvalidDataException("Request body too large");
                return await ReadExactAsync((int)length, ct);
            }
            return null;
        }

        public Task WriteRawAsync(string text, CancellationToken ct) => _stream.WriteAsync(Encoding.Latin1.GetBytes(text), ct).AsTask();

        public Task WriteResponseAsync(int status, string reason, IEnumerable<KeyValuePair<string, string>>? headers, string body, bool headOnly, CancellationToken ct) =>
            WriteResponseAsync(status, reason, headers, Encoding.UTF8.GetBytes(body), headOnly, ct);

        public async Task WriteResponseAsync(int status, string reason, IEnumerable<KeyValuePair<string, string>>? headers, byte[] body, bool headOnly, CancellationToken ct)
        {
            // 1xx, 204 and 304 responses never have a body (and no Content-Length / Content-Type).
            bool noBody = status is 204 or 304 or < 200;
            var bytes = noBody ? Array.Empty<byte>() : body;
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
            bool hasType = noBody;
            foreach (var (k, v) in headers ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || k.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) { if (noBody) continue; hasType = true; }
                sb.Append(k).Append(": ").Append(v.Replace("\r", "").Replace("\n", " ")).Append("\r\n");
            }
            if (!hasType) sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
            if (!noBody) sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
            sb.Append("\r\n");
            await _stream.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()), ct);
            if (!headOnly) await _stream.WriteAsync(bytes, ct);
            await _stream.FlushAsync(ct);
        }

        private async Task<bool> FillAsync(CancellationToken ct)
        {
            if (_start > 0 && _start == _end) _start = _end = 0;
            if (_end == _buf.Length)
            {
                if (_start > 0) { Buffer.BlockCopy(_buf, _start, _buf, 0, _end - _start); _end -= _start; _start = 0; }
                else Array.Resize(ref _buf, _buf.Length * 2);
            }
            int n = await _stream.ReadAsync(_buf.AsMemory(_end), ct);
            if (n == 0) return false;
            _end += n;
            return true;
        }

        private async Task<string> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                int idx = IndexOf(_buf, _start, _end, "\r\n"u8);
                if (idx >= 0)
                {
                    string line = Encoding.Latin1.GetString(_buf, _start, idx - _start);
                    _start = idx + 2;
                    return line;
                }
                if (!await FillAsync(ct)) throw new IOException("Connection closed");
            }
        }

        private async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            int got = 0;
            while (got < count)
            {
                if (_start == _end && !await FillAsync(ct)) throw new IOException("Connection closed");
                int take = Math.Min(count - got, _end - _start);
                Buffer.BlockCopy(_buf, _start, result, got, take);
                _start += take;
                got += take;
            }
            return result;
        }

        private static int IndexOf(byte[] buf, int start, int end, ReadOnlySpan<byte> pattern)
        {
            int i = buf.AsSpan(start, end - start).IndexOf(pattern);
            return i < 0 ? -1 : start + i;
        }
    }

    /// <summary>A stream that first returns some already-read bytes, then reads from the inner stream.</summary>
    private sealed class PrefixedStream : Stream
    {
        private readonly byte[] _prefix;
        private int _pos;
        private readonly Stream _inner;

        public PrefixedStream(byte[] prefix, Stream inner) { _prefix = prefix; _inner = inner; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos < _prefix.Length)
            {
                int n = Math.Min(count, _prefix.Length - _pos);
                Buffer.BlockCopy(_prefix, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            return _inner.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos < _prefix.Length)
            {
                int n = Math.Min(buffer.Length, _prefix.Length - _pos);
                _prefix.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return n;
            }
            return await _inner.ReadAsync(buffer, ct);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    }
}
