using System.Text;
using System.Text.RegularExpressions;
using Fakeify.Core;
using static Fakeify.Documents.Pdfium;

namespace Fakeify.Documents;

/// <summary>
/// Fakes the text of a PDF in place. Each piece of text that holds something personal is rewritten — the real
/// characters are removed from the page, not covered up — and the pages are copied into a brand-new PDF so
/// nothing of the original (metadata, bookmarks, attachments, form data, old revisions) comes along.
/// </summary>
internal static unsafe class PdfFaker
{
    private sealed class PageText
    {
        public string Text = "";
        public int[] CharAt = Array.Empty<int>();       // text position → PDFium char index
        public bool HasImages;
        public int InvisibleChars, VisibleChars;
    }

    private sealed class Parent
    {
        public IntPtr Form;                 // IntPtr.Zero = directly on the page
        public FS_MATRIX ToPage = Identity; // form space → page space
    }

    private static readonly FS_MATRIX Identity = new() { a = 1, d = 1 };
    private static readonly bool Tracing = Environment.GetEnvironmentVariable("FAKEIFY_TRACE") == "1";
    private static void Trace(string s) { if (Tracing) Console.Error.WriteLine("[pdf] " + s); }

    public static DocumentResult Fake(byte[] data, DocumentFaker df, string? password)
    {
        if (!IsAvailable(out var why)) throw new InvalidOperationException(why);
        lock (Lock)
        {
            var result = new DocumentResult { Kind = DocumentKind.Pdf, Extension = ".pdf" };
            using var src = Open(data, password);
            int pageCount = FPDF_GetPageCount(src.Handle);
            result.Pages = pageCount;

            // 1. Turn filled-in form fields and annotations into plain page content so their text gets faked too.
            for (int i = 0; i < pageCount; i++)
            {
                var page = FPDF_LoadPage(src.Handle, i);
                if (page == IntPtr.Zero) continue;
                if (FPDFPage_GetAnnotCount(page) > 0) FPDFPage_Flatten(page, FLAT_PRINT);
                FPDF_ClosePage(page);
            }

            // 1b. Text inside form XObjects (letterheads, stamps, flattened form fields) cannot be rewritten where it
            //     is, so those forms are unpacked onto the page first.
            for (int i = 0; i < pageCount; i++)
            {
                var page = FPDF_LoadPage(src.Handle, i);
                if (page == IntPtr.Zero) continue;
                var tp = FPDFText_LoadPage(page);
                int lost = HoistForms(src.Handle, page, tp);
                FPDFText_ClosePage(tp);
                if (lost >= 0) FPDFPage_GenerateContent(page);
                if (lost > 0) result.Notes.Add($"Page {i + 1}: {lost} shaded area(s) inside a form could not be kept.");
                FPDF_ClosePage(page);
            }

            // 2. Read every page first: what text is there and which characters each embedded font can draw.
            var pages = new PageText[pageCount];
            var fontChars = new Dictionary<string, HashSet<char>>();
            for (int i = 0; i < pageCount; i++)
            {
                var page = FPDF_LoadPage(src.Handle, i);
                var tp = FPDFText_LoadPage(page);
                pages[i] = ReadPage(page, tp, fontChars);
                df.Learn(pages[i].Text);
                FPDFText_ClosePage(tp);
                FPDF_ClosePage(page);
            }
            result.OriginalText = JoinPages(pages.Select(p => p.Text));

            // 3. Change the pages.
            var fallbacks = 0;
            for (int i = 0; i < pageCount; i++)
            {
                var page = FPDF_LoadPage(src.Handle, i);
                var tp = FPDFText_LoadPage(page);
                var info = pages[i];
                var reps = df.Scan(info.Text);
                bool scanned = info.HasImages && info.InvisibleChars > info.VisibleChars;
                bool noText = info.Text.Trim().Length == 0;

                var parents = new Dictionary<IntPtr, Parent>();
                WalkObjects(page, IntPtr.Zero, Identity, parents);

                Trace($"page {i + 1}: {reps.Count} replacements, scanned={scanned}, images={info.HasImages}");
                fallbacks += ApplyToPage(src.Handle, page, tp, info, reps, parents, fontChars, scanned);
                FPDFText_ClosePage(tp);

                // Pictures: always removed from pages that are only a picture (a scan) or whose text was an invisible
                // OCR layer, since the picture still shows the real values; elsewhere only when asked.
                int removedImages = 0;
                if (info.HasImages && (DocumentOptionsOf(df).RemoveImages || noText || scanned))
                {
                    parents.Clear(); // objects were replaced: walk the page again
                    WalkObjects(page, IntPtr.Zero, Identity, parents);
                    removedImages = RemoveImages(page, parents);
                }
                if (removedImages > 0)
                {
                    if (noText) result.Warnings.Add($"Page {i + 1} is a scanned image with no text, so it was removed (left blank). Fakeify can only change real text.");
                    else if (scanned) result.Warnings.Add($"Page {i + 1} was a scan with a hidden text layer: the scan was removed and the faked text is shown instead.");
                }
                else if (info.HasImages && !noText)
                    result.Warnings.Add($"Page {i + 1} has pictures (logos, signatures or scans) that were left as they are. Turn on \"Remove pictures\" if they show personal details.");
                if (noText && removedImages > 0) StampText(src.Handle, page, "This page was a scanned image and has been removed by Fakeify.", 12, 0.5f);

                // Links and any annotation that could not be flattened carry their own text (URLs, comments).
                for (int a = FPDFPage_GetAnnotCount(page) - 1; a >= 0; a--) FPDFPage_RemoveAnnot(page, a);

                Trace("  generate content");
                FPDFPage_GenerateContent(page);
                FPDF_ClosePage(page);
            }
            Trace("import pages");
            if (fallbacks > 0)
                result.Notes.Add($"{fallbacks} piece(s) of text use a standard font now, because the PDF's own font did not include the new characters.");

            // 4. Copy the pages into a fresh PDF and mark them as fake.
            using var dst = CreateNew();
            if (FPDF_ImportPages(dst.Handle, src.Handle, null, 0) == 0) throw new InvalidDataException("PDFium could not copy the pages.");
            if (DocumentOptionsOf(df).Watermark)
            {
                for (int i = 0; i < FPDF_GetPageCount(dst.Handle); i++)
                {
                    var page = FPDF_LoadPage(dst.Handle, i);
                    AddWatermark(dst.Handle, page);
                    FPDFPage_GenerateContent(page);
                    FPDF_ClosePage(page);
                }
            }
            result.Output = Save(dst.Handle);

            // 5. Read the result back: the preview shows what is really in the file, and nothing replaced may remain.
            using (var check = Open(result.Output, null))
            {
                var outTexts = new List<string>();
                for (int i = 0; i < FPDF_GetPageCount(check.Handle); i++)
                {
                    var page = FPDF_LoadPage(check.Handle, i);
                    var tp = FPDFText_LoadPage(page);
                    outTexts.Add(ReadPage(page, tp, null).Text);
                    FPDFText_ClosePage(tp);
                    FPDF_ClosePage(page);
                }
                result.FakeText = JoinPages(outTexts);
                DocumentFakeifier.CheckLeaks(result, df, outTexts);
            }
            return result;
        }
    }

