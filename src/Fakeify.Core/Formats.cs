using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Fakeify.Core;

// Every handler keeps the original layout (whitespace, order, comments, quoting) and only swaps the values.

internal static class JsonFaker
{
    private static readonly JsonWriterOptions WriterOpts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string JsonString(string value)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOpts)) w.WriteStringValue(value);
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    private static readonly JsonReaderOptions ReaderOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static bool IsValid(string s)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(s.Trim());
            var r = new Utf8JsonReader(bytes, ReaderOpts);
            while (r.Read()) { }
            return r.BytesConsumed == bytes.Length;
        }
        catch { return false; }
    }

    public static string FakeLines(string input, ValueFaker f)
    {
        var parts = Regex.Split(input, @"(\r?\n)");
        var sb = new StringBuilder();
        foreach (var p in parts)
            sb.Append(p.Trim().Length > 0 && p != "\n" && p != "\r\n" ? Fake(p, f) : p);
        return sb.ToString();
    }

    public static string Fake(string input, ValueFaker f)
    {
        var bytes = Encoding.UTF8.GetBytes(input);
        int offset = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) offset = 3;
        var span = bytes.AsSpan(offset);
        var reader = new Utf8JsonReader(span, ReaderOpts);

        var edits = new List<(long start, long len, string text)>();
        var stack = new Stack<(bool isObject, string? hint)>();
        string? lastProp = null;

        while (reader.Read())
        {
            string? hint = stack.Count == 0 ? null : stack.Peek().isObject ? lastProp : stack.Peek().hint;
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                {
                    lastProp = reader.GetString();
                    string fakeKey = f.FakeKey(lastProp ?? "");
                    // The reader has already consumed the ':' — replace only the quoted name.
                    if (fakeKey != lastProp)
                        edits.Add((reader.TokenStartIndex, reader.ValueSpan.Length + 2, JsonString(fakeKey)));
                    break;
                }
                case JsonTokenType.StartObject:
                    stack.Push((true, hint));
                    break;
                case JsonTokenType.StartArray:
                    stack.Push((false, hint));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    stack.Pop();
                    break;
                case JsonTokenType.String:
                {
                    string original = reader.GetString() ?? "";
                    string fake = f.Fake(original, hint);
                    if (fake != original)
                        edits.Add((reader.TokenStartIndex, reader.BytesConsumed - reader.TokenStartIndex, JsonString(fake)));
                    break;
                }
                case JsonTokenType.Number:
                {
                    string raw = Encoding.UTF8.GetString(reader.ValueSpan);
                    string fake = f.Fake(raw, hint);
                    if (!Regex.IsMatch(fake, @"^-?\d+(\.\d+)?([eE][+-]?\d+)?$")) fake = Regex.Replace(fake, @"[^\d.\-eE+]", "");
                    if (fake.Length > 0 && fake != raw) edits.Add((reader.TokenStartIndex, reader.BytesConsumed - reader.TokenStartIndex, fake));
                    break;
                }
                case JsonTokenType.True:
                case JsonTokenType.False:
                {
                    string raw = reader.TokenType == JsonTokenType.True ? "true" : "false";
                    string fake = f.FakeBoolLiteral(raw);
                    if (fake != raw) edits.Add((reader.TokenStartIndex, reader.BytesConsumed - reader.TokenStartIndex, fake));
                    break;
                }
            }
        }

        var outBytes = new List<byte>(bytes.Length + 64);
        outBytes.AddRange(bytes.AsSpan(0, offset).ToArray());
        long pos = 0;
        foreach (var (start, len, text) in edits)
        {
            outBytes.AddRange(span.Slice((int)pos, (int)(start - pos)).ToArray());
            outBytes.AddRange(Encoding.UTF8.GetBytes(text));
            pos = start + len;
        }
        outBytes.AddRange(span.Slice((int)pos).ToArray());
        return Encoding.UTF8.GetString(outBytes.ToArray());
    }
}

internal static class XmlFaker
{
    private static readonly HashSet<string> SkipAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "type", "schemaLocation", "noNamespaceSchemaLocation", "nil", "lang", "space", "encoding", "version", "xmlns", "encodingStyle", "mustUnderstand", "actor",
    };

    public static bool IsValid(string s)
    {
        try { XDocument.Parse(s); return true; } catch { return false; }
    }

    public static string Fake(string input, ValueFaker f)
    {
        var doc = XDocument.Parse(input, LoadOptions.PreserveWhitespace);
        var elements = doc.Descendants().ToList();
        foreach (var el in elements)
        {
            foreach (var a in el.Attributes().ToList())
            {
                if (a.IsNamespaceDeclaration || SkipAttributes.Contains(a.Name.LocalName)) continue;
                a.Value = f.Fake(a.Value, a.Name.LocalName);
            }
            foreach (var t in el.Nodes().OfType<XText>().ToList())
            {
                if (string.IsNullOrWhiteSpace(t.Value)) continue;
                t.Value = f.Fake(t.Value, el.Name.LocalName);
            }
        }

        if (f.Options.RenameAllKeys)
        {
            // Rename after faking so the original names were used as hints. Namespaces are left alone.
            foreach (var el in elements)
            {
                el.Name = el.Name.Namespace + f.FakeKey(el.Name.LocalName);
                var attrs = el.Attributes().ToList();
                if (attrs.Any(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None))
                    el.ReplaceAttributes(attrs.Select(a => a.IsNamespaceDeclaration || a.Name.Namespace != XNamespace.None ? a : new XAttribute(f.FakeKey(a.Name.LocalName), a.Value)));
            }
        }

        var sb = new StringBuilder();
        if (doc.Declaration != null)
        {
            sb.Append(doc.Declaration.ToString());
            var m = Regex.Match(input, @"\?>(\s*)");
            sb.Append(m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "\n");
        }
        sb.Append(doc.ToString(SaveOptions.DisableFormatting).TrimStart());
        if (input.EndsWith('\n') && !sb.ToString().EndsWith('\n')) sb.Append(input.EndsWith("\r\n") ? "\r\n" : "\n");
        return sb.ToString();
    }
}

