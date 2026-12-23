using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Fakeify.Core;

namespace Fakeify.Documents;

/// <summary>
/// Fakes Word (.docx), Excel (.xlsx) and PowerPoint (.pptx) files: the text of every paragraph, cell, comment,
/// header, footer, chart and text box, the document properties (author, title …), link targets and any embedded
/// Office file. Formatting is kept: replacements go into the same runs, so bold stays bold.
/// </summary>
internal static class OoxmlFaker
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    public static DocumentKind Detect(byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            if (zip.GetEntry("word/document.xml") != null || zip.Entries.Any(e => e.FullName.StartsWith("word/", StringComparison.Ordinal) && e.FullName.EndsWith("document.xml", StringComparison.Ordinal))) return DocumentKind.Word;
            if (zip.GetEntry("xl/workbook.xml") != null) return DocumentKind.Excel;
            if (zip.GetEntry("ppt/presentation.xml") != null) return DocumentKind.PowerPoint;
        }
        catch (InvalidDataException) { }
        return DocumentKind.Unknown;
    }

    private sealed class Package
    {
        public readonly List<string> Order = new();
        public readonly Dictionary<string, byte[]> Raw = new(StringComparer.Ordinal);
        public readonly Dictionary<string, XDocument> Xml = new(StringComparer.Ordinal);
        public readonly HashSet<string> Removed = new(StringComparer.Ordinal);

        public XDocument? Doc(string name)
        {
            if (Xml.TryGetValue(name, out var d)) return d;
            if (!Raw.TryGetValue(name, out var bytes)) return null;
            try
            {
                using var ms = new MemoryStream(bytes);
                d = XDocument.Load(ms, LoadOptions.PreserveWhitespace);
                Xml[name] = d;
                return d;
            }
            catch (XmlException) { return null; }
        }
    }

    public static DocumentResult Fake(byte[] data, DocumentKind kind, DocumentFaker df)
    {
        var result = new DocumentResult
        {
            Kind = kind,
            Extension = kind switch { DocumentKind.Word => ".docx", DocumentKind.Excel => ".xlsx", _ => ".pptx" },
        };
        var pkg = Load(data);
        var originalTexts = new List<string>();
        var fakeTexts = new List<string>();
        FakePackage(pkg, kind, df, result, originalTexts, fakeTexts, depth: 0);
        result.Output = Save(pkg);
        result.OriginalText = Join(originalTexts, kind);
        result.FakeText = Join(fakeTexts, kind);
        result.Pages = originalTexts.Count;
        DocumentFakeifier.CheckLeaks(result, df, ReadBackTexts(result.Output, kind));
        return result;
    }

    private static string Join(List<string> parts, DocumentKind kind)
    {
        var label = kind switch { DocumentKind.Excel => "Sheet", DocumentKind.PowerPoint => "Slide", _ => "Part" };
        if (parts.Count == 1 && kind == DocumentKind.Word) return parts[0].TrimEnd();
        var sb = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append("\n\n");
            sb.Append("── ").Append(label).Append(' ').Append(i + 1).Append(" ──\n").Append(parts[i].TrimEnd());
        }
        return sb.ToString();
    }

    private static Package Load(byte[] data)
    {
        var pkg = new Package();
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith('/')) continue;
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            pkg.Order.Add(e.FullName);
            pkg.Raw[e.FullName] = ms.ToArray();
        }
        return pkg;
    }

    private static byte[] Save(Package pkg)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in pkg.Order)
            {
                if (pkg.Removed.Contains(name)) continue;
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero); // no real timestamps
                using var s = entry.Open();
                if (pkg.Xml.TryGetValue(name, out var doc))
                {
                    using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = doc.Declaration == null });
                    doc.Save(w);
                }
                else s.Write(pkg.Raw[name]);
            }
        }
        return ms.ToArray();
    }

    private static readonly Regex RxSkipPart = new(
        @"(?:^|/)(?:styles|stylesWithEffects|theme\d*|fontTable|settings|webSettings|numbering|presProps|viewProps|tableStyles|calcChain|vbaData|commentsIds|commentsExtensible|people)\.xml$|^\[Content_Types\]\.xml$|/theme/|/slideMasters/|/slideLayouts/|/notesMasters/|/handoutMasters/|\.rels$",
        RegexOptions.Compiled);

    private static void FakePackage(Package pkg, DocumentKind kind, DocumentFaker df, DocumentResult result, List<string> originalTexts, List<string> fakeTexts, int depth)
    {
        // The thumbnail is a picture of the first page with the real values on it.
        foreach (var thumb in pkg.Order.Where(n => Regex.IsMatch(n, @"^docProps/thumbnail\.\w+$", RegexOptions.IgnoreCase)).ToList())
        {
            pkg.Removed.Add(thumb);
            var rels = pkg.Doc("_rels/.rels");
            rels?.Root?.Elements().Where(e => (string?)e.Attribute("Target") is string t && t.TrimStart('/').Equals(thumb, StringComparison.OrdinalIgnoreCase)).Remove();
        }

        var textParts = pkg.Order.Where(n => n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !RxSkipPart.IsMatch(n) && !pkg.Removed.Contains(n)).ToList();
        textParts = textParts.OrderBy(n => PartRank(n, kind)).ThenBy(n => n, StringComparer.Ordinal).ToList();

        SpreadsheetContext? sheet = kind == DocumentKind.Excel ? new SpreadsheetContext(pkg) : null;

        // Pass 1: learn names, companies and places from all the text.
        foreach (var name in textParts)
        {
            var doc = pkg.Doc(name);
            if (doc?.Root == null) continue;
            if (sheet != null && sheet.IsSpecial(name)) continue;
            var text = string.Join("\n", Paragraphs(doc.Root).Select(p => string.Concat(p.Select(s => s.Value))));
            if (text.Length > 0) df.Learn(text);
        }
        sheet?.Learn(df);

        // Pass 2: fake.
        foreach (var name in textParts)
        {
            var doc = pkg.Doc(name);
            if (doc?.Root == null) continue;
            bool visible = IsMainPart(name, kind);
            if (sheet != null && sheet.IsSpecial(name))
            {
                if (name == sheet.SharedStringsPart)
                {
                    var (o, f) = sheet.FakeSharedStrings(df);
                    sheet.SharedOriginal = o; sheet.SharedFake = f;
                }
                continue;
            }
            var orig = new StringBuilder();
            var fake = new StringBuilder();
            foreach (var para in Paragraphs(doc.Root))
            {
                string before = string.Concat(para.Select(s => s.Value));
                FakeSegments(para, df.Scan);
                if (visible && before.Trim().Length > 0)
                {
                    orig.Append(before).Append('\n');
                    fake.Append(string.Concat(para.Select(s => s.Element?.Value ?? s.Value))).Append('\n');
                }
            }
            FakeLooseText(doc.Root, df, name);
            if (visible && depth == 0 && orig.Length > 0)
            {
                if (kind == DocumentKind.Word && originalTexts.Count > 0) { originalTexts[0] += orig.ToString(); fakeTexts[0] += fake.ToString(); }
                else { originalTexts.Add(orig.ToString()); fakeTexts.Add(fake.ToString()); }
            }
        }

        if (sheet != null)
        {
            var sheetTexts = sheet.FakeWorksheets(df);
            if (depth == 0)
            {
                originalTexts.Clear(); fakeTexts.Clear();
                foreach (var (o, f) in sheetTexts) { originalTexts.Add(o); fakeTexts.Add(f); }
            }
        }

        FakeProperties(pkg, df);
        FakeExternalLinks(pkg, df);
        FakeAuthors(pkg);
        HandleMedia(pkg, df, result, kind, depth, originalTexts, fakeTexts);
    }

    private static int PartRank(string name, DocumentKind kind) =>
        name.Contains("sharedStrings") ? 0 : name.Contains("/document.xml") || name.Contains("/slides/slide") ? 1 : 2;

    private static bool IsMainPart(string name, DocumentKind kind) => kind switch
    {
        DocumentKind.Word => Regex.IsMatch(name, @"^word/(?:document|header\d*|footer\d*|footnotes|endnotes)\.xml$"),
        DocumentKind.PowerPoint => Regex.IsMatch(name, @"^ppt/slides/slide\d+\.xml$"),
        _ => false,
    };

    // ─────────────────────────────── paragraphs ───────────────────────────────

    /// <summary>A piece of a paragraph's text: a text element that can be changed, or a tab/break that cannot.</summary>
    private sealed record Segment(XElement? Element, string Value);

    private static bool IsTextElement(XElement e) =>
        e.Name.LocalName is "t" or "delText" && (e.Name.NamespaceName.Contains("wordprocessingml") || e.Name.NamespaceName.Contains("drawingml") || e.Name.NamespaceName.Contains("spreadsheetml") || e.Name.NamespaceName.Contains("purl.oclc.org"));

    private static bool IsParagraph(XElement e) =>
        e.Name.LocalName == "p" && (e.Name.NamespaceName.Contains("wordprocessingml") || e.Name.NamespaceName.Contains("drawingml") || e.Name.NamespaceName.Contains("purl.oclc.org"));

    /// <summary>Every paragraph (w:p, a:p) as a list of segments, not counting paragraphs nested inside text boxes twice.</summary>
    private static IEnumerable<List<Segment>> Paragraphs(XElement root)
    {
        foreach (var p in root.Descendants().Where(IsParagraph).ToList())
        {
            var segs = new List<Segment>();
            foreach (var e in p.Descendants())
            {
                if (NearestParagraph(e) != p) continue;
                if (IsTextElement(e)) segs.Add(new Segment(e, e.Value));
                else if (e.Name.LocalName is "tab" && !e.HasElements && e.Parent?.Name.LocalName is "r") segs.Add(new Segment(null, "\t"));
                else if (e.Name.LocalName is "br" or "cr" && (e.Parent?.Name.LocalName is "r" || e.Parent == p)) segs.Add(new Segment(null, "\n"));
            }
            if (segs.Count > 0) yield return segs;
        }
    }

    private static XElement? NearestParagraph(XElement e)
    {
        for (var a = e.Parent; a != null; a = a.Parent) if (IsParagraph(a)) return a;
        return null;
    }

    /// <summary>Apply the replacements found in the joined text back onto the text elements they came from.</summary>
    private static void FakeSegments(List<Segment> segs, Func<string, IReadOnlyList<TextReplacement>> scan)
    {
        string full = string.Concat(segs.Select(s => s.Value));
        if (full.Trim().Length == 0) return;
        var reps = scan(full);
        if (reps.Count == 0) return;

        var owner = new int[full.Length];
        int pos = 0;
        for (int i = 0; i < segs.Count; i++)
            for (int k = 0; k < segs[i].Value.Length; k++) owner[pos++] = i;

        var drop = new bool[full.Length];
        var insert = new string?[full.Length];
        foreach (var r in reps)
        {
            int first = -1;
            for (int p = r.Start; p < r.Start + r.Length; p++) if (segs[owner[p]].Element != null) { first = p; break; }
            if (first < 0) continue;
            insert[first] = (insert[first] ?? "") + r.Replacement;
            for (int p = r.Start; p < r.Start + r.Length; p++) if (segs[owner[p]].Element != null) drop[p] = true;
        }

        pos = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            var seg = segs[i];
            if (seg.Element == null) { pos += seg.Value.Length; continue; }
            var sb = new StringBuilder();
            bool changed = false;
            for (int k = 0; k < seg.Value.Length; k++, pos++)
            {
                if (insert[pos] != null) { sb.Append(insert[pos]); changed = true; }
                if (!drop[pos]) sb.Append(seg.Value[k]); else changed = true;
            }
            if (!changed) continue;
            seg.Element.Value = sb.ToString();
            if (seg.Element.Name.NamespaceName.Contains("wordprocessingml") || seg.Element.Name.NamespaceName.Contains("spreadsheetml"))
                seg.Element.SetAttributeValue(XmlNs + "space", "preserve");
        }
    }

    /// <summary>Text outside paragraphs: field codes, chart values, custom XML, document variables, alt text.</summary>
    private static void FakeLooseText(XElement root, DocumentFaker df, string partName)
    {
        foreach (var e in root.Descendants().ToList())
        {
            if (e.HasElements) continue;
            var ln = e.Name.LocalName;
            if (IsTextElement(e) && NearestParagraph(e) != null) continue;
            if (ln == "v" && e.Name.NamespaceName.Contains("chart"))
            {
                // Cached chart values: numbers stay numbers.
                var v = e.Value.Trim();
                if (double.TryParse(v, NumberStyles.Float, Inv, out var d))
                {
                    int dec = v.Contains('.') ? v.Length - v.IndexOf('.') - 1 : 0;
                    e.Value = df.FakeAmountValue(d, Math.Min(dec, 6)).ToString(Inv);
                }
                else e.Value = df.Apply(e.Value);
                continue;
            }
            if (ln is "instrText")
            {
                e.Value = Regex.Replace(e.Value, "\"[^\"]*\"", m => "\"" + df.Apply(m.Value.Trim('"')) + "\"");
                continue;
            }
            if (ln is "f" or "formatCode" or "numFmt") continue;
            if (IsTextElement(e) || partName.StartsWith("customXml/item", StringComparison.Ordinal) || ln is "lpwstr" or "lpstr" or "bstr")
                if (e.Value.Trim().Length > 0) e.Value = df.Apply(e.Value);
        }
        // Alternative text of pictures and shapes, and document variables.
        foreach (var e in root.Descendants())
        {
            foreach (var attrName in new[] { "descr", "title", "name" })
            {
                var a = e.Attribute(attrName);
                if (a == null || e.Name.LocalName is not ("docPr" or "cNvPr")) continue;
                if (attrName == "name") continue;
                a.Value = df.Apply(a.Value);
            }
            if (e.Name.LocalName == "docVar" && e.Attribute(e.Name.Namespace + "val") is { } val) val.Value = df.Apply(val.Value);
        }
    }

    // ─────────────────────────────── properties, links, authors ───────────────────────────────

    private static void FakeProperties(Package pkg, DocumentFaker df)
    {
        var core = pkg.Doc("docProps/core.xml");
        if (core?.Root != null)
        {
            foreach (var e in core.Root.Elements())
            {
                switch (e.Name.LocalName)
                {
                    case "creator": case "lastModifiedBy": e.Value = "Fakeify"; break;
                    case "title": case "subject": case "description": case "keywords": case "category": case "contentStatus": case "identifier":
                        e.Value = df.Apply(e.Value); break;
                    case "lastPrinted": e.Remove(); break;
                }
            }
            foreach (var e in core.Root.Elements().Where(e => e.Name.LocalName is "lastPrinted").ToList()) e.Remove();
        }
        var app = pkg.Doc("docProps/app.xml");
        if (app?.Root != null)
            foreach (var e in app.Root.Elements().Where(e => e.Name.LocalName is "Company" or "Manager" or "HyperlinkBase"))
                e.Value = "";
        var custom = pkg.Doc("docProps/custom.xml");
        if (custom?.Root != null)
            foreach (var e in custom.Root.Descendants().Where(e => !e.HasElements && e.Value.Trim().Length > 0))
                e.Value = df.Apply(e.Value);
    }

    private static void FakeExternalLinks(Package pkg, DocumentFaker df)
    {
        foreach (var name in pkg.Order.Where(n => n.EndsWith(".rels", StringComparison.Ordinal)).ToList())
        {
            var rels = pkg.Doc(name);
            if (rels?.Root == null) continue;
            foreach (var r in rels.Root.Elements())
            {
                if ((string?)r.Attribute("TargetMode") != "External") continue;
                var target = r.Attribute("Target");
                if (target == null) continue;
                string t = Uri.UnescapeDataString(target.Value);
                if (t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) target.Value = "mailto:" + df.Apply(t[7..]);
                else if (Regex.IsMatch(t, @"^(?:https?|ftp)://", RegexOptions.IgnoreCase)) target.Value = df.Apply(t);
                else if (Regex.IsMatch(t, @"^(?:file:|[A-Za-z]:\\|\\\\)", RegexOptions.IgnoreCase)) target.Value = "file:///fake/document"; // paths name people and servers
            }
        }
    }

    /// <summary>Tracked changes and comments carry the real author's name.</summary>
    private static void FakeAuthors(Package pkg)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        string Reviewer(string real)
        {
            if (!names.TryGetValue(real, out var n)) names[real] = n = "Reviewer " + (names.Count + 1);
            return n;
        }
        foreach (var name in pkg.Order.Where(n => n.EndsWith(".xml", StringComparison.Ordinal) && !pkg.Removed.Contains(n)).ToList())
        {
            if (!pkg.Raw.TryGetValue(name, out var raw)) continue;
            if (!pkg.Xml.ContainsKey(name))
            {
                // Only parse parts that can hold authors.
                var head = Encoding.UTF8.GetString(raw, 0, Math.Min(raw.Length, 200000));
                if (!Regex.IsMatch(head, @"\b(?:author|initials|displayName|userId|providerId)=")) continue;
            }
            var doc = pkg.Doc(name);
            if (doc?.Root == null) continue;
            foreach (var e in doc.Root.DescendantsAndSelf())
            {
                foreach (var a in e.Attributes().ToList())
                {
                    switch (a.Name.LocalName)
                    {
                        case "author": case "displayName": a.Value = Reviewer(a.Value); break;
                        case "initials": a.Value = "R" + (names.Count == 0 ? 1 : names.Count); break;
                        case "userId": a.Value = "reviewer" + (names.Count == 0 ? 1 : names.Count); break;
                        case "providerId": a.Value = "None"; break;
                    }
                }
                if (e.Name.LocalName == "author" && !e.HasElements && e.Name.NamespaceName.Contains("spreadsheetml") && e.Value.Length > 0) e.Value = Reviewer(e.Value);
                if (e.Name.LocalName == "cmAuthor" && e.Attribute("name") is { } nm) nm.Value = Reviewer(nm.Value);
            }
        }
    }

    // ─────────────────────────────── pictures and embedded files ───────────────────────────────

    private static readonly byte[] BlankPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==");
    private static readonly byte[] BlankGif = Convert.FromBase64String("R0lGODlhAQABAIAAAP///wAAACH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");
    private static readonly byte[] BlankJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wgALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxA=");

    private static void HandleMedia(Package pkg, DocumentFaker df, DocumentResult result, DocumentKind kind, int depth, List<string> originalTexts, List<string> fakeTexts)
    {
        int pictures = 0, blanked = 0, kept = 0;
        foreach (var name in pkg.Order.ToList())
        {
            if (pkg.Removed.Contains(name)) continue;
            string lower = name.ToLowerInvariant();
            if (!lower.Contains("/media/") && !lower.Contains("/embeddings/")) continue;
            string ext = Path.GetExtension(lower);

            if (lower.Contains("/embeddings/") && ext is ".docx" or ".xlsx" or ".pptx" or ".docm" or ".xlsm" or ".pptm")
            {
                // Charts and pasted tables keep their data in an embedded workbook: fake it too.
                try
                {
                    var inner = Load(pkg.Raw[name]);
                    var innerKind = Detect(pkg.Raw[name]);
                    if (innerKind != DocumentKind.Unknown)
                    {
                        var r = new DocumentResult { Kind = innerKind };
                        FakePackage(inner, innerKind, df, r, new List<string>(), new List<string>(), depth + 1);
                        pkg.Raw[name] = Save(inner);
                        result.Warnings.AddRange(r.Warnings.Select(w => "Embedded file: " + w));
                        continue;
                    }
                }
                catch (Exception e) when (e is InvalidDataException or XmlException) { }
            }
            if (lower.Contains("/embeddings/"))
            {
                kept++;
                if (df.DocumentOptions.RemoveImages || ext is ".bin" or ".xls" or ".doc" or ".ppt" or ".pdf")
                {
                    pkg.Raw[name] = Array.Empty<byte>();
                    blanked++;
                }
                continue;
            }
            pictures++;
            if (!df.DocumentOptions.RemoveImages) continue;
            byte[]? blank = ext switch { ".png" => BlankPng, ".gif" => BlankGif, ".jpg" or ".jpeg" or ".jpe" => BlankJpeg, _ => null };
            if (blank != null) { pkg.Raw[name] = blank; blanked++; }
        }
        if (depth > 0) return;
        if (pictures > 0 && !df.DocumentOptions.RemoveImages)
            result.Warnings.Add($"{pictures} picture(s) were left as they are. Turn on \"Remove pictures\" if they show personal details (signatures, scans, photos).");
        else if (pictures > 0 && blanked < pictures + kept)
            result.Warnings.Add($"{pictures + kept - blanked} picture(s) or embedded object(s) are in a format Fakeify cannot blank (EMF/WMF/OLE). Check them before sharing.");
        else if (blanked > 0)
            result.Notes.Add($"{blanked} picture(s) or embedded object(s) were blanked.");
    }

    /// <summary>The visible text of a finished file, to check that nothing replaced is left in it.</summary>
    private static List<string> ReadBackTexts(byte[] data, DocumentKind kind)
    {
        var pkg = Load(data);
        var list = new List<string>();
        foreach (var name in pkg.Order.Where(n => n.EndsWith(".xml", StringComparison.Ordinal) && !Regex.IsMatch(n, @"(?:^|/)(?:styles|theme\d*|fontTable|settings|numbering)\.xml$")))
        {
            var doc = pkg.Doc(name);
            if (doc?.Root == null) continue;
            var sb = new StringBuilder();
            foreach (var p in Paragraphs(doc.Root)) sb.Append(string.Concat(p.Select(s => s.Value))).Append('\n');
            foreach (var e in doc.Root.Descendants().Where(e => !e.HasElements && e.Name.LocalName is "v" or "t" or "creator" or "lastModifiedBy" or "title" or "lpwstr"))
                sb.Append(e.Value).Append('\n');
            foreach (var a in doc.Root.Descendants().SelectMany(e => e.Attributes()).Where(a => a.Name.LocalName is "v" or "author" or "Target" or "descr"))
                sb.Append(a.Value).Append('\n');
            list.Add(sb.ToString());
        }
        return list;
    }

    // ─────────────────────────────── spreadsheets ───────────────────────────────

    private sealed class SpreadsheetContext
    {
        private readonly Package _pkg;
        private readonly List<(string part, string name)> _sheets = new();
        private readonly HashSet<int> _dateStyles = new();
        private readonly Dictionary<int, string> _sharedHeader = new();
        private readonly Dictionary<int, int> _sharedDecimals = new();
        public string? SharedStringsPart { get; }
        public List<string> SharedOriginal = new(), SharedFake = new();
        private List<string> _sharedValues = new();

        public SpreadsheetContext(Package pkg)
        {
            _pkg = pkg;
            SharedStringsPart = pkg.Order.FirstOrDefault(n => Regex.IsMatch(n, @"^xl/sharedStrings\.xml$", RegexOptions.IgnoreCase));
            var wb = pkg.Doc("xl/workbook.xml");
            var rels = pkg.Doc("xl/_rels/workbook.xml.rels");
            if (wb?.Root != null && rels?.Root != null)
            {
                var targets = rels.Root.Elements().ToDictionary(r => (string?)r.Attribute("Id") ?? "", r => (string?)r.Attribute("Target") ?? "");
                foreach (var s in wb.Root.Descendants().Where(e => e.Name.LocalName == "sheet"))
                {
                    var rid = s.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value ?? "";
                    if (!targets.TryGetValue(rid, out var t)) continue;
                    string part = t.StartsWith('/') ? t.TrimStart('/') : "xl/" + t;
                    if (pkg.Raw.ContainsKey(part)) _sheets.Add((part, (string?)s.Attribute("name") ?? part));
                }
            }
            ReadDateStyles();
        }

        public bool IsSpecial(string part) => part == SharedStringsPart || _sheets.Any(s => s.part == part) || part.Equals("xl/workbook.xml", StringComparison.Ordinal);

        private void ReadDateStyles()
        {
            var styles = _pkg.Doc("xl/styles.xml");
            if (styles?.Root == null) return;
            var custom = styles.Root.Descendants().Where(e => e.Name.LocalName == "numFmt")
                .ToDictionary(e => (int?)e.Attribute("numFmtId") ?? -1, e => (string?)e.Attribute("formatCode") ?? "");
            var xfs = styles.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "cellXfs");
            if (xfs == null) return;
            int i = 0;
            foreach (var xf in xfs.Elements().Where(e => e.Name.LocalName == "xf"))
            {
                int id = (int?)xf.Attribute("numFmtId") ?? 0;
                bool date = id is >= 14 and <= 22 or >= 45 and <= 47 or >= 27 and <= 36 or >= 50 and <= 58
                    || custom.TryGetValue(id, out var code) && IsDateFormat(code);
                if (date) _dateStyles.Add(i);
                i++;
            }
        }

        private static bool IsDateFormat(string code)
        {
            var c = Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
            return Regex.IsMatch(c, "[dyYD]|m{1,4}(?![^;]*[hs])", RegexOptions.None) && !Regex.IsMatch(c, @"^[#0.,%\s]*$");
        }

        private IEnumerable<(XElement cell, string col, int row, XElement sheetRoot)> Cells()
        {
            foreach (var (part, _) in _sheets)
            {
                var doc = _pkg.Doc(part);
                if (doc?.Root == null) continue;
                foreach (var c in doc.Root.Descendants().Where(e => e.Name.LocalName == "c"))
                {
                    var r = (string?)c.Attribute("r") ?? "";
                    var m = Regex.Match(r, @"^([A-Z]+)(\d+)$");
                    yield return (c, m.Success ? m.Groups[1].Value : "", m.Success ? int.Parse(m.Groups[2].Value, Inv) : 0, doc.Root);
                }
            }
        }

        private List<string> SharedValues()
        {
            if (_sharedValues.Count > 0 || SharedStringsPart == null) return _sharedValues;
            var doc = _pkg.Doc(SharedStringsPart);
            if (doc?.Root == null) return _sharedValues;
            _sharedValues = doc.Root.Elements().Where(e => e.Name.LocalName == "si")
                .Select(si => string.Concat(si.Descendants().Where(t => t.Name.LocalName == "t" && t.Parent?.Name.LocalName != "rPh").Select(t => t.Value))).ToList();
            return _sharedValues;
        }

        private string CellText(XElement c)
        {
            string t = (string?)c.Attribute("t") ?? "";
            var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
            if (t == "s" && int.TryParse(v, out var idx)) { var sv = SharedValues(); return idx >= 0 && idx < sv.Count ? sv[idx] : ""; }
            if (t == "inlineStr") return string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            return v ?? "";
        }

        /// <summary>Column headers: per sheet, the first row with mostly text in it.</summary>
        private Dictionary<XElement, Dictionary<string, string>> Headers()
        {
            var result = new Dictionary<XElement, Dictionary<string, string>>();
            foreach (var group in Cells().GroupBy(c => c.sheetRoot))
            {
                var headers = new Dictionary<string, string>();
                foreach (var row in group.GroupBy(c => c.row).OrderBy(g => g.Key).Take(10))
                {
                    var cells = row.ToList();
                    int text = cells.Count(c => (string?)c.cell.Attribute("t") is "s" or "inlineStr" or "str" && Regex.IsMatch(CellText(c.cell), @"^[\p{L}][\p{L}\s/#().%&\-_]{0,40}$"));
                    if (cells.Count >= 2 && text * 2 >= cells.Count)
                    {
                        foreach (var c in cells) headers[c.col] = CellText(c.cell);
                        headers["#row"] = row.Key.ToString(Inv);
                        break;
                    }
                }
                result[group.Key] = headers;
            }
            return result;
        }

        private Dictionary<XElement, Dictionary<string, string>>? _headers;

        public void Learn(DocumentFaker df)
        {
            _headers = Headers();
            var sv = SharedValues();
            foreach (var (cell, col, row, root) in Cells())
            {
                var h = _headers.GetValueOrDefault(root);
                string? header = h != null && h.TryGetValue(col, out var hv) && h.GetValueOrDefault("#row") != row.ToString(Inv) ? hv : null;
                string t = (string?)cell.Attribute("t") ?? "";
                if (t == "s" && int.TryParse(cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value, out var idx) && idx < sv.Count)
                {
                    if (header != null) _sharedHeader.TryAdd(idx, header);
                    df.LearnLabeled(sv[idx], header);
                }
                else if (t is "inlineStr" or "str") df.LearnLabeled(CellText(cell), header);
            }
        }

        public (List<string> original, List<string> fake) FakeSharedStrings(DocumentFaker df)
        {
            var orig = new List<string>(); var fake = new List<string>();
            if (SharedStringsPart == null) return (orig, fake);
            var doc = _pkg.Doc(SharedStringsPart);
            if (doc?.Root == null) return (orig, fake);
            foreach (var si in doc.Root.Elements().Where(e => e.Name.LocalName == "si"))
            {
                var segs = si.Descendants().Where(t => t.Name.LocalName == "t" && t.Parent?.Name.LocalName != "rPh").Select(t => new Segment(t, t.Value)).ToList();
                string before = string.Concat(segs.Select(s => s.Value));
                FakeSegments(segs, df.Scan);
                // Phonetic guides (Japanese) repeat the text: drop them rather than leave the original reading.
                si.Elements().Where(e => e.Name.LocalName is "rPh" or "phoneticPr").Remove();
                orig.Add(before);
                fake.Add(string.Concat(segs.Select(s => s.Element!.Value)));
            }
            return (orig, fake);
        }

        public List<(string original, string fake)> FakeWorksheets(DocumentFaker df)
        {
            _headers ??= Headers();
            var output = new List<(string, string)>();
            var sv = SharedValues();
            foreach (var (part, sheetName) in _sheets)
            {
                var doc = _pkg.Doc(part);
                if (doc?.Root == null) continue;
                var h = _headers.GetValueOrDefault(doc.Root) ?? new Dictionary<string, string>();
                string headerRow = h.GetValueOrDefault("#row") ?? "";
                var origRows = new SortedDictionary<int, List<string>>();
                var fakeRows = new SortedDictionary<int, List<string>>();
                foreach (var c in doc.Root.Descendants().Where(e => e.Name.LocalName == "c").ToList())
                {
                    var r = (string?)c.Attribute("r") ?? "";
                    var m = Regex.Match(r, @"^([A-Z]+)(\d+)$");
                    string col = m.Success ? m.Groups[1].Value : "";
                    int row = m.Success ? int.Parse(m.Groups[2].Value, Inv) : 0;
                    string? header = h.TryGetValue(col, out var hv) && headerRow != row.ToString(Inv) ? hv : null;
                    string before = DisplayText(c, sv);
                    FakeCell(c, header, df);
                    string after = DisplayText(c, SharedFake.Count == sv.Count ? SharedFake : sv);
                    if (before.Length == 0 && after.Length == 0) continue;
                    if (!origRows.TryGetValue(row, out var ol)) origRows[row] = ol = new List<string>();
                    if (!fakeRows.TryGetValue(row, out var fl)) fakeRows[row] = fl = new List<string>();
                    ol.Add(before); fl.Add(after);
                }
                output.Add((sheetName + "\n" + string.Join("\n", origRows.Values.Select(v => string.Join("\t", v))),
                            sheetName + "\n" + string.Join("\n", fakeRows.Values.Select(v => string.Join("\t", v)))));
            }

            // Formulas lost their cached results (which showed real totals): ask Excel to recalculate on open.
            var wb = _pkg.Doc("xl/workbook.xml");
            if (wb?.Root != null)
            {
                var ns = wb.Root.Name.Namespace;
                var calc = wb.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "calcPr");
                if (calc == null)
                {
                    calc = new XElement(ns + "calcPr");
                    // calcPr comes after definedNames/sheets in the schema order.
                    var after = wb.Root.Elements().LastOrDefault(e => e.Name.LocalName is "sheets" or "functionGroups" or "externalReferences" or "definedNames");
                    if (after != null) after.AddAfterSelf(calc); else wb.Root.Add(calc);
                }
                calc.SetAttributeValue("fullCalcOnLoad", "1");
            }
            return output;
        }

        private string DisplayText(XElement c, List<string> shared)
        {
            string t = (string?)c.Attribute("t") ?? "";
            var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? "";
            var f = c.Elements().FirstOrDefault(e => e.Name.LocalName == "f")?.Value;
            if (f != null && v.Length == 0) return "=" + f;
            if (t == "s" && int.TryParse(v, out var idx)) return idx >= 0 && idx < shared.Count ? shared[idx] : "";
            if (t == "inlineStr") return string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            if (t == "b") return v == "1" ? "TRUE" : "FALSE";
            if (t is "" or "n" && _dateStyles.Contains((int?)c.Attribute("s") ?? 0) && double.TryParse(v, NumberStyles.Float, Inv, out var d) && d > 0 && d < 2958465)
            {
                var dt = DateTime.FromOADate(d);
                return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", Inv) : dt.ToString("yyyy-MM-dd HH:mm", Inv);
            }
            return v;
        }

        private void FakeCell(XElement c, string? header, DocumentFaker df)
        {
            string t = (string?)c.Attribute("t") ?? "";
            var vEl = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v");
            var fEl = c.Elements().FirstOrDefault(e => e.Name.LocalName == "f");
            if (fEl != null)
            {
                // Keep the formula (string literals in it are faked), drop the cached result.
                fEl.Value = Regex.Replace(fEl.Value, "\"[^\"]*\"", m => "\"" + df.Apply(m.Value.Trim('"')) + "\"");
                vEl?.Remove();
                if (t == "str" || t == "e") c.Attribute("t")?.Remove();
                return;
            }
            if (t == "s" || t == "b" || t == "e") return;  // shared strings are faked in sharedStrings.xml
            if (t == "inlineStr")
            {
                var segs = c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => new Segment(e, e.Value)).ToList();
                FakeSegments(segs, df.Scan);
                return;
            }
            if (t == "str") { if (vEl != null) vEl.Value = df.Apply(vEl.Value); return; }
            if (vEl == null || !double.TryParse(vEl.Value, NumberStyles.Float, Inv, out var d)) return;

            int style = (int?)c.Attribute("s") ?? 0;
            string k = ValueFaker.NormalizeKey(header);
            if (_dateStyles.Contains(style) && d > 0 && d < 2958465)
            {
                var date = DateTime.FromOADate(d);
                var shifted = df.ShiftDate(date);
                vEl.Value = shifted.ToOADate().ToString("R", Inv);
                return;
            }
            string raw = vEl.Value;
            int dec = raw.Contains('.') && !raw.Contains('E') && !raw.Contains('e') ? raw.Length - raw.IndexOf('.') - 1 : 0;
            bool idLike = Regex.IsMatch(k, @"(?:^|[a-z])(?:id|number|no|num|account|acct|phone|mobile|tel|zip|postcode|postal|code|ref|reference|sortcode|iban|card|ssn|nino|invoice)$") || k.Contains("account") || k.Contains("phone");
            bool small = Math.Abs(d) < 10 && dec == 0;
            bool qty = Regex.IsMatch(k, @"qty|quantity|count|units|age|year|month|day|hours|days|rate|percent|pct|%") ;
            if (idLike && dec == 0 && Math.Abs(d) < 1e15)
            {
                vEl.Value = df.FakeNumberValue(((long)d).ToString(Inv), header);
                return;
            }
            if (small && !df.Options.ReplaceSmallNumbers) return;
            if (qty && df.DocumentOptions.KeepTotals) return;
            double fake = df.FakeAmountValue(d, Math.Min(dec, 6));
            vEl.Value = fake.ToString("R", Inv);
        }
    }
}