    private static DocumentOptions DocumentOptionsOf(DocumentFaker df) => df.DocumentOptions;

    internal static string JoinPages(IEnumerable<string> pages)
    {
        var sb = new StringBuilder();
        int n = 0;
        foreach (var p in pages)
        {
            if (n++ > 0) sb.Append("\n\n");
            sb.Append("── Page ").Append(n).Append(" ──\n").Append(p.Replace("\r\n", "\n").TrimEnd());
        }
        return sb.ToString();
    }

    private static PageText ReadPage(IntPtr page, IntPtr tp, Dictionary<string, HashSet<char>>? fontChars)
    {
        var info = new PageText();
        int n = FPDFText_CountChars(tp);
        var sb = new StringBuilder(n);
        var map = new List<int>(n);
        for (int k = 0; k < n; k++)
        {
            uint u = FPDFText_GetUnicode(tp, k);
            string s = CharText(u);
            foreach (var c in s) { sb.Append(c); map.Add(k); }
            if (FPDFText_IsGenerated(tp, k) == 1) continue;
            var obj = FPDFText_GetTextObject(tp, k);
            if (obj == IntPtr.Zero) continue;
            if (FPDFTextObj_GetTextRenderMode(obj) == 3) info.InvisibleChars++; else info.VisibleChars++;
            if (fontChars != null)
            {
                string key = FontKey(FPDFTextObj_GetFont(obj));
                if (!fontChars.TryGetValue(key, out var set)) fontChars[key] = set = new HashSet<char>();
                foreach (var c in s) set.Add(c);
            }
        }
        info.Text = sb.ToString();
        info.CharAt = map.ToArray();
        info.HasImages = HasImages(page);
        return info;
    }