internal static class HtmlFaker
{
    private static readonly Regex RxTokens = new(
        @"(?<raw><script\b[\s\S]*?</script\s*>|<style\b[\s\S]*?</style\s*>|<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>|<![^>]*>)|(?<tag></?(?<name>[A-Za-z][\w:-]*)(?<attrs>(?:[^>""']|""[^""]*""|'[^']*')*)>)|(?<text>[^<]+)|(?<lt><)",
        RegexOptions.Compiled);

    private static readonly Regex RxAttr = new(@"(?<n>[^\s=/>]+)(?<eq>\s*=\s*)(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))", RegexOptions.Compiled);

    // Text inside these tags is UI chrome / labels, so it is kept and used as a hint for the values next to it.
    private static readonly HashSet<string> LabelTags = new(StringComparer.OrdinalIgnoreCase) { "th", "dt", "label", "button", "legend", "option", "caption", "code", "pre" };
    private static readonly HashSet<string> FakeAttrs = new(StringComparer.OrdinalIgnoreCase) { "value", "title", "alt", "placeholder", "href", "content", "datetime", "aria-label" };

    public static string Fake(string input, ValueFaker f)
    {
        var sb = new StringBuilder(input.Length);
        var openTags = new List<string>();
        var headers = new List<string>();
        int col = -1;
        string? lastLabel = null;
        var labelBuffer = new StringBuilder();

        foreach (Match m in RxTokens.Matches(input))
        {
            if (m.Groups["raw"].Success || m.Groups["lt"].Success) { sb.Append(m.Value); continue; }

            if (m.Groups["tag"].Success)
            {
                string name = m.Groups["name"].Value.ToLowerInvariant();
                bool closing = m.Value.StartsWith("</");
                if (!closing)
                {
                    if (name == "table") headers.Clear();
                    if (name == "tr") col = -1;
                    if (name is "td" or "th") col++;
                    if (LabelTags.Contains(name)) labelBuffer.Clear();
                    if (!m.Value.EndsWith("/>") && name is not ("br" or "img" or "input" or "meta" or "link" or "hr")) openTags.Add(name);
                    sb.Append(FakeTagAttributes(m.Value, name, f));
                }
                else
                {
                    if (LabelTags.Contains(name))
                    {
                        var label = labelBuffer.ToString().Trim();
                        if (name == "th" && col >= 0)
                        {
                            while (headers.Count <= col) headers.Add("");
                            headers[col] = label;
                        }
                        else lastLabel = label;
                    }
                    int idx = openTags.LastIndexOf(name);
                    if (idx >= 0) openTags.RemoveRange(idx, openTags.Count - idx);
                    sb.Append(m.Value);
                }
                continue;
            }

            string text = m.Value;
            string current = openTags.Count > 0 ? openTags[^1] : "";
            if (string.IsNullOrWhiteSpace(text) || openTags.Any(t => LabelTags.Contains(t)) || openTags.Contains("head") && current != "title")
            {
                if (openTags.Any(t => LabelTags.Contains(t))) labelBuffer.Append(WebUtility.HtmlDecode(text));
                sb.Append(text);
                continue;
            }

            string? hint = current;
            if (openTags.Contains("td") && col >= 0 && col < headers.Count && headers[col].Length > 0) hint = headers[col];
            else if (current is "dd" or "span" or "strong" or "b" && lastLabel != null) hint = lastLabel;

            string decoded = WebUtility.HtmlDecode(text);
            string fake = f.Fake(decoded, hint);
            sb.Append(fake == decoded ? text : WebUtility.HtmlEncode(fake).Replace("&#39;", "'"));
        }
        return sb.ToString();
    }

    private static string FakeTagAttributes(string tag, string tagName, ValueFaker f)
    {
        string? nameAttr = RxAttr.Matches(tag).Cast<Match>().FirstOrDefault(a => a.Groups["n"].Value.Equals("name", StringComparison.OrdinalIgnoreCase))?.Groups["v"].Value;
        return RxAttr.Replace(tag, a =>
        {
            string n = a.Groups["n"].Value;
            if (!(FakeAttrs.Contains(n) || n.StartsWith("data-", StringComparison.OrdinalIgnoreCase))) return a.Value;
            if (tagName == "meta" && n.Equals("content", StringComparison.OrdinalIgnoreCase) && (nameAttr is null || nameAttr is "viewport" or "robots" or "charset" or "generator")) return a.Value;
            var g = a.Groups["v"];
            string v = WebUtility.HtmlDecode(g.Value);
            string fake;
            if (n.Equals("href", StringComparison.OrdinalIgnoreCase))
            {
                if (v.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) fake = "mailto:" + f.Fake(v[7..], "email");
                else if (v.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) fake = "tel:" + f.Fake(v[4..], "phone");
                else if (Regex.IsMatch(v, @"^https?://", RegexOptions.IgnoreCase)) fake = f.Fake(v, "url");
                else return a.Value;
            }
            else fake = f.Fake(v, n.Equals("value", StringComparison.OrdinalIgnoreCase) && nameAttr != null ? nameAttr : n.StartsWith("data-") ? n[5..] : n);
            string enc = WebUtility.HtmlEncode(fake).Replace("&#39;", "'");
            return a.Value[..(g.Index - a.Index)] + enc + a.Value[(g.Index - a.Index + g.Length)..];
        });
    }
}

