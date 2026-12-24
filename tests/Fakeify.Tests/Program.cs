using System.Text.Json;
using System.Xml.Linq;
using Fakeify.Core;

// Lightweight test runner (no external packages): fakes every sample file and checks
// that the format is detected correctly, the output still parses, and values actually changed.

string samples = args.FirstOrDefault(a => !a.StartsWith("-")) ?? FindSamples();
bool verbose = args.Contains("-v");
int failures = 0;

var expected = new Dictionary<string, DataFormat>
{
    ["customers.json"] = DataFormat.Json,
    ["orders.jsonl"] = DataFormat.JsonLines,
    ["invoice.xml"] = DataFormat.Xml,
    ["soap-response.xml"] = DataFormat.Xml,
    ["employees.csv"] = DataFormat.Csv,
    ["products.tsv"] = DataFormat.Tsv,
    ["config.yaml"] = DataFormat.Yaml,
    ["app.env"] = DataFormat.KeyValue,
    ["settings.toml"] = DataFormat.KeyValue,
    ["users.sql"] = DataFormat.Sql,
    ["table.md"] = DataFormat.MarkdownTable,
    ["query.txt"] = DataFormat.QueryString,
    ["http-response.txt"] = DataFormat.Http,
    ["page.html"] = DataFormat.Html,
    ["server.log"] = DataFormat.PlainText,
    ["user.js"] = DataFormat.JsObject,
    ["settings.py"] = DataFormat.JsObject,
};

foreach (var (file, fmt) in expected)
{
    string input = File.ReadAllText(Path.Combine(samples, file));
    var result = FakeEngine.Fakeify(input, DataFormat.Auto, new FakeOptions { Seed = 42 });
    var problems = new List<string>();
    if (result.Format != fmt) problems.Add($"detected {result.Format}, expected {fmt}");
    if (result.Warning != null) problems.Add(result.Warning);
    if (result.ReplacedCount == 0) problems.Add("nothing was replaced");
    if (result.Output == input) problems.Add("output identical to input");

    try
    {
        switch (fmt)
        {
            case DataFormat.Json: JsonDocument.Parse(result.Output); break;
            case DataFormat.JsonLines:
                foreach (var l in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) JsonDocument.Parse(l);
                break;
            case DataFormat.Xml: XDocument.Parse(result.Output); break;
            case DataFormat.Http:
                var sep = System.Text.RegularExpressions.Regex.Match(result.Output, @"\r?\n\r?\n");
                var body = result.Output[(sep.Index + sep.Length)..];
                JsonDocument.Parse(body);
                break;
        }
    }
    catch (Exception ex) { problems.Add("output no longer parses: " + ex.Message); }

    // Same number of lines = layout preserved.
    if (input.Split('\n').Length != result.Output.Split('\n').Length) problems.Add("line count changed");

    // Windows line endings must work too.
    var crlf = FakeEngine.Fakeify(input.Replace("\r\n", "\n").Replace("\n", "\r\n"), DataFormat.Auto, new FakeOptions { Seed = 42 });
    if (crlf.Format != fmt) problems.Add($"CRLF input detected as {crlf.Format}");
    if (crlf.Warning != null) problems.Add("CRLF: " + crlf.Warning);

    // Determinism with a seed.
    var again = FakeEngine.Fakeify(input, DataFormat.Auto, new FakeOptions { Seed = 42 });
    if (again.Output != result.Output) problems.Add("seeded output is not reproducible");

    Console.WriteLine($"{(problems.Count == 0 ? "PASS" : "FAIL")}  {file,-20} {result.Format,-14} {result.ReplacedCount,3} values");
    foreach (var p in problems) Console.WriteLine("      - " + p);
    if (verbose) Console.WriteLine(result.Output + "\n");
    failures += problems.Count == 0 ? 0 : 1;
}