    /// <summary>PDFium reports a hyphen at the end of a line as U+0002; it is a plain hyphen in the text we scan.</summary>
    private static string CharText(uint u) => u switch
    {
        0 => "",
        2 => "-",
        > 0x10FFFF => "\uFFFD",
        > 0xFFFF => char.ConvertFromUtf32((int)u),
        >= 0xD800 and <= 0xDFFF => "\uFFFD",
        _ => ((char)u).ToString(),
    };

    private static string FontKey(IntPtr font) => font == IntPtr.Zero ? "" : FontName(font) is { Length: > 0 } n ? n + "|" + FPDFFont_GetIsEmbedded(font) : "#" + font;

    private static bool HasImages(IntPtr page)
    {
        bool found = false;
        void Walk(IntPtr holder, bool isForm)
        {
            int count = isForm ? FPDFFormObj_CountObjects(holder) : FPDFPage_CountObjects(page);
            for (int i = 0; i < count && !found; i++)
            {
                var o = isForm ? FPDFFormObj_GetObject(holder, (uint)i) : FPDFPage_GetObject(page, i);
                int t = FPDFPageObj_GetType(o);
                if (t == FPDF_PAGEOBJ_IMAGE) found = true;
                else if (t == FPDF_PAGEOBJ_FORM) Walk(o, true);
            }
        }
        Walk(page, false);
        return found;
    }

    private static void WalkObjects(IntPtr page, IntPtr form, FS_MATRIX toPage, Dictionary<IntPtr, Parent> parents)
    {
        int count = form == IntPtr.Zero ? FPDFPage_CountObjects(page) : FPDFFormObj_CountObjects(form);
        for (int i = 0; i < count; i++)
        {
            var o = form == IntPtr.Zero ? FPDFPage_GetObject(page, i) : FPDFFormObj_GetObject(form, (uint)i);
            if (o == IntPtr.Zero) continue;
            parents[o] = new Parent { Form = form, ToPage = toPage };
            if (FPDFPageObj_GetType(o) == FPDF_PAGEOBJ_FORM && FPDFPageObj_GetMatrix(o, out var fm) != 0)
                WalkObjects(page, o, Multiply(fm, toPage), parents);
        }
    }

    /// <summary>
    /// Move the contents of every top-level form XObject that contains text onto the page itself, in the same place
    /// and stacking order. Returns -1 when the page has no such form, otherwise how many objects could not be copied.
    /// </summary>
    private static int HoistForms(IntPtr doc, IntPtr page, IntPtr tp)
    {
        int lost = -1;
        for (int i = 0; i < FPDFPage_CountObjects(page); i++)
        {
            var form = FPDFPage_GetObject(page, i);
            if (FPDFPageObj_GetType(form) != FPDF_PAGEOBJ_FORM || !FormHasText(form)) continue;
            lost = Math.Max(lost, 0);
            FPDFPageObj_GetMatrix(form, out var fm);
            var copies = new List<IntPtr>();
            lost += CopyFormContents(doc, form, fm, tp, copies);
            if (FPDFPage_RemoveObject(page, form) == 0) { foreach (var c in copies) FPDFPageObj_Destroy(c); continue; }
            FPDFPageObj_Destroy(form);
            for (int k = 0; k < copies.Count; k++) FPDFPage_InsertObjectAtIndex(page, copies[k], (nuint)(i + k));
            i += copies.Count - 1;
        }
        return lost;
    }

    private static bool FormHasText(IntPtr form)
    {
        int n = FPDFFormObj_CountObjects(form);
        for (int i = 0; i < n; i++)
        {
            var o = FPDFFormObj_GetObject(form, (uint)i);
            int t = FPDFPageObj_GetType(o);
            if (t == FPDF_PAGEOBJ_TEXT || t == FPDF_PAGEOBJ_FORM && FormHasText(o)) return true;
        }
        return false;
    }