internal static class CsvFaker
{
    private sealed record Field(string Value, bool Quoted);

    public static bool LooksTabular(string input, out char delimiter)
    {
        delimiter = ',';
        int bestCols = 0;
        foreach (var d in new[] { '\t', ',', ';', '|' })
        {
            List<List<Field>> rows;
            try { rows = Parse(input, d, out _, out _).Where(r => !(r.Count == 1 && r[0].Value.Trim().Length == 0)).ToList(); }
            catch { continue; }
            if (rows.Count < 2) continue;
            int cols = rows[0].Count;
            if (cols < 2) continue;
            int same = rows.Count(r => r.Count == cols);
            if (same < rows.Count * 0.9) continue;
            if (cols > bestCols) { bestCols = cols; delimiter = d; }
        }
        return bestCols >= 2;
    }

    public static string Fake(string input, ValueFaker f, char? forcedDelimiter)
    {
        char delim = forcedDelimiter ?? (LooksTabular(input, out var d) ? d : ',');
        var rows = Parse(input, delim, out string newline, out bool trailingNewline);
        if (rows.Count == 0) return input;

        bool hasHeader = rows.Count > 1 && LooksLikeHeader(rows[0].Select(c => c.Value).ToList());
        var headers = hasHeader ? rows[0].Select(c => c.Value.Trim()).ToList() : new List<string>();

        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0) sb.Append(delim);
                var field = row[c];
                string value = field.Value;
                if (hasHeader && r == 0) value = f.FakeKey(value);
                else value = f.Fake(value, c < headers.Count ? headers[c] : null);
                bool quote = field.Quoted || value.Contains(delim) || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
                sb.Append(quote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value);
            }
            if (r < rows.Count - 1 || trailingNewline) sb.Append(newline);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A first row is a header when its cells are distinct, non-empty labels — "q1_2024" and "address2" are fine,
    /// but a cell that is a number, an email, a date, a UUID or similar means the row is data.
    /// </summary>
    internal static bool LooksLikeHeader(List<string> cells) =>
        cells.All(c => c.Trim().Length > 0 && !ValueFaker.LooksLikeDataKey(c) && !Regex.IsMatch(c.Trim(), @"^(true|false|null)$", RegexOptions.IgnoreCase))
        && cells.Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == cells.Count
        && cells.Count(c => Regex.IsMatch(c.Trim(), @"^[\p{L}_ #(][\p{L}\p{N}_ #().\-/]*$")) * 2 >= cells.Count;

    private static List<List<Field>> Parse(string text, char delim, out string newline, out bool trailingNewline)
    {
        newline = text.Contains("\r\n") ? "\r\n" : "\n";
        trailingNewline = text.EndsWith('\n');
        if (trailingNewline) text = text.TrimEnd('\n').TrimEnd('\r');

        var rows = new List<List<Field>>();
        var row = new List<Field>();
        var cur = new StringBuilder();
        bool inQuotes = false, quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                    else inQuotes = false;
                }
                else cur.Append(ch);
                continue;
            }
            if (ch == '"' && cur.ToString().Trim().Length == 0) { inQuotes = true; quoted = true; cur.Clear(); continue; }
            if (ch == delim) { row.Add(new Field(cur.ToString(), quoted)); cur.Clear(); quoted = false; continue; }
            if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
            if (ch == '\n')
            {
                row.Add(new Field(cur.ToString(), quoted)); cur.Clear(); quoted = false;
                rows.Add(row); row = new List<Field>();
                continue;
            }
            cur.Append(ch);
        }
        if (inQuotes) throw new FormatException("Unclosed quote");
        row.Add(new Field(cur.ToString(), quoted));
        rows.Add(row);
        return rows;
    }
}