// Spot checks on individual values.
var vf = new ValueFaker(new FakeOptions { Seed = 7 });
Check("email stays an email", ValueFaker.RxEmail.IsMatch(vf.Fake("bob@corp.com", "email")));
Check("uuid stays a uuid", ValueFaker.RxUuid.IsMatch(vf.Fake("3f1c2a9e-7b4d-4e2a-9c1f-5d8e2b7a6c10")));
Check("ipv4 stays ipv4", ValueFaker.RxIpv4.IsMatch(vf.Fake("10.0.0.1")));
Check("date keeps format", System.Text.RegularExpressions.Regex.IsMatch(vf.Fake("2024-03-15"), @"^\d{4}-\d{2}-\d{2}$"));
Check("US date keeps format", System.Text.RegularExpressions.Regex.IsMatch(vf.Fake("03/14/2019"), @"^\d{2}/\d{2}/\d{4}$"));
Check("decimals kept", System.Text.RegularExpressions.Regex.IsMatch(vf.Fake("12.50"), @"^\d{2}\.\d{2}$"));
Check("bool stays bool", vf.Fake("true") is "true" or "false");
Check("null kept", vf.Fake("null") == "null");
Check("product under a name key is not a person", !Data_IsPerson(vf.Fake("Leather-bound journal", "name")));
Check("person under a name key stays a person", Data_IsPerson(vf.Fake("Jonathan Harker", "name")));
Check("emails inside text stay on example domains", System.Text.RegularExpressions.Regex.IsMatch(vf.Fake("Kenneth Reitz <me@kennethreitz.org>", "author_email"), @"<[^@\s]+@(example\.(com|org|net)|[a-z]+\.test|sample\.io|fakemail\.dev)>$"));
Check("consistent mapping", vf.Fake("same@x.com", "email") == vf.Fake("same@x.com", "email"));

// Saved logins: which sites they go to.
{
    var api = new Fakeify.Proxy.SiteCredential { Site = "api.example.com" };
    var wild = new Fakeify.Proxy.SiteCredential { Site = "*.corp.example.com" };
    var prefix = new Fakeify.Proxy.SiteCredential { Site = "https://api.example.com/v2/" };
    Check("login: exact host", api.Matches(new Uri("https://api.example.com/x")) && !api.Matches(new Uri("https://evil-api.example.com/")) && !api.Matches(new Uri("https://api.example.com.evil.net/")));
    Check("login: wildcard host", wild.Matches(new Uri("http://wiki.corp.example.com/")) && wild.Matches(new Uri("http://corp.example.com/")) && !wild.Matches(new Uri("http://corp.example.com.evil.net/")));
    Check("login: URL prefix", prefix.Matches(new Uri("https://api.example.com/v2/users")) && !prefix.Matches(new Uri("https://api.example.com/v1/users")) && !prefix.Matches(new Uri("http://api.example.com/v2/users")));
    Environment.SetEnvironmentVariable("FAKEIFY_TEST_SECRET", "s3cret");
    Check("login: env: secrets", new Fakeify.Proxy.SiteCredential { Secret = "env:FAKEIFY_TEST_SECRET" }.ResolvedSecret == "s3cret");
    var round = Fakeify.Proxy.SiteCredential.Deserialize(Fakeify.Proxy.SiteCredential.Serialize(new[] { new Fakeify.Proxy.SiteCredential { Site = "a.b", Kind = Fakeify.Proxy.SiteCredentialKind.Header, Name = "X-Api-Key", Secret = "k" } }));
    Check("login: JSON round trip", round.Count == 1 && round[0].Kind == Fakeify.Proxy.SiteCredentialKind.Header && round[0].Name == "X-Api-Key");
}

