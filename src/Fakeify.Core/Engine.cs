using System.Text.RegularExpressions;

namespace Fakeify.Core;

public enum DataFormat
{
    Auto,
    Json,
    JsonLines,
    Xml,
    Html,
    Csv,
    Tsv,
    Yaml,
    KeyValue,       // INI, TOML, .env, .properties, .conf
    Sql,
    MarkdownTable,
    QueryString,
    Http,           // raw HTTP request/response with headers + body
    JsObject,       // JavaScript / Python / JSON5 object literals: unquoted keys, single quotes, comments
    PlainText,
}

public sealed class FakeOptions
{
    /// <summary>The same real value always becomes the same fake value within one run (keeps IDs/emails joinable).</summary>
    public bool ConsistentValues { get; set; } = true;

    /// <summary>Fixed seed for reproducible output. Null = different every time.</summary>
    public int? Seed { get; set; }

    /// <summary>
    /// True (default): keys, property names, column headers and labels are never changed.
    /// False: keys that are themselves data (emails, IDs, UUIDs, dates, IPs, phone numbers…) are faked too,
    /// e.g. <c>{"sarah@corp.com": {...}}</c>. Ordinary names like "first_name" are always kept.
    /// </summary>
    public bool PreserveKeys { get; set; } = true;

    // ── Aggressiveness switches (see Aggressiveness.cs). Defaults = level 3, "Balanced". ──

    /// <summary>Swap statuses/categories (active → pending) for another value from the same set.</summary>
    public bool ReplaceEnums { get; set; } = true;

    /// <summary>Randomise true/false, yes/no, on/off.</summary>
    public bool ReplaceBooleans { get; set; } = true;

    /// <summary>Change 0/1 flags and small counts (up to 10).</summary>
    public bool ReplaceSmallNumbers { get; set; } = true;

    /// <summary>Replace every word of free text, not just names and identifiers.</summary>
    public bool ReplaceAllWords { get; set; }

    /// <summary>Replace prefixes like ORD- and sk_test_ instead of keeping them.</summary>
    public bool ReplaceCodePrefixes { get; set; }

    /// <summary>Randomise every URL path segment (including api, v2…).</summary>
    public bool ReplaceUrlShape { get; set; }

    /// <summary>Dates can become any date from 1970 to 2035 instead of moving up to two years.</summary>
    public bool DatesAnywhere { get; set; }

    /// <summary>Rename every key, property name, column header and XML name (consistently).</summary>
    public bool RenameAllKeys { get; set; }

    /// <summary>Set all switches to one of the five aggressiveness levels (1 = Light … 5 = Maximum).</summary>
    public FakeOptions WithLevel(int level)
    {
        Aggressiveness.Apply(this, level);
        return this;
    }
}

public sealed record FakeResult(string Output, DataFormat Format, int ReplacedCount, string? Warning);

public static class FakeEngine
{
    public static readonly IReadOnlyDictionary<DataFormat, string> DisplayNames = new Dictionary<DataFormat, string>
    {
        [DataFormat.Auto] = "Auto-detect",
        [DataFormat.Json] = "JSON",
        [DataFormat.JsonLines] = "JSON Lines / NDJSON",
        [DataFormat.Xml] = "XML / SOAP",
        [DataFormat.Html] = "HTML",
        [DataFormat.Csv] = "CSV",
        [DataFormat.Tsv] = "TSV",
        [DataFormat.Yaml] = "YAML",
        [DataFormat.KeyValue] = "INI / TOML / .env / .properties",
        [DataFormat.Sql] = "SQL (INSERT / UPDATE)",
        [DataFormat.MarkdownTable] = "Markdown table",
        [DataFormat.QueryString] = "Query string / form data",
        [DataFormat.Http] = "HTTP request / response",
        [DataFormat.JsObject] = "JavaScript / Python object",
        [DataFormat.PlainText] = "Plain text / logs",
    };