/// <summary>Shared helpers for quoted scalars and inline [arrays]/{tables} in YAML and TOML.</summary>
internal static class ScalarFaker
{
    private static readonly Regex RxFlowToken = new(@"""(?:[^""\\]|\\.)*""|'(?:[^']|'')*'|[^,\[\]{}]+|[,\[\]{}]", RegexOptions.Compiled);

    public static string FakeScalar(string token, string? hint, ValueFaker f, bool yaml)
    {
        int lead = token.Length - token.TrimStart().Length;
        string pre = token[..lead];
        string v = token.Trim();
        string post = token[(lead + v.Length)..];
        if (v.Length == 0) return token;

        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
        {
            string inner = Regex.Unescape(v[1..^1].Replace("\\\"", "\u0001")).Replace("\u0001", "\"");
            string fake = f.Fake(inner, hint);
            return pre + "\"" + fake.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"" + post;
        }
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'')
        {
            string inner = v[1..^1].Replace("''", "'");
            return pre + "'" + f.Fake(inner, hint).Replace("'", "''") + "'" + post;
        }
        if (v.StartsWith('[') || v.StartsWith('{')) return pre + FakeFlow(v, hint, f, yaml) + post;

        if (yaml)
        {
            // Anchors (&a), aliases (*a) and tags (!!str) are kept.
            var m = Regex.Match(v, @"^((?:[&!][^\s]*\s+)+)(.*)$");
            if (m.Success) return pre + m.Groups[1].Value + FakeScalar(m.Groups[2].Value, hint, f, yaml) + post;
            if (v.StartsWith('*') || v.StartsWith('&') || v.StartsWith('!')) return token;
        }

        string res = f.Fake(v, hint);
        if (yaml && res != v && NeedsYamlQuotes(res, v)) res = "\"" + res.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return pre + res + post;
    }

    private static bool NeedsYamlQuotes(string fake, string original)
    {
        if (Regex.IsMatch(fake, @"^[\-?:,\[\]{}#&*!|>'""%@`]") || fake.Contains(": ") || fake.Contains(" #") || fake.EndsWith(':')) return true;
        bool origNum = Regex.IsMatch(original, @"^[-+]?\d+(\.\d+)?$");
        bool fakeNum = Regex.IsMatch(fake, @"^[-+]?\d+(\.\d+)?$");
        return fakeNum && !origNum;
    }

    public static string FakeFlow(string s, string? hint, ValueFaker f, bool yaml)
    {
        var sb = new StringBuilder();
        var braces = new Stack<char>();
        foreach (Match m in RxFlowToken.Matches(s))
        {
            string t = m.Value;
            if (t is "[" or "{") { braces.Push(t[0]); sb.Append(t); continue; }
            if (t is "]" or "}") { if (braces.Count > 0) braces.Pop(); sb.Append(t); continue; }
            if (t == ",") { sb.Append(t); continue; }

            bool inTable = braces.Count > 0 && braces.Peek() == '{';
            if (inTable)
            {
                var kv = Regex.Match(t, yaml ? @"^(\s*[^:""']+?\s*:\s+)(.*)$" : @"^(\s*[^=""']+?\s*=\s*)(.*)$");
                if (kv.Success)
                {
                    string key = kv.Groups[1].Value.Trim().TrimEnd(':', '=').Trim();
                    sb.Append(kv.Groups[1].Value).Append(FakeScalar(kv.Groups[2].Value, key, f, yaml));
                    continue;
                }
            }
            sb.Append(Regex.IsMatch(t.Trim(), @"^#|^$") ? t : FakeScalar(t, hint, f, yaml));
        }
        return sb.ToString();
    }

    /// <summary>Split "value   # comment" into the value and the comment (ignoring # inside quotes).</summary>
    public static (string value, string comment) SplitComment(string s, bool allowSemicolon)
    {
        bool inD = false, inS = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"' && !inS && (i == 0 || s[i - 1] != '\\')) inD = !inD;
            else if (c == '\'' && !inD) inS = !inS;
            else if (!inD && !inS && (c == '#' || allowSemicolon && c == ';') && (i == 0 || char.IsWhiteSpace(s[i - 1])))
            {
                int start = i;
                while (start > 0 && char.IsWhiteSpace(s[start - 1])) start--;
                return (s[..start], s[start..]);
            }
        }
        return (s, "");
    }
}

internal static class YamlFaker
{
    private static readonly Regex RxKey = new(@"^(?<pre>\s*(?:-\s+)*)(?<key>""[^""]*""|'[^']*'|[^\s#\-\[\]{},'""][^#]*?|-[^\s][^#]*?)(?<sep>\s*:)(?<rest>(?:\s.*)?)$", RegexOptions.Compiled);
    private static readonly Regex RxItem = new(@"^(?<pre>\s*-\s+)(?<val>.+)$", RegexOptions.Compiled);

    public static string Fake(string input, ValueFaker f)
    {
        var parts = Regex.Split(input, @"(\r?\n)");
        var sb = new StringBuilder();
        var stack = new List<(int indent, string key)>();
        int blockIndent = -1;
        string? blockKey = null;

        foreach (var line in parts)
        {
            if (line is "\n" or "\r\n") { sb.Append(line); continue; }
            int indent = line.Length - line.TrimStart().Length;
            string trimmed = line.Trim();

            if (blockIndent >= 0)
            {
                if (trimmed.Length == 0) { sb.Append(line); continue; }
                if (indent > blockIndent) { sb.Append(line[..indent]).Append(f.Fake(line[indent..], blockKey)); continue; }
                blockIndent = -1;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed is "---" or "..." || trimmed.StartsWith("%"))
            {
                sb.Append(line);
                continue;
            }

            var m = RxKey.Match(line);
            if (m.Success)
            {
                int ind = m.Groups["pre"].Length;
                string key = m.Groups["key"].Value.Trim('"', '\'');
                stack.RemoveAll(e => e.indent >= ind);
                stack.Add((ind, key));
                string rest = m.Groups["rest"].Value;
                var (value, comment) = ScalarFaker.SplitComment(rest, false);
                string keyText = m.Groups["key"].Value;
                string newKey = f.FakeKey(key);
                if (newKey != key) keyText = keyText.StartsWith('"') ? "\"" + newKey + "\"" : keyText.StartsWith('\'') ? "'" + newKey + "'" : newKey;
                sb.Append(line[..m.Groups["key"].Index]).Append(keyText).Append(line[(m.Groups["key"].Index + m.Groups["key"].Length)..m.Groups["rest"].Index]);
                if (value.Trim().Length == 0) { sb.Append(rest); continue; }
                if (Regex.IsMatch(value.Trim(), @"^[|>][+\-]?\d*$")) { blockIndent = ind; blockKey = key; sb.Append(rest); continue; }
                sb.Append(ScalarFaker.FakeScalar(value, key, f, yaml: true)).Append(comment);
                continue;
            }

            var item = RxItem.Match(line);
            if (item.Success)
            {
                int ind = item.Groups["pre"].Length;
                string? parentKey = stack.LastOrDefault(e => e.indent < ind).key;
                var (value, comment) = ScalarFaker.SplitComment(item.Groups["val"].Value, false);
                if (Regex.IsMatch(value.Trim(), @"^[|>][+\-]?\d*$")) { blockIndent = indent; blockKey = parentKey; sb.Append(line); continue; }
                sb.Append(item.Groups["pre"].Value).Append(ScalarFaker.FakeScalar(value, parentKey, f, yaml: true)).Append(comment);
                continue;
            }

            sb.Append(line);
        }
        return sb.ToString();
    }
}

internal static class KeyValueFaker
{
    private static readonly Regex RxLine = new(@"^(?<pre>\s*(?:export\s+)?)(?<key>[^=\s\[#;][^=]*?)(?<sep>\s*=\s*)(?<val>.*)$", RegexOptions.Compiled);

    public static string Fake(string input, ValueFaker f)
    {
        var parts = Regex.Split(input, @"(\r?\n)");
        var sb = new StringBuilder();
        string? openArrayKey = null;
        int depth = 0;

        foreach (var line in parts)
        {
            if (line is "\n" or "\r\n") { sb.Append(line); continue; }
            string trimmed = line.Trim();

            if (openArrayKey != null)
            {
                // Continuation line of a multi-line TOML array.
                var (v0, c0) = ScalarFaker.SplitComment(line, false);
                sb.Append(ScalarFaker.FakeFlow(v0, openArrayKey, f, yaml: false)).Append(c0);
                depth += v0.Count(c => c is '[' or '{') - v0.Count(c => c is ']' or '}');
                if (depth <= 0) openArrayKey = null;
                continue;
            }

            if (trimmed.Length == 0 || trimmed[0] is '#' or ';' or '!' || Regex.IsMatch(trimmed, @"^\[\[?[^\]]+\]\]?$"))
            {
                sb.Append(line);
                continue;
            }

            var m = RxLine.Match(line);
            if (!m.Success) { sb.Append(line); continue; }

            string key = m.Groups["key"].Value.Trim().Trim('"');
            string val = m.Groups["val"].Value;
            string newKey = f.FakeKey(key);
            if (newKey != key)
            {
                var kg = m.Groups["key"];
                string keyText = kg.Value.Replace(key, newKey);
                sb.Append(line[..kg.Index]).Append(keyText).Append(line[(kg.Index + kg.Length)..m.Groups["val"].Index]);
            }
            else sb.Append(line[..m.Groups["val"].Index]);

            string vt = val.TrimStart();
            if (vt.StartsWith('[') || vt.StartsWith('{'))
            {
                var (v, c) = ScalarFaker.SplitComment(val, false);
                sb.Append(ScalarFaker.FakeFlow(v, key, f, yaml: false)).Append(c);
                depth = v.Count(ch => ch is '[' or '{') - v.Count(ch => ch is ']' or '}');
                if (depth > 0) openArrayKey = key;
                continue;
            }
            if (vt.StartsWith('"') || vt.StartsWith('\''))
            {
                char q = vt[0];
                int close = vt.IndexOf(q, 1);
                while (close > 0 && q == '"' && vt[close - 1] == '\\') close = vt.IndexOf(q, close + 1);
                if (close > 0)
                {
                    string lead = val[..(val.Length - vt.Length)];
                    sb.Append(lead).Append(ScalarFaker.FakeScalar(vt[..(close + 1)], key, f, yaml: false)).Append(vt[(close + 1)..]);
                    continue;
                }
            }
            var (bare, comment) = ScalarFaker.SplitComment(val, true);
            sb.Append(bare.Trim().Length == 0 ? bare : f.Fake(bare, key)).Append(comment);
        }
        return sb.ToString();
    }
}

internal static class SqlFaker
{
    private static readonly Regex RxTok = new(
        @"(?<c>--[^\n]*|/\*[\s\S]*?\*/)|(?<s>[NnEe]?'(?:[^']|'')*')|(?<qi>""(?:[^""]|"""")*""|`[^`]*`|\[[^\]\r\n]*\])|(?<num>(?<![\w.])\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)|(?<w>[A-Za-z_@#][\w$#@]*)|(?<p>[\s\S])",
        RegexOptions.Compiled);

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "WHERE", "AND", "OR", "NOT", "IN", "IS", "LIKE", "REPLACE", "MERGE", "SELECT", "FROM",
        "NULL", "TRUE", "FALSE", "DEFAULT", "BETWEEN", "ON", "CONFLICT", "DO", "NOTHING", "DUPLICATE", "KEY", "RETURNING", "LIMIT", "IGNORE", "VALUE",
    };

    private enum Mode { None, InsertTable, InsertCols, AfterCols, Values, Set, Where }

    public static string Fake(string input, ValueFaker f)
    {
        var sb = new StringBuilder(input.Length);
        var mode = Mode.None;
        var columns = new List<string>();
        int depth = 0, colIndex = 0;
        string? lastIdent = null;

        foreach (Match m in RxTok.Matches(input))
        {
            string t = m.Value;
            if (m.Groups["c"].Success) { sb.Append(t); continue; }

            if (m.Groups["w"].Success)
            {
                string u = t.ToUpperInvariant();
                switch (u)
                {
                    case "INSERT" or "REPLACE" or "MERGE": mode = Mode.InsertTable; columns.Clear(); break;
                    case "VALUES" or "VALUE" when mode is Mode.InsertTable or Mode.AfterCols or Mode.InsertCols: mode = Mode.Values; depth = 0; break;
                    case "UPDATE": mode = Mode.None; columns.Clear(); break;
                    case "SET": mode = Mode.Set; break;
                    case "WHERE": mode = Mode.Where; break;
                    case "SELECT" when mode != Mode.Values: mode = Mode.None; break;
                }
                if ((u is "TRUE" or "FALSE") && mode is Mode.Values or Mode.Set) { sb.Append(f.FakeBoolLiteral(t)); continue; }
                if (!Keywords.Contains(t))
                {
                    if (mode == Mode.InsertCols) columns.Add(t);
                    lastIdent = t;
                }
                sb.Append(t);
                continue;
            }

            if (m.Groups["qi"].Success)
            {
                string id = t[1..^1];
                if (mode == Mode.InsertCols) columns.Add(id);
                lastIdent = id;
                sb.Append(t);
                continue;
            }

            if (m.Groups["p"].Success)
            {
                switch (t)
                {
                    case "(" when mode == Mode.InsertTable: mode = Mode.InsertCols; break;
                    case "(" when mode == Mode.Values: depth++; if (depth == 1) colIndex = 0; break;
                    case ")" when mode == Mode.InsertCols: mode = Mode.AfterCols; break;
                    case ")" when mode == Mode.Values: depth--; break;
                    case "," when mode == Mode.Values && depth == 1: colIndex++; break;
                    case ";": mode = Mode.None; columns.Clear(); lastIdent = null; break;
                }
                sb.Append(t);
                continue;
            }

            // Literal (string or number)
            bool fakeIt = mode is Mode.Values or Mode.Set or Mode.Where;
            if (!fakeIt) { sb.Append(t); continue; }
            string? hint = mode == Mode.Values && depth >= 1 && colIndex < columns.Count ? columns[colIndex] : lastIdent;

            if (m.Groups["s"].Success)
            {
                int q = t.IndexOf('\'');
                string prefix = t[..q];
                string inner = t[(q + 1)..^1].Replace("''", "'");
                sb.Append(prefix).Append('\'').Append(f.Fake(inner, hint).Replace("'", "''")).Append('\'');
            }
            else sb.Append(f.Fake(t, hint));
        }
        return sb.ToString();
    }
}