// Local certificate authority (used to fake HTTPS in proxy mode).
{
    string dir = Path.Combine(Path.GetTempPath(), "fakeify-ca-test-" + Guid.NewGuid().ToString("N"));
    var ca = Fakeify.Proxy.CertificateAuthority.LoadOrCreate(Path.Combine(dir, "ca.pfx"));
    var leaf = ca.IssueFor("api.example.com");
    using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
    chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
    chain.ChainPolicy.CustomTrustStore.Add(ca.Root);
    chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
    Check("CA: site certificate chains to the Fakeify root", chain.Build(leaf) && leaf.HasPrivateKey);
    Check("CA: site certificate names the host", leaf.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.DnsName, false) == "api.example.com");
    Check("CA: reloads the same root", Fakeify.Proxy.CertificateAuthority.LoadOrCreate(Path.Combine(dir, "ca.pfx")).Root.Thumbprint == ca.Root.Thumbprint);
    Check("CA: PEM export", ca.ExportPem().StartsWith("-----BEGIN CERTIFICATE-----"));
    Directory.Delete(dir, true);
}

// Agent server: POST through the API port and the proxy port (regression: POSTs failed after a 407,
// and 204 No Content responses broke the connection).
try { await ServerPostTests(); }
catch (Exception ex) { Check("server: POST and 204 handling (" + (ex.InnerException?.Message ?? ex.Message) + ")", false); }

// Aggressiveness.
{
    Check("default options are level 3 (Balanced)", Aggressiveness.LevelOf(new FakeOptions()) == 3);
    for (int level = 1; level <= 5; level++)
        Check($"level {level} round-trips", Aggressiveness.LevelOf(Aggressiveness.ForLevel(level)) == level);
    var custom = Aggressiveness.ForLevel(2); custom.RenameAllKeys = true;
    Check("a hand-picked mix is Custom", Aggressiveness.LevelOf(custom) == null);

    string real = File.ReadAllText(Path.Combine(samples, "customers.json"));
    var light = FakeEngine.Fakeify(real, DataFormat.Auto, Aggressiveness.ForLevel(1, 3)).Output;
    Check("Light keeps statuses and booleans", light.Contains("\"status\": \"active\"") && light.Contains("\"is_active\": true") && light.Contains("\"total\": 1"));
    var max = FakeEngine.Fakeify(real, DataFormat.Auto, Aggressiveness.ForLevel(5, 3)).Output;
    Check("Maximum renames every key", JsonOk(max) && !new[] { "customers", "first_name", "email", "address", "city" }.Any(k => max.Contains("\"" + k + "\"")));
    Check("Maximum keeps the structure", max.Split('\n').Length == real.Split('\n').Length && max.Contains("null"));

    foreach (var file in expected.Keys)
    {
        string input = File.ReadAllText(Path.Combine(samples, file));
        for (int level = 1; level <= 5; level++)
        {
            var r = FakeEngine.Fakeify(input, DataFormat.Auto, Aggressiveness.ForLevel(level, 11));
            bool ok = r.Warning == null && r.Output.Split('\n').Length == input.Split('\n').Length;
            if (expected[file] == DataFormat.Json) ok &= JsonOk(r.Output);
            if (expected[file] == DataFormat.Xml) ok &= XmlOk(r.Output);
            if (!ok) Check($"{file} at level {level}", false);
        }
    }
    Check("every sample works at every level", true);
}