    public static FakeResult Fakeify(string input, DataFormat format = DataFormat.Auto, FakeOptions? options = null)
    {
        options ??= new FakeOptions();
        var faker = new ValueFaker(options);
        if (string.IsNullOrWhiteSpace(input)) return new FakeResult(input, format, 0, null);

        var fmt = format == DataFormat.Auto ? FormatDetector.Detect(input) : format;
        try
        {
            string output = Run(input, fmt, faker);
            return new FakeResult(output, fmt, faker.ReplacedCount, null);
        }
        catch (Exception) when (format == DataFormat.Auto && fmt == DataFormat.Json && JsObjectFaker.Looks(input))
        {
            var relaxed = new ValueFaker(options);
            return new FakeResult(JsObjectFaker.Fake(input, relaxed), DataFormat.JsObject, relaxed.ReplacedCount, null);
        }
        catch (Exception ex) when (format == DataFormat.Auto && fmt != DataFormat.PlainText)
        {
            var fallback = new ValueFaker(options);
            string output = PlainTextFaker.Fake(input, fallback);
            return new FakeResult(output, DataFormat.PlainText, fallback.ReplacedCount,
                $"Could not parse as {DisplayNames[fmt]} ({ex.Message}); treated as plain text.");
        }
    }

    /// <summary>Fake an HTTP body using its Content-Type to pick the format (used by the web service).</summary>
    public static FakeResult FakeBody(string body, string? contentType, FakeOptions? options = null, DataFormat format = DataFormat.Auto)
    {
        if (string.IsNullOrWhiteSpace(body)) return new FakeResult(body, DataFormat.PlainText, 0, null);
        var fmt = format == DataFormat.Auto ? HttpFaker.FormatFromContentType(contentType, body) : format;
        return Fakeify(body, fmt, options) is var r && r.Warning == null ? r : Fakeify(body, DataFormat.Auto, options);
    }

    /// <summary>Parse a short format name such as "json", "csv", "env" or "text".</summary>
    public static DataFormat ParseFormat(string? name) => (name ?? "auto").Trim().ToLowerInvariant().TrimStart('.') switch
    {
        "" or "auto" => DataFormat.Auto,
        "json" => DataFormat.Json,
        "jsonl" or "ndjson" or "jsonlines" => DataFormat.JsonLines,
        "xml" or "soap" => DataFormat.Xml,
        "html" or "htm" => DataFormat.Html,
        "csv" => DataFormat.Csv,
        "tsv" or "tab" => DataFormat.Tsv,
        "yaml" or "yml" => DataFormat.Yaml,
        "ini" or "toml" or "env" or "dotenv" or "properties" or "conf" or "cfg" or "kv" or "keyvalue" => DataFormat.KeyValue,
        "sql" => DataFormat.Sql,
        "md" or "markdown" or "table" => DataFormat.MarkdownTable,
        "query" or "querystring" or "form" or "urlencoded" => DataFormat.QueryString,
        "http" => DataFormat.Http,
        "js" or "javascript" or "jsobject" or "py" or "python" or "json5" or "dict" => DataFormat.JsObject,
        "text" or "txt" or "log" or "plain" or "plaintext" => DataFormat.PlainText,
        var other => Enum.TryParse<DataFormat>(other, true, out var f) ? f : throw new ArgumentException($"Unknown format '{name}'."),
    };

    internal static string Run(string input, DataFormat fmt, ValueFaker faker) => fmt switch
    {
        DataFormat.Json => JsonFaker.Fake(input, faker),
        DataFormat.JsonLines => JsonFaker.FakeLines(input, faker),
        DataFormat.Xml => XmlFaker.Fake(input, faker),
        DataFormat.Html => HtmlFaker.Fake(input, faker),
        DataFormat.Csv => CsvFaker.Fake(input, faker, null),
        DataFormat.Tsv => CsvFaker.Fake(input, faker, '\t'),
        DataFormat.Yaml => YamlFaker.Fake(input, faker),
        DataFormat.KeyValue => KeyValueFaker.Fake(input, faker),
        DataFormat.Sql => SqlFaker.Fake(input, faker),
        DataFormat.MarkdownTable => MarkdownFaker.Fake(input, faker),
        DataFormat.QueryString => QueryStringFaker.Fake(input, faker),
        DataFormat.Http => HttpFaker.Fake(input, faker),
        DataFormat.JsObject => JsObjectFaker.Fake(input, faker),
        _ => PlainTextFaker.Fake(input, faker),
    };
}