internal static class MarkdownFaker
{
    private static readonly Regex RxSep = new(@"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$", RegexOptions.Compiled);

    public static string Fake(string input, ValueFaker f)
    {
        var parts = Regex.Split(input, @"(\r?\n)");
        var lines = parts.Where((_, i) => i % 2 == 0).ToList();
        var seps = parts.Where((_, i) => i % 2 == 1).ToList();
        var output = new List<string>(lines.Count);
        List<string>? headers = null;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (i + 1 < lines.Count && RxSep.IsMatch(lines[i + 1]) && line.Contains('|'))
            {
                headers = SplitRow(line).cells.Select(c => c.Trim()).ToList();
                output.Add(f.Options.RenameAllKeys ? RenameHeader(line, f) : line);
                continue;
            }
            if (RxSep.IsMatch(line)) { output.Add(line); continue; }
            if (headers != null && line.Contains('|'))
            {
                output.Add(FakeRow(line, headers, f));
                continue;
            }
            headers = null;
            output.Add(PlainTextFaker.Fake(line, f));
        }

        var sb = new StringBuilder();
        for (int i = 0; i < output.Count; i++)
        {
            sb.Append(output[i]);
            if (i < seps.Count) sb.Append(seps[i]);
        }
        return sb.ToString();
    }

    private static (List<string> cells, string lead, string trail) SplitRow(string line)
    {
        string s = line;
        string lead = "", trail = "";
        var ml = Regex.Match(s, @"^\s*\|");
        if (ml.Success) { lead = ml.Value; s = s[ml.Length..]; }
        var mt = Regex.Match(s, @"\|\s*$");
        if (mt.Success) { trail = mt.Value; s = s[..mt.Index]; }
        var cells = Regex.Split(s, @"(?<!\\)\|").ToList();
        return (cells, lead, trail);
    }

    private static string RenameHeader(string line, ValueFaker f)
    {
        var (cells, lead, trail) = SplitRow(line);
        for (int c = 0; c < cells.Count; c++)
        {
            string content = cells[c].Trim();
            if (content.Length == 0) continue;
            int l = cells[c].Length - cells[c].TrimStart().Length;
            string renamed = f.FakeKey(content);
            int width = cells[c].Length - l;
            cells[c] = cells[c][..l] + (renamed.Length + 1 <= width ? renamed.PadRight(width) : renamed + " ");
        }
        return lead + string.Join("|", cells) + trail;
    }

    private static string FakeRow(string line, List<string> headers, ValueFaker f)
    {
        var (cells, lead, trail) = SplitRow(line);
        for (int c = 0; c < cells.Count; c++)
        {
            string cell = cells[c];
            string content = cell.Trim();
            if (content.Length == 0) continue;
            int l = cell.Length - cell.TrimStart().Length;
            string fake = f.Fake(content.Replace("\\|", "|"), c < headers.Count ? headers[c] : null).Replace("|", "\\|");
            int width = cell.Length - l;
            string padded = fake.Length + 1 <= width ? fake.PadRight(width) : fake + (cell.EndsWith(' ') ? " " : "");
            cells[c] = cell[..l] + padded;
        }
        return lead + string.Join("|", cells) + trail;
    }
}

