using System.Text;
using System.Text.RegularExpressions;
using Fakeify.Core;

namespace Fakeify.Documents;

public enum DocumentKind { Unknown, Pdf, Word, Excel, PowerPoint }

/// <summary>The fake copy of a document and what was done to make it.</summary>
public sealed class DocumentResult
{
    public DocumentKind Kind { get; set; }
    public byte[] Output { get; set; } = Array.Empty<byte>();
    /// <summary>".pdf", ".docx", ".xlsx" or ".pptx".</summary>
    public string Extension { get; set; } = "";
    public int Pages { get; set; }
    /// <summary>The readable text of the original, for previews (pages separated by a "── Page n ──" line).</summary>
    public string OriginalText { get; set; } = "";
    /// <summary>The readable text of the fake copy, read back from the finished file.</summary>
    public string FakeText { get; set; } = "";
    public Dictionary<string, int> Counts { get; set; } = new();
    public int Replaced => Counts.Values.Sum();
    /// <summary>Things the user must know: pictures left in place, values that could not be changed.</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>Things worth knowing that need no action.</summary>
    public List<string> Notes { get; } = new();

    /// <summary>"12 names, 3 IBANs, 40 amounts …" in a sentence.</summary>
    public string Summary()
    {
        if (Counts.Count == 0) return "Nothing to replace was found.";
        var parts = Counts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {Plural(Label(kv.Key), kv.Value)}");
        return "Replaced " + string.Join(", ", parts) + ".";
    }

    private static string Label(string kind) => kind switch
    {
        "iban" => "IBAN", "bic" => "BIC/SWIFT code", "card" => "card number", "amount" => "amount", "number" => "number", "date" => "date",
        "name" => "name", "company" => "company name", "address" => "street or town", "postcode" => "postcode", "email" => "email address",
        "url" => "web address", "reference" => "reference", "merchant" => "payee word", "cell" => "cell", _ => kind,
    };

    private static string Plural(string label, int n) => n == 1 ? label : label switch
    {
        "IBAN" => "IBANs", "BIC/SWIFT code" => "BIC/SWIFT codes", "street or town" => "streets or towns", "address" => "addresses",
        "email address" => "email addresses", "web address" => "web addresses", _ => label + "s",
    };
}

/// <summary>Makes a fake copy of a PDF, Word, Excel or PowerPoint file.</summary>
public static class DocumentFakeifier
{
    public static readonly string[] Extensions = { ".pdf", ".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm" };

    /// <summary>The file-open filter for these documents.</summary>
    public const string FileFilter = "Documents (*.pdf;*.docx;*.xlsx;*.pptx)|*.pdf;*.docx;*.docm;*.xlsx;*.xlsm;*.pptx;*.pptm|PDF (*.pdf)|*.pdf|Word (*.docx)|*.docx;*.docm|Excel (*.xlsx)|*.xlsx;*.xlsm|PowerPoint (*.pptx)|*.pptx;*.pptm";

    /// <summary>What kind of document the bytes are, from their content (the name is only a tie-breaker).</summary>
    public static DocumentKind Detect(byte[] data, string? fileName = null)
    {
        if (data.Length >= 5 && Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 1024)).Contains("%PDF-")) return DocumentKind.Pdf;
        if (data.Length > 4 && data[0] == 'P' && data[1] == 'K')
        {
            var kind = OoxmlFaker.Detect(data);
            if (kind != DocumentKind.Unknown) return kind;
        }
        return DocumentKind.Unknown;
    }

    /// <summary>True for the kinds of file this class handles (by name; use <see cref="Detect"/> for content).</summary>
    public static bool IsDocumentFileName(string? fileName) =>
        fileName != null && Extensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    public static bool PdfSupported(out string? error) => Pdfium.IsAvailable(out error);

    /// <summary>Make the fake copy.</summary>
    public static DocumentResult Fakeify(byte[] data, string? fileName = null, FakeOptions? options = null, DocumentOptions? documentOptions = null, string? password = null)
    {
        var df = new DocumentFaker(options ?? new FakeOptions(), documentOptions ?? new DocumentOptions());
        var kind = Detect(data, fileName);
        var result = kind switch
        {
            DocumentKind.Pdf => PdfFaker.Fake(data, df, password),
            DocumentKind.Word or DocumentKind.Excel or DocumentKind.PowerPoint => OoxmlFaker.Fake(data, kind, df),
            _ => throw new NotSupportedException(
                (fileName != null ? Path.GetFileName(fileName) + " is not" : "This is not") +
                " a PDF, Word (.docx), Excel (.xlsx) or PowerPoint (.pptx) file. Older .doc/.xls files: save them in the new format first. Text files (CSV, JSON …) can be pasted into Fakeify instead."),
        };
        foreach (var kv in df.Counts) result.Counts[kv.Key] = kv.Value;
        if (result.Replaced > 0) result.Notes.Insert(0, $"Dates moved by {Math.Abs(df.DateOffsetDays)} days{(df.DocumentOptions.KeepTotals ? "; amounts scaled so totals still add up" : "")}.");
        return result;
    }

    /// <summary>The usual name for the copy: "statement.pdf" → "statement (fake).pdf".</summary>
    public static string FakeFileName(string original, string? extension = null)
    {
        var dir = Path.GetDirectoryName(original);
        var name = Path.GetFileNameWithoutExtension(original);
        var ext = extension ?? Path.GetExtension(original);
        var file = name + " (fake)" + ext;
        return string.IsNullOrEmpty(dir) ? file : Path.Combine(dir, file);
    }

    /// <summary>Warn about any replaced value that can still be read in the finished file.</summary>
    internal static void CheckLeaks(DocumentResult result, DocumentFaker df, IList<string> outputTexts)
    {
        var flat = outputTexts.Select(t => Regex.Replace(t, @"\s+", " ")).ToList();
        var squashed = outputTexts.Select(t => Regex.Replace(t, @"\s+", "")).ToList();
        var leaks = new List<(string value, int page)>();
        foreach (var raw in df.LeakCheckValues)
        {
            var v = Regex.Replace(raw.Trim(), @"\s+", " ");
            if (v.Length < 4) continue;
            bool spaced = Regex.IsMatch(v, @"^[A-Z]{2}\d{2}[A-Z0-9 ]+$") || Regex.IsMatch(v, @"^[\d ]+$");
            for (int p = 0; p < flat.Count; p++)
            {
                bool hit = ContainsWord(flat[p], v) || spaced && squashed[p].Contains(v.Replace(" ", ""), StringComparison.Ordinal);
                if (hit) { leaks.Add((v, p + 1)); break; }
            }
        }
        if (leaks.Count == 0) return;
        string where = result.Kind == DocumentKind.Pdf ? " on page " : " in part ";
        var shown = leaks.Take(5).Select(l => $"\"{Mask(l.value)}\"{where}{l.page}");
        result.Warnings.Insert(0, $"{leaks.Count} original value(s) could still be read in the fake copy, for example {string.Join(", ", shown)}. Check the file before sharing it.");
    }

    private static bool ContainsWord(string text, string value)
    {
        int i = 0;
        while ((i = text.IndexOf(value, i, StringComparison.Ordinal)) >= 0)
        {
            bool startOk = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
            int e = i + value.Length;
            bool endOk = e >= text.Length || !char.IsLetterOrDigit(text[e]);
            if (startOk && endOk) return true;
            i++;
        }
        return false;
    }

    private static string Mask(string v) => v.Length <= 4 ? v[..1] + new string('•', v.Length - 1) : v[..3] + new string('•', Math.Min(8, v.Length - 3));
}