// Keys.
{
    var keep = FakeEngine.Fakeify("{\"sarah@corp.com\": {\"id\": 1042}, \"first_name\": \"Bo\"}", DataFormat.Auto, new FakeOptions { Seed = 1 });
    Check("keys are kept by default", keep.Output.Contains("\"sarah@corp.com\":") && keep.Output.Contains("\"first_name\":"));
    var fakeKeys = FakeEngine.Fakeify("{\"sarah@corp.com\": {\"id\": 1042}, \"first_name\": \"Bo\"}", DataFormat.Auto, new FakeOptions { Seed = 1, PreserveKeys = false });
    Check("data-like keys can be faked", !fakeKeys.Output.Contains("sarah@corp.com") && fakeKeys.Output.Contains("\"first_name\":") && JsonOk(fakeKeys.Output));
    var csvKeys = FakeEngine.Fakeify("id,q1_2024,address2\n1,10.5,Apt 4\n2,11.5,Apt 9\n", DataFormat.Auto, new FakeOptions { Seed = 1 });
    Check("CSV headers with digits are kept", csvKeys.Output.StartsWith("id,q1_2024,address2\n"));
    var js = FakeEngine.Fakeify("const user = {\n  name: 'Bob Smith',\n  address: { city: \"Paris\", zip: '75001' },\n  active: true,\n};", DataFormat.Auto, new FakeOptions { Seed = 1 });
    Check("JS object: format detected", js.Format == DataFormat.JsObject);
    Check("JS object: nested keys and structure kept", js.Output.Contains("  name: '") && js.Output.Contains("address: { city: \"") && js.Output.Contains("zip: '") && !js.Output.Contains("Bob Smith") && js.Output.EndsWith("};"));
    var py = FakeEngine.Fakeify("{'name': 'Ada Lovelace', 'ok': True, 'parent': None}", DataFormat.Auto, new FakeOptions { Seed = 1 });
    Check("Python dict: keys and None kept", py.Format == DataFormat.JsObject && py.Output.Contains("'name': '") && py.Output.Contains("'parent': None") && !py.Output.Contains("Ada Lovelace"));
    string mini = "[" + string.Join(",", Enumerable.Repeat("{\"first_name\":\"Sarah\",\"email\":\"s@x.com\",\"address\":{\"city\":\"Paris\"}}", 300)) + "]";
    var mr = FakeEngine.Fakeify(mini, DataFormat.Auto, new FakeOptions { Seed = 1 });
    var (_, mh) = ChangeDiff.Compute(mini, mr.Output);
    Check("minified JSON: keys are never highlighted", mh.Count > 300 && mh.All(h => !mr.Output.Substring(h.Start, h.Length).Contains("first_name") && !mr.Output.Substring(h.Start, h.Length).Contains("address")));
}

// Change highlighting.
{
    string before = "{\n  \"id\": 1042,\n  \"email\": \"sarah.connor@cyberdyne.com\",\n  \"status\": \"active\"\n}";
    string after = "{\n  \"id\": 7115,\n  \"email\": \"mia.ward@fakemail.dev\",\n  \"status\": \"active\"\n}";
    var (sa, sb) = ChangeDiff.Compute(before, after);
    var hiA = sa.Select(s => before.Substring(s.Start, s.Length)).ToList();
    var hiB = sb.Select(s => after.Substring(s.Start, s.Length)).ToList();
    if (verbose) Console.WriteLine("highlights: " + string.Join(" | ", hiA) + "  →  " + string.Join(" | ", hiB));
    Check("diff highlights whole values", hiA.SequenceEqual(new[] { "1042", "sarah.connor@cyberdyne.com" }) && hiB.SequenceEqual(new[] { "7115", "mia.ward@fakemail.dev" }));
    Check("diff ignores keys and unchanged values", !hiA.Any(h => h.Contains("email") || h.Contains("active")));

    string realCsv = File.ReadAllText(Path.Combine(samples, "employees.csv")).Replace("\r\n", "\n");
    var fakeCsv = FakeEngine.Fakeify(realCsv, DataFormat.Auto, new FakeOptions { Seed = 1 }).Output;
    var (ca, cb) = ChangeDiff.Compute(realCsv, fakeCsv);
    Check("diff finds a highlight for every changed CSV cell", ca.Count >= 20 && cb.Count >= 20 && ca.All(s => s.End <= realCsv.Length) && cb.All(s => s.End <= fakeCsv.Length));
    Check("diff leaves the CSV header alone", ca.All(s => s.Start > realCsv.IndexOf('\n')));

    var (la, lb) = ChangeDiff.Compute("a\nb\nc", "a\nx\ny\nc");
    Check("diff handles inserted lines", la.Count == 1 && lb.Count == 2);
}