internal static class QueryStringFaker
{
    public static string Fake(string input, ValueFaker f)
    {
        string s = input.Trim();
        string trailing = input[input.TrimEnd().Length..];
        string leading = input[..(input.Length - input.TrimStart().Length)];
        int q = s.IndexOf('?');
        string prefix = q >= 0 ? s[..(q + 1)] : "";
        string rest = q >= 0 ? s[(q + 1)..] : s;
        string frag = "";
        int h = rest.IndexOf('#');
        if (h >= 0) { frag = rest[h..]; rest = rest[..h]; }
        return leading + prefix + FakePairs(rest, f) + frag + trailing;
    }

    public static string FakePairs(string pairs, ValueFaker f)
    {
        return string.Join("&", pairs.Split('&').Select(p =>
        {
            int eq = p.IndexOf('=');
            if (eq < 0) return p;
            string key = p[..eq], val = p[(eq + 1)..];
            string decodedKey;
            try { decodedKey = Uri.UnescapeDataString(key); } catch { decodedKey = key; }
            string newKey = f.FakeKey(decodedKey);
            if (newKey != decodedKey) key = Uri.EscapeDataString(newKey);
            if (val.Length == 0) return key + "=";
            bool plus = val.Contains('+');
            string decoded;
            try { decoded = Uri.UnescapeDataString(val.Replace('+', ' ')); } catch { decoded = val; }
            string fake = f.Fake(decoded, decodedKey);
            if (fake == decoded) return key + "=" + val;
            string enc = Uri.EscapeDataString(fake);
            if (plus || !val.Contains("%20")) enc = enc.Replace("%20", "+");
            return key + "=" + enc;
        }));
    }
}