    private static int CopyFormContents(IntPtr doc, IntPtr form, FS_MATRIX toPage, IntPtr tp, List<IntPtr> copies)
    {
        int lost = 0;
        int n = FPDFFormObj_CountObjects(form);
        for (int i = 0; i < n; i++)
        {
            var o = FPDFFormObj_GetObject(form, (uint)i);
            FPDFPageObj_GetMatrix(o, out var m);
            var mm = Multiply(m, toPage);
            IntPtr copy = IntPtr.Zero;
            switch (FPDFPageObj_GetType(o))
            {
                case FPDF_PAGEOBJ_FORM:
                    lost += CopyFormContents(doc, o, mm, tp, copies);
                    continue;
                case FPDF_PAGEOBJ_TEXT:
                {
                    var font = FPDFTextObj_GetFont(o);
                    FPDFTextObj_GetFontSize(o, out var size);
                    var text = TextOfObject(o, tp);
                    copy = font != IntPtr.Zero ? FPDFPageObj_CreateTextObj(doc, font, size) : IntPtr.Zero;
                    if (copy == IntPtr.Zero || FPDFText_SetText(copy, text) == 0)
                    {
                        if (copy != IntPtr.Zero) FPDFPageObj_Destroy(copy);
                        copy = FPDFPageObj_NewTextObj(doc, StandardFontFor(font), size);
                        FPDFText_SetText(copy, text);
                    }
                    FPDFTextObj_SetTextRenderMode(copy, FPDFTextObj_GetTextRenderMode(o));
                    break;
                }
                case FPDF_PAGEOBJ_PATH:
                    copy = CopyPath(o);
                    break;
                case FPDF_PAGEOBJ_IMAGE:
                {
                    var bmp = FPDFImageObj_GetBitmap(o);
                    if (bmp == IntPtr.Zero) { lost++; continue; }
                    copy = FPDFPageObj_NewImageObj(doc);
                    FPDFImageObj_SetBitmap(null, 0, copy, bmp);
                    FPDFBitmap_Destroy(bmp);
                    break;
                }
                default:
                    lost++;
                    continue;
            }
            if (copy == IntPtr.Zero) { lost++; continue; }
            FPDFPageObj_SetMatrix(copy, mm);
            if (FPDFPageObj_GetFillColor(o, out var r, out var g, out var b, out var a) != 0) FPDFPageObj_SetFillColor(copy, r, g, b, a);
            if (FPDFPageObj_GetStrokeColor(o, out r, out g, out b, out a) != 0) FPDFPageObj_SetStrokeColor(copy, r, g, b, a);
            copies.Add(copy);
        }
        return lost;
    }

    private static IntPtr CopyPath(IntPtr o)
    {
        int n = FPDFPath_CountSegments(o);
        if (n <= 0) return IntPtr.Zero;
        IntPtr path = IntPtr.Zero;
        var bez = new List<(float x, float y)>();
        for (int i = 0; i < n; i++)
        {
            var seg = FPDFPath_GetPathSegment(o, i);
            FPDFPathSegment_GetPoint(seg, out var x, out var y);
            int type = FPDFPathSegment_GetType(seg);
            if (path == IntPtr.Zero) { path = FPDFPageObj_CreateNewPath(x, y); if (type == 2) goto close; }
            if (type == 2) FPDFPath_MoveTo(path, x, y);
            else if (type == 0) FPDFPath_LineTo(path, x, y);
            else if (type == 1)
            {
                bez.Add((x, y));
                if (bez.Count == 3) { FPDFPath_BezierTo(path, bez[0].x, bez[0].y, bez[1].x, bez[1].y, bez[2].x, bez[2].y); bez.Clear(); }
            }
            close:
            if (FPDFPathSegment_GetClose(seg) != 0) FPDFPath_Close(path);
        }
        if (FPDFPath_GetDrawMode(o, out var fill, out var stroke) != 0) FPDFPath_SetDrawMode(path, fill, stroke);
        if (FPDFPageObj_GetStrokeWidth(o, out var w) != 0) FPDFPageObj_SetStrokeWidth(path, w);
        FPDFPageObj_SetLineJoin(path, FPDFPageObj_GetLineJoin(o));
        FPDFPageObj_SetLineCap(path, FPDFPageObj_GetLineCap(o));
        return path;
    }

    private static FS_MATRIX Multiply(FS_MATRIX m, FS_MATRIX n) => new()
    {
        a = m.a * n.a + m.b * n.c, b = m.a * n.b + m.b * n.d,
        c = m.c * n.a + m.d * n.c, d = m.c * n.b + m.d * n.d,
        e = m.e * n.a + m.f * n.c + n.e, f = m.e * n.b + m.f * n.d + n.f,
    };