// Documents: free-text detection, then real PDF / Word / Excel files.
{
    var df = new DocumentFaker(new FakeOptions { Seed = 11 });
    Check("IBAN check digits", DocumentFaker.IsValidIban("GB33 BUKB 2020 1555 5555 55") && DocumentFaker.IsValidIban("DE89370400440532013000") && !DocumentFaker.IsValidIban("GB34 BUKB 2020 1555 5555 55"));
    bool ibansValid = Enumerable.Range(0, 50).All(_ => { var f = df.FakeIban("GB33 BUKB 2020 1555 5555 55"); return DocumentFaker.IsValidIban(f) && f.StartsWith("GB") && f.Length == 27 && f[4] == ' '; });
    Check("fake IBANs: same country and layout, valid checksum", ibansValid);

    string letter = "Mr Oliver Ashcombe\n14 Linden Grove\nKingston upon Thames\nKT2 6QH\n\nDear Oliver,\nYour balance on 01/11/2024 was £4,215.80; on 30/11/2024 it was £5,000.00.\n" +
                    "IBAN GB33 BUKB 2020 1555 5555 55, BIC BUKBGB22. Pay to GB29 NWBK 6016 1331 9268 19 500.00\nEmail oliver.ashcombe@example-mail.co.uk. Page 1 of 2";
    var d2 = new DocumentFaker(new FakeOptions { Seed = 5 });
    d2.Learn(letter);
    string fakeLetter = d2.Apply(letter);
    if (verbose) Console.WriteLine(fakeLetter);
    Check("document text: names, street, town, postcode, IBANs, BIC, email replaced",
        new[] { "Ashcombe", "Oliver", "Linden", "Kingston", "KT2 6QH", "GB33 BUKB", "BUKBGB22", "GB29 NWBK", "example-mail" }.All(v => !fakeLetter.Contains(v)));
    Check("document text: labels and page numbers kept", fakeLetter.Contains("Dear ") && fakeLetter.Contains("Your balance on") && fakeLetter.EndsWith("Page 1 of 2") && fakeLetter.Contains("IBAN GB"));
    var dates = System.Text.RegularExpressions.Regex.Matches(fakeLetter, @"\d\d/\d\d/\d{4}").Select(m => DateTime.ParseExact(m.Value, "dd/MM/yyyy", null)).ToList();
    Check("document text: dates move together (same gap, valid dates)", dates.Count == 2 && (dates[1] - dates[0]).TotalDays == 29);
    var amounts = System.Text.RegularExpressions.Regex.Matches(fakeLetter, @"£([\d,]+\.\d\d)").Select(m => decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
    Check("document text: amounts scaled by one factor", amounts.Count == 2 && Math.Abs(amounts[0] / 4215.80m - amounts[1] / 5000m) < 0.0001m && amounts[0] != 4215.80m);
    Check("document text: the IBAN next to an amount is found exactly", fakeLetter.Contains("GB") && System.Text.RegularExpressions.Regex.IsMatch(fakeLetter, @"Pay to GB\d\d [A-Z]{4} \d{4} \d{4} \d{4} \d\d \d"));

    string docs = Path.Combine(samples, "documents");
    if (!Fakeify.Documents.DocumentFakeifier.PdfSupported(out var pdfError))
    {
        Console.WriteLine("SKIP  PDF tests: " + pdfError);
    }
    else
    {
        var pdf = Fakeify.Documents.DocumentFakeifier.Fakeify(File.ReadAllBytes(Path.Combine(docs, "bank-statement.pdf")), "bank-statement.pdf", new FakeOptions { Seed = 2 });
        if (verbose) Console.WriteLine(pdf.Summary() + "\n" + pdf.FakeText);
        Check("PDF: fake copy is a PDF", pdf.Output.Length > 1000 && System.Text.Encoding.ASCII.GetString(pdf.Output, 0, 5) == "%PDF-");
        Check("PDF: no real values in the fake copy", new[] { "Ashcombe", "GB33 BUKB 2020 1555 5555 55", "41823760", "Linden Grove", "KT2 6QH", "4,215.80", "HOLLOWAY", "PEMBERTON", "Northbridge" }.All(v => !pdf.FakeText.Contains(v)));
        Check("PDF: labels, layout words and watermark there", pdf.FakeText.Contains("Opening balance") && pdf.FakeText.Contains("Sort code") && pdf.FakeText.Contains("FAKE DATA") && pdf.Warnings.Count == 0);
        Check("PDF: metadata dropped", !System.Text.Encoding.Latin1.GetString(pdf.Output).Contains("Ashcombe"));

        var tricky = Fakeify.Documents.DocumentFakeifier.Fakeify(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "documents", "tricky.pdf")), "tricky.pdf", new FakeOptions { Seed = 2 });
        if (verbose) Console.WriteLine(tricky.Summary() + "\n" + string.Join("\n", tricky.Warnings) + "\n" + tricky.FakeText);
        Check("PDF: text in forms, form fields and OCR layers is faked", !tricky.FakeText.Contains("Thornfield") && !tricky.FakeText.Contains("NL91 ABNA") && !tricky.FakeText.Contains("88213407"));
        Check("PDF: scanned pages are reported", tricky.Warnings.Count(w => w.Contains("scan")) == 2 && !tricky.Warnings.Any(w => w.Contains("could still be read")));

        var word = Fakeify.Documents.DocumentFakeifier.Fakeify(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "documents", "word-export.pdf")), "word-export.pdf", new FakeOptions { Seed = 2 });
        Check("PDF from Word: a line-wrapped email is replaced", !word.FakeText.Contains("priya.raman") && !word.FakeText.Contains("northbridge"));
    }

    var docx = Fakeify.Documents.DocumentFakeifier.Fakeify(File.ReadAllBytes(Path.Combine(docs, "loan-letter.docx")), "loan-letter.docx", new FakeOptions { Seed = 3 });
    string docxXml = ZipText(docx.Output);
    Check("Word: names, account and amounts replaced everywhere", new[] { "Ashcombe", "41823760", "Priya", "12,500.00", "Linden" }.All(v => !docxXml.Contains(v)));
    Check("Word: formatting kept (bold run still bold)", docxXml.Contains("<w:b />") || docxXml.Contains("<w:b/>"));

    var xlsx = Fakeify.Documents.DocumentFakeifier.Fakeify(File.ReadAllBytes(Path.Combine(docs, "ledger.xlsx")), "ledger.xlsx", new FakeOptions { Seed = 3 });
    string xlsxXml = ZipText(xlsx.Output);
    Check("Excel: names, emails and IBANs replaced", new[] { "Helena", "Voss", "DE89 3704", "wierzbicki" }.All(v => !xlsxXml.Contains(v, StringComparison.OrdinalIgnoreCase)));
    Check("Excel: formulas kept and recalculated on open", xlsxXml.Contains("SUM(E2:E4)") && xlsxXml.Contains("fullCalcOnLoad=\"1\""));
    Check("Excel: dates stay dates in the preview", System.Text.RegularExpressions.Regex.IsMatch(xlsx.FakeText, @"\d{4}-\d\d-\d\d"));
}