public static class HttpFaker
{
    internal static string Fake(string input, ValueFaker f)
    {
        var split = Regex.Match(input, @"\r?\n\r?\n");
        string head = split.Success ? input[..split.Index] : input;
        string sep = split.Success ? split.Value : "";
        string body = split.Success ? input[(split.Index + split.Length)..] : "";

        var headLines = Regex.Split(head, @"(\r?\n)");
        string contentType = "";
        foreach (var l in headLines)
        {
            var m = Regex.Match(l, @"^content-type\s*:\s*(.+)$", RegexOptions.IgnoreCase);
            if (m.Success) contentType = m.Groups[1].Value.ToLowerInvariant();
        }

        string newBody = body;
        if (body.Trim().Length > 0)
        {
            DataFormat fmt = FormatFromContentType(contentType, body);
            if (fmt == DataFormat.Http) fmt = DataFormat.PlainText;
            try { newBody = FakeEngine.Run(body, fmt, f); }
            catch { newBody = PlainTextFaker.Fake(body, f); }
        }

        var sb = new StringBuilder();
        for (int i = 0; i < headLines.Length; i++)
        {
            string l = headLines[i];
            if (i == 0 || l is "\n" or "\r\n") { sb.Append(l); continue; }
            var m = Regex.Match(l, @"^(?<name>[A-Za-z0-9\-]+)(?<sep>\s*:\s*)(?<val>.*)$");
            if (!m.Success) { sb.Append(l); continue; }
            string name = m.Groups["name"].Value, val = m.Groups["val"].Value;
            string lname = name.ToLowerInvariant();
            sb.Append(name).Append(m.Groups["sep"].Value).Append(FakeHeader(lname, val, f, newBody, body));
        }
        return sb.Append(sep).Append(newBody).ToString();
    }

    public static DataFormat FormatFromContentType(string? contentType, string body)
    {
        string c = (contentType ?? "").ToLowerInvariant();
        var fmt = c switch
        {
            _ when c.Contains("ndjson") || c.Contains("jsonl") || c.Contains("json-seq") => DataFormat.JsonLines,
            _ when c.Contains("json") => DataFormat.Json,
            _ when c.Contains("html") => DataFormat.Html,
            _ when c.Contains("xml") => DataFormat.Xml,
            _ when c.Contains("x-www-form-urlencoded") => DataFormat.QueryString,
            _ when c.Contains("csv") => DataFormat.Csv,
            _ when c.Contains("tab-separated") => DataFormat.Tsv,
            _ when c.Contains("yaml") => DataFormat.Yaml,
            _ when c.Contains("markdown") => DataFormat.MarkdownTable,
            _ when c.Contains("sql") => DataFormat.Sql,
            _ => FormatDetector.Detect(body),
        };
        return fmt == DataFormat.Http ? DataFormat.PlainText : fmt;
    }