public static class FormatDetector
{
    public static DataFormat Detect(string input)
    {
        string t = input.TrimStart('﻿', ' ', '\t', '\r', '\n');
        var lines = input.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return DataFormat.PlainText;

        if (Regex.IsMatch(t, @"^HTTP/\d(?:\.\d)?\s+\d{3}") || Regex.IsMatch(t, @"^(?:GET|POST|PUT|PATCH|DELETE|HEAD|OPTIONS)\s+\S+\s+HTTP/\d"))
            return DataFormat.Http;

        if (t.StartsWith('{') || t.StartsWith('['))
        {
            if (JsonFaker.IsValid(t)) return DataFormat.Json;
            if (lines.Count > 1 && lines.All(l => { var s = l.Trim(); return (s.StartsWith('{') || s.StartsWith('[')) && JsonFaker.IsValid(s); }))
                return DataFormat.JsonLines;
            if (JsObjectFaker.Looks(t)) return DataFormat.JsObject;
        }
        // const user = { … }, module.exports = { … }, data = {'a': 1}  (JS / Python assignments)
        string code = Regex.Replace(t, @"^(?:\s*(?://[^\n]*|/\*[\s\S]*?\*/|#[^\n]*)\s*)+", "");
        if (Regex.IsMatch(code, @"^(?:(?:export\s+)?(?:const|let|var)\s+[\w$]+|module\.exports|[A-Za-z_][\w.]*)\s*(?::\s*[\w<>\[\], ]+)?\s*=\s*[\[{(]") && JsObjectFaker.Looks(t))
            return DataFormat.JsObject;

        if (t.StartsWith('<'))
        {
            if (Regex.IsMatch(t, @"^<!doctype\s+html|<html[\s>]|<(?:body|div|p|span|table|ul|h1|h2|a|br)[\s>/]", RegexOptions.IgnoreCase))
                return DataFormat.Html;
            return XmlFaker.IsValid(t) ? DataFormat.Xml : DataFormat.Html;
        }

        if (Regex.IsMatch(t, @"^\s*(?:--.*\n\s*)*(?:INSERT\s+INTO|UPDATE\s+\S+\s+SET|REPLACE\s+INTO|MERGE\s+INTO)\b", RegexOptions.IgnoreCase))
            return DataFormat.Sql;

        if (lines.Any(l => Regex.IsMatch(l, @"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$")) && lines.Count(l => l.Contains('|')) >= 2)
            return DataFormat.MarkdownTable;

        var content = lines.Where(l => !Regex.IsMatch(l, @"^\s*[#;]")).ToList();
        if (content.Count == 0) return DataFormat.PlainText;

        // key=value files (INI/TOML/.env/.properties)
        int kv = content.Count(l => Regex.IsMatch(l, @"^\s*(?:export\s+)?[A-Za-z_][\w.\-]*\s*=") || Regex.IsMatch(l, @"^\s*\[[^\]]+\]\s*$"));
        if (kv >= Math.Max(1, content.Count * 0.6) && !(content.Count == 1 && content[0].Contains('&')))
            return DataFormat.KeyValue;

        // query string: one line, k=v&k=v
        if (lines.Count == 1 && Regex.IsMatch(t.Trim(), @"^(?:[a-z]+://[^?\s]+\?|\?)?[^=&\s]+=[^&\s]*(?:&[^=&\s]+=[^&\s]*)+$", RegexOptions.IgnoreCase))
            return DataFormat.QueryString;

        // YAML
        int yaml = content.Count(l => Regex.IsMatch(l, @"^\s*(?:-\s+)*(?:""[^""]+""|'[^']+'|[^\s:#,\[\]{}][^:#]*?)\s*:(?:\s|$)") || Regex.IsMatch(l, @"^\s*-(?:\s|$)") || l.Trim() is "---" or "...");
        if (t.StartsWith("---") || (yaml >= content.Count * 0.7 && content.Count >= 1 && lines.Any(l => Regex.IsMatch(l, @"^\s*[^\s:]+:\s"))
             && !CsvFaker.LooksTabular(input, out _)))
        {
            // A single "Key: value" line is more likely plain text.
            if (content.Count >= 2 || t.StartsWith("---")) return DataFormat.Yaml;
        }

        if (CsvFaker.LooksTabular(input, out char delim))
            return delim == '\t' ? DataFormat.Tsv : DataFormat.Csv;

        return DataFormat.PlainText;
    }
}