    /// <summary>Rewrite the text objects touched by <paramref name="reps"/>. Returns how many needed a standard font.</summary>
    private static int ApplyToPage(IntPtr doc, IntPtr page, IntPtr tp, PageText info, IReadOnlyList<TextReplacement> reps,
        Dictionary<IntPtr, Parent> parents, Dictionary<string, HashSet<char>> fontChars, bool scanned)
    {
        int n = FPDFText_CountChars(tp);
        var objOf = new IntPtr[n];
        var chars = new string[n];
        var objChars = new Dictionary<IntPtr, List<int>>();
        var order = new List<IntPtr>();
        for (int k = 0; k < n; k++)
        {
            uint u = FPDFText_GetUnicode(tp, k);
            chars[k] = CharText(u);
            if (FPDFText_IsGenerated(tp, k) == 1) continue;
            var o = FPDFText_GetTextObject(tp, k);
            if (o == IntPtr.Zero) continue;
            objOf[k] = o;
            if (!objChars.TryGetValue(o, out var list)) { objChars[o] = list = new List<int>(); order.Add(o); }
            list.Add(k);
        }

        var drop = new bool[n];
        var insert = new string?[n];
        foreach (var r in reps)
        {
            var idx = new SortedSet<int>();
            for (int p = r.Start; p < r.Start + r.Length && p < info.CharAt.Length; p++)
            {
                int k = info.CharAt[p];
                if (objOf[k] != IntPtr.Zero) idx.Add(k);
            }
            if (idx.Count == 0) continue;
            insert[idx.Min] = (insert[idx.Min] ?? "") + r.Replacement;
            foreach (var k in idx) drop[k] = true;
        }

        // Which numbers sit in right-aligned columns: other numbers share their right edge rather than their left edge.
        var edges = new List<(IntPtr obj, float left, float right)>();
        foreach (var o in order)
        {
            string t = string.Concat(objChars[o].Select(k => chars[k]));
            if (t.Trim().Length > 0 && RxNumeric.IsMatch(t) && FPDFPageObj_GetBounds(o, out var l, out _, out var r, out _) != 0) edges.Add((o, l, r));
        }
        bool RightAligned(IntPtr o)
        {
            var me = edges.FirstOrDefault(e => e.obj == o);
            if (me.obj == IntPtr.Zero) return false;
            int sameLeft = edges.Count(e => e.obj != o && Math.Abs(e.left - me.left) < 0.8f);
            int sameRight = edges.Count(e => e.obj != o && Math.Abs(e.right - me.right) < 0.8f);
            return sameRight > sameLeft;
        }

        // Page positions of top-level objects, so a replacement goes where the original was (keeps reading order).
        var index = new Dictionary<IntPtr, int>();
        for (int i = 0, count = FPDFPage_CountObjects(page); i < count; i++) index[FPDFPage_GetObject(page, i)] = i;

        int fallbacks = 0;
        foreach (var o in order)
        {
            var ks = objChars[o];
            bool touched = scanned || ks.Any(k => drop[k] || insert[k] != null);
            if (!touched) continue;
            var sb = new StringBuilder();
            foreach (var k in ks)
            {
                if (insert[k] != null) sb.Append(insert[k]);
                if (!drop[k]) sb.Append(chars[k]);
            }
            string newText = sb.ToString();
            string oldText = string.Concat(ks.Select(k => chars[k]));
            if (newText == oldText && !scanned) continue;
            // Numbers are usually right-aligned in tables: keep the right edge, but only when this object held the whole number.
            bool whole = ks.All(k => drop[k]) && ks.Count > 1 && RightAligned(o);
            Trace($"  object '{oldText}' -> '{newText}' parent={(parents.TryGetValue(o, out var pp) && pp.Form != IntPtr.Zero ? "form" : "page")}");
            if (ReplaceText(doc, page, o, oldText, newText, parents, fontChars, forceStandard: scanned, keepRightEdge: whole, index.TryGetValue(o, out var at) ? at : -1)) fallbacks++;
        }
        return fallbacks;
    }

    private static readonly Regex RxNumeric = new(@"^[\s\d.,'’()\-+−£$€¥₹%]+$", RegexOptions.Compiled);