    private static string FakeHeader(string name, string val, ValueFaker f, string newBody, string oldBody)
    {
        switch (name)
        {
            case "content-length":
                return oldBody.Length > 0 ? Encoding.UTF8.GetByteCount(newBody).ToString() : val;
            case "date" or "last-modified" or "expires" or "if-modified-since" or "if-unmodified-since":
                return f.Fake(val, "date");
            case "location" or "referer" or "origin" or "content-location":
                return f.Fake(val, "url");
            case "authorization" or "proxy-authorization":
            {
                var m = Regex.Match(val, @"^(\w+\s+)(.+)$");
                return m.Success ? m.Groups[1].Value + f.Fake(m.Groups[2].Value, "token") : f.Fake(val, "token");
            }
            case "cookie":
                return Regex.Replace(val, @"(?<=(?:^|;\s*)[^=;\s]+=)[^;]*", m => f.Fake(m.Value, "token"));
            case "set-cookie":
            {
                var parts = val.Split(';');
                int eq = parts[0].IndexOf('=');
                if (eq > 0) parts[0] = parts[0][..(eq + 1)] + f.Fake(parts[0][(eq + 1)..], "token");
                for (int i = 1; i < parts.Length; i++)
                {
                    var kv = Regex.Match(parts[i], @"^(\s*expires=)(.+)$", RegexOptions.IgnoreCase);
                    if (kv.Success) parts[i] = kv.Groups[1].Value + f.Fake(kv.Groups[2].Value, "date");
                }
                return string.Join(';', parts);
            }
            case "etag":
                return Regex.Replace(val, @"[A-Za-z0-9\-]{4,}", m => f.Fake(m.Value, "token"));
        }
        if (name.Contains("request-id") || name.Contains("correlation") || name.Contains("trace") || name.EndsWith("-id") || name.Contains("api-key") || name.Contains("token") || name == "x-amz-cf-id")
            return f.Fake(val, "token");
        if (name.Contains("forwarded-for") || name == "x-real-ip")
            return Regex.Replace(val, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", m => f.Fake(m.Value));
        return val;
    }
}

internal static class PlainTextFaker
{
    private static readonly Regex RxTokens = new(
        @"(?<kv>(?<k>\b[A-Za-z_][\w.\-]*)=(?<v>""[^""]*""|'[^']*'|[^\s,;&]+))|" +
        @"(?:https?|ftp|wss?)://[^\s""'<>)\]]+" +
        @"|[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}" +
        @"|\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b" +
        @"|\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?)?\b" +
        @"|\b\d{1,2}/\d{1,2}/\d{2,4}\b" +
        @"|\b\d{1,2}:\d{2}(?::\d{2})?(?:\s?[AaPp][Mm])?\b" +
        @"|\b(?:\d{1,3}\.){3}\d{1,3}\b" +
        @"|\b(?:\d{4}[ -]){3}\d{4}\b" +
        @"|\b\d{3}-\d{2}-\d{4}\b" +
        @"|(?<![\w+])\+?(?:\d{1,3}[\s.-])?\(?\d{3}\)?[\s.-]\d{3}[\s.-]\d{4}\b" +
        @"|[$€£¥₹]\s?\d[\d,]*(?:\.\d+)?" +
        @"|\b[0-9a-fA-F]{32,64}\b" +
        @"|(?<![\w.])\d+(?:[.,]\d+)?(?![\w])",
        RegexOptions.Compiled);

    private static readonly Regex RxLabelLine = new(@"^(?<pre>\s*[-*•]?\s*)(?<key>[A-Za-z][A-Za-z0-9 _./\-]{0,30}?)(?<sep>\s*[:=]\s+|\s*=\s*)(?<val>\S.*)$", RegexOptions.Compiled);

    private static readonly string[] SemanticKeyParts =
    {
        "name", "email", "phone", "mobile", "address", "street", "city", "state", "country", "zip", "postal", "company", "employer",
        "username", "user", "login", "password", "token", "secret", "customer", "contact", "author", "owner", "title", "dob", "birth",
        "ssn", "account", "card", "iban", "website", "url", "organization", "department", "manager", "description", "note", "comment",
    };

    public static string Fake(string input, ValueFaker f)
    {
        var parts = Regex.Split(input, @"(\r?\n)");
        var sb = new StringBuilder(input.Length);
        foreach (var line in parts)
        {
            if (line is "\n" or "\r\n") { sb.Append(line); continue; }
            var m = RxLabelLine.Match(line);
            if (f.Options.ReplaceAllWords)
            {
                // Maximum-style faking: every word goes, labels are renamed only with "rename every key".
                if (m.Success && !Regex.IsMatch(m.Groups["val"].Value, @"^[\[{(]"))
                {
                    var k = m.Groups["key"];
                    sb.Append(line[..k.Index]).Append(f.FakeKey(k.Value)).Append(line[(k.Index + k.Length)..m.Groups["val"].Index])
                      .Append(f.Fake(m.Groups["val"].Value, k.Value));
                }
                else sb.Append(f.FakeFreeText(line));
                continue;
            }
            if (m.Success && !Regex.IsMatch(m.Groups["val"].Value, @"^[\[{(]"))
            {
                string nk = ValueFaker.NormalizeKey(m.Groups["key"].Value);
                if (SemanticKeyParts.Any(p => nk.Contains(p)))
                {
                    sb.Append(line[..m.Groups["val"].Index]).Append(f.Fake(m.Groups["val"].Value, m.Groups["key"].Value));
                    continue;
                }
            }
            sb.Append(FakeTokens(line, f));
        }
        return sb.ToString();
    }

    /// <summary>Replace only identifiable tokens (emails, URLs, numbers, dates, key=value pairs …) inside free text.</summary>
    public static string FakeTokens(string text, ValueFaker f, Func<string, string>? gaps = null)
    {
        if (gaps == null) return RxTokens.Replace(text, t => FakeToken(t, f));
        // Also rewrite the text between tokens (used when every word must go).
        var sb = new StringBuilder(text.Length);
        int pos = 0;
        foreach (Match t in RxTokens.Matches(text))
        {
            sb.Append(gaps(text[pos..t.Index])).Append(FakeToken(t, f));
            pos = t.Index + t.Length;
        }
        return sb.Append(gaps(text[pos..])).ToString();
    }

    private static string FakeToken(Match t, ValueFaker f)
    {
        if (!t.Groups["kv"].Success) return f.Fake(t.Value);
        var v = t.Groups["v"];
        string val = v.Value, key = t.Groups["k"].Value, fake;
        if (val.Length >= 2 && (val[0] == '"' || val[0] == '\'') && val[^1] == val[0]) fake = val[0] + f.Fake(val[1..^1], key) + val[0];
        else fake = f.Fake(val, key);
        string newKey = f.FakeKey(key);
        return newKey + t.Value[key.Length..(v.Index - t.Index)] + fake;
    }
}