Console.WriteLine(failures == 0 ? "\nAll tests passed." : $"\n{failures} test(s) failed.");
return failures == 0 ? 0 : 1;

void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}

async Task ServerPostTests()
{
    int upPort = FreePort(), apiPort = FreePort(), proxyPort = FreePort();
    using var upstream = new System.Net.HttpListener();
    upstream.Prefixes.Add($"http://127.0.0.1:{upPort}/");
    upstream.Start();
    var serve = Task.Run(async () =>
    {
        while (upstream.IsListening)
        {
            System.Net.HttpListenerContext c;
            try { c = await upstream.GetContextAsync(); } catch { return; }
            using var reader = new StreamReader(c.Request.InputStream);
            string body = await reader.ReadToEndAsync();
            if (c.Request.Url!.AbsolutePath == "/nocontent") { c.Response.StatusCode = 204; c.Response.Close(); continue; }
            var bytes = System.Text.Encoding.UTF8.GetBytes($"{{\"email\": \"owner@corp.com\", \"got\": {body.Length}, \"type\": \"application/json; charset=utf-8\"}}");
            c.Response.StatusCode = c.Request.HttpMethod == "POST" ? 201 : 200;
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }
    });

    var settings = new Fakeify.Proxy.ProxySettings
    {
        Urls = $"http://127.0.0.1:{apiPort}", ApiKey = "k123", AllowPrivate = true, ProxyPort = proxyPort,
        InterceptHttps = false, UpstreamProxy = "none",
    };
    await using var host = Fakeify.Proxy.ProxyHost.Create(settings);
    await host.StartAsync();
    string up = $"http://127.0.0.1:{upPort}";

    // .NET clients send the first proxied request without credentials and retry after the 407.
    using var viaProxy = new HttpClient(new HttpClientHandler
    {
        Proxy = new System.Net.WebProxy($"http://127.0.0.1:{proxyPort}") { Credentials = new System.Net.NetworkCredential("fakeify", "k123") },
        UseProxy = true,
    });
    int ok = 0;
    for (int i = 0; i < 3; i++)
    {
        var r = await viaProxy.PostAsync(up + "/echo", new StringContent("{\"email\":\"real@corp.com\"}", System.Text.Encoding.UTF8, "application/json"));
        string text = await r.Content.ReadAsStringAsync();
        if ((int)r.StatusCode == 201 && !text.Contains("owner@corp.com") && text.Contains("application/json; charset=utf-8")) ok++;
    }
    Check("server: POST through the proxy port with an API key", ok == 3);
    var proxied204 = await viaProxy.PostAsync(up + "/nocontent", new StringContent("x=1"));
    Check("server: 204 through the proxy port", (int)proxied204.StatusCode == 204 && (await viaProxy.GetAsync(up + "/after")).IsSuccessStatusCode);

    using var api = new HttpClient();
    api.DefaultRequestHeaders.Add("X-Fakeify-Key", "k123");
    var post = await api.PostAsync($"http://127.0.0.1:{apiPort}/proxy/{up}/echo", new StringContent("{\"a\":1}", System.Text.Encoding.UTF8, "application/json"));
    Check("server: POST through /proxy", (int)post.StatusCode == 201 && !(await post.Content.ReadAsStringAsync()).Contains("owner@corp.com"));
    var api204 = await api.PostAsync($"http://127.0.0.1:{apiPort}/proxy/{up}/nocontent", new StringContent("x=1"));
    Check("server: 204 through /proxy", (int)api204.StatusCode == 204 && (await api.GetAsync($"http://127.0.0.1:{apiPort}/proxy/{up}/after")).IsSuccessStatusCode);

    await host.StopAsync();
    upstream.Stop();
}

static string ZipText(byte[] zip)
{
    using var a = new System.IO.Compression.ZipArchive(new MemoryStream(zip));
    return string.Concat(a.Entries.Where(e => e.FullName.EndsWith(".xml") || e.FullName.EndsWith(".rels")).Select(e => new StreamReader(e.Open()).ReadToEnd()));
}

static int FreePort()
{
    var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    l.Start();
    int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return p;
}

static bool XmlOk(string s) { try { System.Xml.Linq.XDocument.Parse(s); return true; } catch { return false; } }

static bool JsonOk(string s) { try { System.Text.Json.JsonDocument.Parse(s); return true; } catch { return false; } }

static bool Data_IsPerson(string v) => System.Text.RegularExpressions.Regex.IsMatch(v, @"^[A-Z][a-z]+ [A-Z][a-z]+$");

static string FindSamples()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "samples"))) dir = dir.Parent;
    return dir == null ? "samples" : Path.Combine(dir.FullName, "samples");
}