    /// <summary>Put <paramref name="text"/> in place of a text object's text. Returns true when a standard font had to be used.</summary>
    private static bool ReplaceText(IntPtr doc, IntPtr page, IntPtr obj, string oldText, string text,
        Dictionary<IntPtr, Parent> parents, Dictionary<string, HashSet<char>> fontChars, bool forceStandard, bool keepRightEdge, int pageIndex)
    {
        parents.TryGetValue(obj, out var parent);
        parent ??= new Parent();
        FPDFPageObj_GetBounds(obj, out var ol, out _, out var or, out _);
        bool alignRight = keepRightEdge && RxNumeric.IsMatch(oldText) && RxNumeric.IsMatch(text) && oldText.Trim().Length > 0;

        if (text.Trim().Length == 0)
        {
            Remove(page, obj, parent);
            return false;
        }

        var font = FPDFTextObj_GetFont(obj);
        bool canReuse = !forceStandard && font != IntPtr.Zero && fontChars.TryGetValue(FontKey(font), out var set) && text.All(c => set.Contains(c) || c == ' ' && set.Contains('\u00A0'));
        if (canReuse && FPDFText_SetText(obj, text) != 0)
        {
            if (alignRight && FPDFPageObj_GetBounds(obj, out _, out _, out var nr, out _) != 0 && Math.Abs(or - nr) > 0.01)
                FPDFPageObj_Transform(obj, 1, 0, 0, 1, or - nr, 0);
            return false;
        }

        // A new text object in the nearest standard font, at the same place, size, colour and style.
        FPDFTextObj_GetFontSize(obj, out var size);
        if (size <= 0) size = 10;
        var std = FPDFPageObj_NewTextObj(doc, StandardFontFor(font), size);
        if (std == IntPtr.Zero) { Remove(page, obj, parent); return true; }
        FPDFText_SetText(std, text);
        FPDFPageObj_GetMatrix(obj, out var m);
        FPDFPageObj_SetMatrix(std, Multiply(m, parent.ToPage));
        int mode = FPDFTextObj_GetTextRenderMode(obj);
        if (mode == 3 || forceStandard) mode = 0; // OCR layers become visible once the scan behind them is gone
        uint r = 0, g = 0, b = 0, a = 255;
        if (mode != 0 || FPDFPageObj_GetFillColor(obj, out r, out g, out b, out a) == 0) { r = g = b = 0; a = 255; }
        if (forceStandard) { r = g = b = 0; a = 255; }
        FPDFPageObj_SetFillColor(std, r, g, b, Math.Max(a, 1));
        if (FPDFPageObj_GetStrokeColor(obj, out var sr, out var sg, out var sb, out var sa) != 0) FPDFPageObj_SetStrokeColor(std, sr, sg, sb, sa);
        FPDFTextObj_SetTextRenderMode(std, mode is >= 0 and <= 2 ? mode : 0);
        // Insert in front of the original (which is removed below), so every other object keeps its index.
        if (pageIndex >= 0 && parent.Form == IntPtr.Zero) FPDFPage_InsertObjectAtIndex(page, std, (nuint)pageIndex);
        else FPDFPage_InsertObject(page, std);
        if (FPDFPageObj_GetBounds(std, out var nl, out _, out var nr2, out _) != 0)
        {
            double dx = alignRight ? or - nr2 : ol - nl;
            // Only nudge when the bounds of the original were sensible (same line, small move).
            if (Math.Abs(dx) > 0.01 && Math.Abs(dx) < (alignRight ? 200 : 4)) FPDFPageObj_Transform(std, 1, 0, 0, 1, dx, 0);
        }
        Remove(page, obj, parent);
        return true;
    }

    private static void Remove(IntPtr page, IntPtr obj, Parent parent)
    {
        bool ok = parent.Form == IntPtr.Zero ? FPDFPage_RemoveObject(page, obj) != 0 : FPDFFormObj_RemoveObject(parent.Form, obj) != 0;
        if (ok) FPDFPageObj_Destroy(obj);
        else FPDFText_SetText(obj, ""); // last resort: empty it where it is
    }

    private static string StandardFontFor(IntPtr font)
    {
        string name = FontName(font).ToLowerInvariant();
        int weight = font == IntPtr.Zero ? 400 : FPDFFont_GetWeight(font);
        int angle = 0;
        if (font != IntPtr.Zero) FPDFFont_GetItalicAngle(font, out angle);
        int flags = font == IntPtr.Zero ? 0 : FPDFFont_GetFlags(font);
        bool bold = weight >= 600 || name.Contains("bold") || name.Contains("black") || name.Contains("heavy") || name.Contains("semibold");
        bool italic = angle != 0 || name.Contains("italic") || name.Contains("oblique") || (flags & 0x40) != 0;
        bool mono = name.Contains("courier") || name.Contains("mono") || name.Contains("consol") || (flags & 0x1) != 0;
        bool serif = !mono && (name.Contains("times") || name.Contains("serif") && !name.Contains("sans") || name.Contains("georgia") || name.Contains("garamond")
            || name.Contains("cambria") || name.Contains("roman") || name.Contains("minion") || (flags & 0x2) != 0 && !name.Contains("sans") && !name.Contains("arial") && !name.Contains("helvet"));
        if (mono) return bold ? (italic ? "Courier-BoldOblique" : "Courier-Bold") : italic ? "Courier-Oblique" : "Courier";
        if (serif) return bold ? (italic ? "Times-BoldItalic" : "Times-Bold") : italic ? "Times-Italic" : "Times-Roman";
        return bold ? (italic ? "Helvetica-BoldOblique" : "Helvetica-Bold") : italic ? "Helvetica-Oblique" : "Helvetica";
    }

    private static int RemoveImages(IntPtr page, Dictionary<IntPtr, Parent> parents)
    {
        var images = parents.Keys.Where(o => FPDFPageObj_GetType(o) == FPDF_PAGEOBJ_IMAGE).ToList();
        foreach (var img in images) Remove(page, img, parents[img]);
        return images.Count;
    }

    private static void GetBox(IntPtr page, out float l, out float b, out float r, out float t)
    {
        if (FPDFPage_GetCropBox(page, out l, out b, out r, out t) != 0 && r > l && t > b) return;
        if (FPDFPage_GetMediaBox(page, out l, out b, out r, out t) != 0 && r > l && t > b) return;
        l = 0; b = 0; r = FPDF_GetPageWidthF(page); t = FPDF_GetPageHeightF(page);
    }

    private static void StampText(IntPtr doc, IntPtr page, string text, float size, float grey)
    {
        GetBox(page, out var l, out var b, out var r, out var t);
        var o = FPDFPageObj_NewTextObj(doc, "Helvetica", size);
        FPDFText_SetText(o, text);
        uint v = (uint)(grey * 255);
        FPDFPageObj_SetFillColor(o, v, v, v, 255);
        FPDFPageObj_Transform(o, 1, 0, 0, 1, l + 48, (b + t) / 2);
        FPDFPage_InsertObject(page, o);
    }

    /// <summary>A large diagonal "FAKE DATA" across the page and a one-line note at the bottom.</summary>
    private static void AddWatermark(IntPtr doc, IntPtr page)
    {
        GetBox(page, out var l, out var b, out var r, out var t);
        float w = r - l, h = t - b;
        int rot = FPDFPage_GetRotation(page);

        var mark = FPDFPageObj_NewTextObj(doc, "Helvetica-Bold", Math.Min(w, h) / 6.5f);
        FPDFText_SetText(mark, "FAKE DATA");
        FPDFPageObj_SetFillColor(mark, 214, 40, 40, 38);
        FPDFPageObj_GetBounds(mark, out var ml, out var mb, out var mr, out var mt);
        double angle = Math.Atan2(h, w) + rot * Math.PI / 180 * -1;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        FPDFPageObj_Transform(mark, 1, 0, 0, 1, -(ml + mr) / 2, -(mb + mt) / 2);
        FPDFPageObj_Transform(mark, cos, sin, -sin, cos, l + w / 2, b + h / 2);
        FPDFPage_InsertObject(page, mark);

        var note = FPDFPageObj_NewTextObj(doc, "Helvetica-Bold", 6.5f);
        FPDFText_SetText(note, "FAKE DATA \u2014 made with Fakeify. Names, numbers, accounts and addresses in this document are not real.");
        FPDFPageObj_SetFillColor(note, 190, 30, 30, 255);
        if (rot == 0) FPDFPageObj_Transform(note, 1, 0, 0, 1, l + 14, b + 5);
        else
        {
            double a = -rot * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            var (x, y) = rot switch { 90 => (l + 5, b + 14), 180 => (r - 14, t - 5), _ => (r - 5, t - 14) };
            FPDFPageObj_Transform(note, c, s, -s, c, x, y);
        }
        FPDFPage_InsertObject(page, note);
    }
}
