using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fakeify.Core;

/// <summary>One change Fakeify makes to the text of a document: <see cref="Length"/> characters at <see cref="Start"/> become <see cref="Replacement"/>.</summary>
public sealed record TextReplacement(int Start, int Length, string Original, string Replacement, string Kind);

/// <summary>
/// Finds and fakes personal and financial details in the free text of documents (statements, invoices, letters):
/// names, companies, street addresses, towns and postcodes, IBANs and BICs, card and account numbers, amounts,
/// dates, emails and web addresses. Unlike the structured formats there are no keys to go by, so it works from
/// the shape of the text and from what it has learned about the document.
/// <para>
/// Call <see cref="Learn"/> with all the text of a document first (every page, every cell) so a name found on
/// page 2 is also replaced on page 1, then <see cref="Scan"/> each piece of text. Values stay consistent across
/// the whole document: the same account number, name or amount always gets the same fake, and every date moves
/// by the same number of days so periods and the order of transactions still make sense.
/// </para>
/// </summary>
/// <summary>Settings for faking whole documents (PDF, Word, Excel) on top of the usual <see cref="FakeOptions"/>.</summary>
public sealed class DocumentOptions
{
    /// <summary>
    /// Multiply every money amount by the same hidden factor instead of replacing digits at random, so totals,
    /// running balances and subtotals still add up (to within a cent). Quantities of one digit stay as they are.
    /// </summary>
    public bool KeepTotals { get; set; } = true;

    /// <summary>Stamp every page with a "FAKE DATA" watermark and footer (PDF) or a header line (Word).</summary>
    public bool Watermark { get; set; } = true;

    /// <summary>Remove every picture (logos, signatures, scans). Pictures on pages with no text are always removed.</summary>
    public bool RemoveImages { get; set; }
}

public sealed class DocumentFaker
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly ValueFaker _f;
    private readonly Random _rng;
    private readonly bool _consistent;
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NameRole> _nameTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PhraseKind> _phrases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _bics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _replaced = new(StringComparer.Ordinal);
    private readonly HashSet<string> _produced = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _years = new();
    private int _dayFirstVotes, _monthFirstVotes;
    private bool _ukStyle, _euroStyle;
    private Regex? _phraseRegex;
    private bool _phrasesDirty = true;

    public DocumentFaker(FakeOptions? options = null, DocumentOptions? documentOptions = null)
    {
        Options = options ?? new FakeOptions();
        DocumentOptions = documentOptions ?? new DocumentOptions();
        _f = new ValueFaker(Options);
        _rng = _f.Rng;
        _consistent = Options.ConsistentValues;
        int days = Options.DatesAnywhere ? _rng.Next(400, 6000) : _rng.Next(35, 700);
        DateOffsetDays = _rng.Next(2) == 0 ? -days : days;
        double factor = _rng.Next(2) == 0 ? 0.55 + _rng.NextDouble() * 0.33 : 1.15 + _rng.NextDouble() * 0.6;
        AmountFactor = Math.Round((decimal)factor, 4);
    }

    public FakeOptions Options { get; }

    public DocumentOptions DocumentOptions { get; }

    /// <summary>With <see cref="DocumentOptions.KeepTotals"/>, every amount is multiplied by this.</summary>
    public decimal AmountFactor { get; }

    /// <summary>Every date in the document moves by this many days.</summary>
    public int DateOffsetDays { get; }

    /// <summary>How many values of each kind were replaced ("name", "iban", "amount" …).</summary>
    public IReadOnlyDictionary<string, int> Counts => _counts;

    public int TotalReplaced => _counts.Values.Sum();

    /// <summary>
    /// Original values that must not appear anywhere in the finished document. Used to check the output after
    /// writing it, so a value that could not be changed (text inside an image, an odd font) is reported.
    /// </summary>
    public IEnumerable<string> LeakCheckValues => _replaced.Where(v => !_produced.Contains(v) && !_produced.Any(p => p.Contains(v, StringComparison.Ordinal)));

    private enum NameRole { First, Last }
    private enum PhraseKind { Company, Street, Town, Name }

    // ─────────────────────────────── learning ───────────────────────────────

    /// <summary>Learn the names, companies and places mentioned in a piece of the document.</summary>
    public void Learn(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (Regex.IsMatch(text, "£") || RxUkPostcode.IsMatch(text)) _ukStyle = true;
        if (text.Contains('€')) _euroStyle = true;

        foreach (Match m in RxNumericDate.Matches(text))
        {
            if (m.Groups["a"].Value.Length == 4) continue;
            int a = int.Parse(m.Groups["a"].Value, Inv), b = int.Parse(m.Groups["b"].Value, Inv);
            if (a > 12 && b <= 12) _dayFirstVotes++;
            else if (b > 12 && a <= 12) _monthFirstVotes++;
            if (m.Groups["s"].Value == ".") _dayFirstVotes++;
        }
        foreach (Match m in Regex.Matches(text, @"\b(19[5-9]\d|20[0-4]\d)\b"))
        {
            int y = int.Parse(m.Value, Inv);
            _years[y] = _years.GetValueOrDefault(y) + 1;
        }

        // Emails like first.last@ give away a name.
        foreach (Match m in RxEmail.Matches(text))
        {
            var local = m.Value[..m.Value.IndexOf('@')];
            var parts = local.Split('.', '_', '-');
            if (parts.Length == 2 && parts.All(p => p.Length >= 2 && p.All(char.IsLetter)))
            {
                AddName(parts[0], NameRole.First);
                AddName(parts[1], NameRole.Last);
            }
            else if (parts.Length == 1 && KnownFirstNames.Contains(local)) AddName(local, NameRole.First);
        }

        foreach (Match m in RxTitledName.Matches(text)) LearnNamePhrase(m.Groups["n"].Value, titled: true);
        foreach (Match m in RxCompany.Matches(text)) LearnCompany(m.Groups["core"].Value, m.Groups["sfx"].Value);
        foreach (Match m in RxBankName.Matches(text)) LearnCompany(m.Groups["core"].Value, m.Groups["sfx"].Value);
        foreach (Match m in RxBic.Matches(text)) _bics.Add(m.Groups["bic"].Value);
        foreach (Match m in RxTransactionName.Matches(text)) LearnTransactionName(m.Groups["n"].Value);
        foreach (Match m in RxKnownFirstLast.Matches(text))
        {
            string first = m.Groups["first"].Value, last = m.Groups["last"].Value;
            if (!KnownFirstNames.Contains(first) || StopWords.Contains(last) || IsMonthOrDay(first) || IsMonthOrDay(last)) continue;
            if (BankingTerms.Contains(last.ToUpperInvariant()) && last.All(char.IsUpper)) continue;
            LearnNamePhrase(m.Value, titled: false);
        }

        var lines = Regex.Split(text, @"\r?\n");
        for (int i = 0; i < lines.Length; i++) LearnLine(lines, i);
    }

    /// <summary>Learn a value whose meaning is known from its label or column header ("Customer", "Address", "City" …).</summary>
    public void LearnLabeled(string value, string? label)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(label)) { Learn(value); return; }
        string k = ValueFaker.NormalizeKey(label);
        string v = value.Trim();
        if (v.Any(char.IsDigit) && !k.Contains("address") && !k.Contains("street")) { Learn(v); return; }
        if (k.Contains("company") || k.Contains("employer") || k.Contains("vendor") || k.Contains("supplier") || k.Contains("merchant") || k.Contains("bank") && !k.Contains("account"))
        {
            var cm = Regex.Match(v, @"^(?<core>.+?)(?:\s+(?<sfx>" + CompanySuffixPattern + @"))?\.?$");
            LearnCompany(cm.Groups["core"].Value, cm.Groups["sfx"].Value);
        }
        else if (k.Contains("city") || k.Contains("town") || k.Contains("locality")) AddPhrase(v, PhraseKind.Town);
        else if (k.Contains("street") || k.Contains("address")) Learn(v);
        else if (k.Contains("name") || k is "customer" or "client" or "payee" or "beneficiary" or "employee" or "contact" or "owner" or "holder" or "accountholder" or "tenant" or "borrower" or "person")
            LearnNamePhrase(v, titled: false, force: true);
        else Learn(v);
    }

    private void LearnLine(string[] lines, int i)
    {
        string line = lines[i];

        // "Account name: Oliver J Ashcombe", "Dear Oliver,", "Bill to" with the name on the next line.
        var lm = RxLabelName.Match(line);
        if (lm.Success)
        {
            string label = lm.Groups["label"].Value;
            string rest = line[(lm.Index + lm.Length)..];
            var nm = RxNameWords.Match(rest);
            if (nm.Success && nm.Index == 0 && nm.Length > 0) LearnNamePhrase(nm.Value, titled: false, force: true, single: label.StartsWith("dear", StringComparison.OrdinalIgnoreCase) ? NameRole.First : NameRole.Last);
            else if (rest.Trim().Length == 0)
            {
                int j = i + 1;
                while (j < lines.Length && lines[j].Trim().Length == 0) j++;
                if (j < lines.Length)
                {
                    var next = RxNameWords.Match(lines[j].Trim());
                    if (next.Success && next.Index == 0 && !RxCompanyEnd.IsMatch(lines[j])) LearnNamePhrase(next.Value, titled: false, force: true);
                }
            }
        }

        // Street lines, then the town lines that follow them, and the name above them.
        foreach (Match sm in RxStreet.Matches(line))
        {
            AddPhrase(sm.Groups["street"].Value.Trim(), PhraseKind.Street);
            string after = line[(sm.Index + sm.Length)..];
            var tm = Regex.Match(after, @"^\.?,\s*(?<town>[A-Z][\p{L}'\-]+(?:\s+(?:upon|on|under|in|le|la|de|en|sur|am|[A-Z][\p{L}'\-]+)){0,3})");
            if (tm.Success && !IsSuiteWord(tm.Groups["town"].Value)) AddPhrase(StripPostcode(tm.Groups["town"].Value), PhraseKind.Town);

            // Only a short address line starts an address block ("14 Linden Grove"), not a letterhead with more after it.
            bool endsLine = Regex.IsMatch(after, @"^\.?\s*(?:,\s*(?:Suite|Flat|Apt|Unit|Floor)\s+\w+\s*)?$", RegexOptions.IgnoreCase);
            bool startsLine = endsLine && line[..sm.Index].Trim().Length == 0 || Regex.IsMatch(line[..sm.Index], @"^\s*(?:Flat|Apartment|Apt|Unit|Suite)\s+\w+,?\s*$", RegexOptions.IgnoreCase);
            if (!startsLine) continue;
            for (int j = i + 1; j <= Math.Min(lines.Length - 1, i + 3); j++)
            {
                string t = lines[j].Trim();
                if (t.Length == 0) break;
                if (RxUkPostcodeLine.IsMatch(t)) break;
                var us = RxUsCityStateZip.Match(t);
                if (us.Success) { AddPhrase(us.Groups["city"].Value, PhraseKind.Town); break; }
                var town = Regex.Match(t, @"^(?<town>[A-Z][\p{L}'\-]+(?:\s+(?:upon|on|under|in|le|la|de|en|sur|am|[A-Z][\p{L}'\-]+)){0,3})(?:,?\s+(?<pc>" + UkPostcodePattern + @"))?$");
                if (!town.Success || StopWords.Contains(town.Groups["town"].Value) || RxTitledName.IsMatch(t) || LooksLikeKnownName(town.Groups["town"].Value)) break;
                AddPhrase(town.Groups["town"].Value, PhraseKind.Town);
                if (town.Groups["pc"].Success) break;
            }
            for (int j = i - 1; j >= Math.Max(0, i - 2); j--)
            {
                string t = lines[j].Trim();
                if (t.Length == 0) break;
                if (RxCompanyEnd.IsMatch(t)) continue;
                var nm = RxNameWords.Match(t);
                if (nm.Success && nm.Index == 0 && nm.Length == t.Length && t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 2 and <= 5)
                    LearnNamePhrase(t, titled: false, force: true);
                break;
            }
        }

        foreach (Match um in RxUsCityStateZip.Matches(line))
            if (!StopWords.Contains(um.Groups["city"].Value)) AddPhrase(um.Groups["city"].Value, PhraseKind.Town);
        foreach (Match pm in RxPostcodeTown.Matches(line)) AddPhrase(pm.Groups["town"].Value, PhraseKind.Town);
    }

    private void LearnNamePhrase(string phrase, bool titled, bool force = false, NameRole single = NameRole.Last)
    {
        var words = phrase.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.TrimEnd('.', ',', ';', ':'))
            .Where(w => w.Length > 0 && !Titles.Contains(w))
            .ToList();
        // Drop trailing words that are clearly not part of a name ("Oliver Ashcombe Account").
        while (words.Count > 0 && (StopWords.Contains(words[^1]) || BankingTerms.Contains(words[^1].ToUpperInvariant()) && words[^1].All(char.IsUpper)))
            words.RemoveAt(words.Count - 1);
        if (words.Count == 0 || words.Count > 4) return;
        if (words.Any(w => w.Length > 1 && (StopWords.Contains(w) || IsMonthOrDay(w) || !w.All(c => char.IsLetter(c) || c is '\'' or '-')))) return;
        if (!force && !titled && words.Count < 2) return;

        var letters = words.Where(w => w.Length > 1).ToList();
        if (letters.Count == 0) return;
        if (letters.Count == 1) AddName(letters[0], words.Count > 1 || titled ? NameRole.Last : single);
        else
        {
            AddName(letters[0], NameRole.First);
            for (int k = 1; k < letters.Count - 1; k++) AddName(letters[k], NameRole.First);
            AddName(letters[^1], NameRole.Last);
        }
        if (words.Count >= 2) AddPhrase(string.Join(' ', words), PhraseKind.Name);
    }

    private void LearnTransactionName(string phrase)
    {
        var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int stop = words.FindIndex(1, w => BankingTerms.Contains(w));
        if (stop > 0) words = words.Take(stop).ToList();
        if (words.Count == 0 || BankingTerms.Contains(words[0])) return;
        bool initial = words[0].Length == 1;
        if (!initial && !KnownFirstNames.Contains(words[0]) && words.Count < 2) return;
        if (!initial && !KnownFirstNames.Contains(words[0])) return;
        if (words.Count > 3) words = words.Take(3).ToList();
        LearnNamePhrase(string.Join(' ', words), titled: false, force: true);
    }

    private void LearnCompany(string core, string suffix)
    {
        var words = core.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && (CompanyLeadStop.Contains(words[0]) || BankingTerms.Contains(words[0].ToUpperInvariant()) && words[0].All(char.IsUpper)))
            words.RemoveAt(0);
        if (words.Count == 0) return;
        if (words.All(w => GenericCompanyWords.Contains(w))) return;
        string c = string.Join(' ', words);
        AddPhrase(c, PhraseKind.Company);
        if (suffix.Length > 0) AddPhrase(c + " " + suffix, PhraseKind.Company);
    }

    private void AddName(string token, NameRole role)
    {
        if (token.Length < 2 || StopWords.Contains(token) || Titles.Contains(token)) return;
        if (!_nameTokens.ContainsKey(token)) _nameTokens[token] = role;
    }

    private void AddPhrase(string phrase, PhraseKind kind)
    {
        phrase = Regex.Replace(phrase.Trim(), @"\s+", " ");
        if (phrase.Length < 3 || StopWords.Contains(phrase)) return;
        if (_phrases.ContainsKey(phrase)) return; // the first, most specific reading wins (names are learned first)
        _phrases[phrase] = kind;
        _phrasesDirty = true;
    }

    // ─────────────────────────────── scanning ───────────────────────────────

    /// <summary>Find everything to replace in <paramref name="text"/> and its fake. Spans never overlap and are in order.</summary>
    public IReadOnlyList<TextReplacement> Scan(string text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<TextReplacement>();
        Learn(text);
        var taken = new bool[text.Length];
        var result = new List<TextReplacement>();

        bool Free(int s, int e) { for (int i = s; i < e; i++) if (taken[i]) return false; return true; }
        void Take(int s, int e) { for (int i = s; i < e; i++) taken[i] = true; }
        void Claim(int s, int len, string? rep, string kind)
        {
            if (len <= 0 || !Free(s, s + len)) return;
            Take(s, s + len);
            if (rep == null) return; // protected: stays as it is
            string orig = text.Substring(s, len);
            if (rep == orig) return;
            result.Add(new TextReplacement(s, len, orig, rep, kind));
            _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
            if (kind != "amount" && (kind != "number" || orig.Count(char.IsDigit) >= 6)) _replaced.Add(orig);
            _produced.Add(rep);
        }

        // Things that stay: page numbers and times of day.
        foreach (Match m in RxPageNumber.Matches(text)) Claim(m.Index, m.Length, null, "");
        foreach (Match m in RxTime.Matches(text)) Claim(m.Index, m.Length, null, "");

        foreach (Match m in RxEmail.Matches(text))
        {
            string email = Regex.Replace(Regex.Replace(m.Value, @"[\u00AD\u02C7\u2010\u2011\uFFFE]\r?\n?", "-"), @"\r?\n", "");
            Claim(m.Index, m.Length, Map("email", email, () => _f.Fake(email)), "email");
        }
        foreach (Match m in RxUrl.Matches(text))
        {
            var v = m.Value.TrimEnd('.', ',', ';', ':');
            Claim(m.Index, v.Length, Map("url", v, () => _f.Fake(v)), "url");
        }
        foreach (var (s, len) in FindIbans(text)) { var v = text.Substring(s, len); Claim(s, len, Map("iban", v, () => FakeIban(v)), "iban"); }
        foreach (Match m in RxBic.Matches(text)) { var g = m.Groups["bic"]; Claim(g.Index, g.Length, Map("bic", g.Value, () => FakeBic(g.Value)), "bic"); }
        if (_bics.Count > 0)
            foreach (Match m in Regex.Matches(text, @"\b[A-Z0-9]{8}(?:[A-Z0-9]{3})?\b"))
                if (_bics.Contains(m.Value)) Claim(m.Index, m.Length, Map("bic", m.Value, () => FakeBic(m.Value)), "bic");
        foreach (Match m in RxCard.Matches(text)) Claim(m.Index, m.Length, Map("card", m.Value, () => FakeCard(m.Value)), "card");

        // Dates (all moved by the same number of days).
        foreach (Match m in RxExpiry.Matches(text)) { var g = m.Groups["date"]; Claim(g.Index, g.Length, FakeExpiry(g.Value), "date"); }
        foreach (Match m in RxTextDate.Matches(text)) { var r = FakeTextDate(m); if (r != null) Claim(m.Index, m.Length, r, "date"); }
        foreach (Match m in RxMonthYear.Matches(text)) { var r = FakeMonthYear(m); if (r != null) Claim(m.Index, m.Length, r, "date"); }
        foreach (Match m in RxNumericDate.Matches(text)) { var r = FakeNumericDate(m); if (r != null) Claim(m.Index, m.Length, r, "date"); }

        // Addresses.
        foreach (Match m in RxUkPostcode.Matches(text)) Claim(m.Index, m.Length, Map("postcode", m.Value, () => FakeUkPostcode(m.Value)), "postcode");
        foreach (Match m in RxDutchPostcode.Matches(text)) Claim(m.Index, m.Length, Map("postcode", m.Value, () => FakeDigits(m.Value[..4]) + _f.CharShape(m.Value[4..])), "postcode");
        foreach (Match m in RxUsCityStateZip.Matches(text)) { var g = m.Groups["zip"]; Claim(g.Index, g.Length, Map("postcode", g.Value, () => FakeDigits(g.Value)), "postcode"); }

        // Learned names, companies, streets and towns — longest first.
        if (_phrases.Count > 0)
        {
            foreach (Match m in PhraseRegex().Matches(text))
            {
                if (!_phrases.TryGetValue(m.Value, out var kind)) continue;
                if (m.Value.All(c => !char.IsLetter(c) || char.IsLower(c))) continue;
                Claim(m.Index, m.Length, FakePhrase(m.Value, kind), kind switch { PhraseKind.Company => "company", PhraseKind.Name => "name", _ => "address" });
            }
        }
        foreach (Match m in RxWord.Matches(text))
        {
            if (m.Length < 2 || !_nameTokens.TryGetValue(m.Value, out var role)) continue;
            if (m.Value.All(char.IsLower)) continue; // "grace period", "mark" — only capitalised names
            Claim(m.Index, m.Length, FakeNameToken(m.Value, role), "name");
        }
        if (Options.ReplaceAllWords) FakeMerchantWords(text, Claim);

        // Codes that mix letters and digits, then every other number.
        foreach (Match m in RxCode.Matches(text))
        {
            if (RxOrdinal.IsMatch(m.Value) || m.Length <= 2) continue; // "1st", "Q3", "A4"
            Claim(m.Index, m.Length, Map("code", m.Value, () => Options.ReplaceCodePrefixes ? _f.CharShape(m.Value) : FakeDigits(m.Value)), "reference");
        }
        foreach (Match m in RxNumber.Matches(text))
        {
            string v = m.Value;
            int digits = v.Count(char.IsDigit);
            if (digits == 1 && !Options.ReplaceSmallNumbers) continue;
            if (m.Index > 0 && text[m.Index - 1] == '+' && digits <= 3) continue; // phone country code
            bool amount = RxAmountShape.IsMatch(v) || HasCurrencyNear(text, m.Index);
            if (DocumentOptions.KeepTotals)
            {
                // Quantities ("Qty 1", "6 x") stay so line totals still match; amounts are all scaled by the same factor.
                if (digits == 1 && !amount && IsStandalone(text, m.Index, m.Length)) continue;
                if (amount) { Claim(m.Index, m.Length, ScaleAmount(v), "amount"); continue; }
            }
            Claim(m.Index, m.Length, Map("num", v, () => FakeDigits(v)), amount ? "amount" : "number");
        }

        result.Sort((a, b) => a.Start.CompareTo(b.Start));
        return result;
    }

    /// <summary>Fake all of <paramref name="text"/> at once.</summary>
    public string Apply(string text) => ApplyReplacements(text, Scan(text));

    public static string ApplyReplacements(string text, IReadOnlyList<TextReplacement> reps)
    {
        if (reps.Count == 0) return text;
        var sb = new StringBuilder(text.Length + 16);
        int pos = 0;
        foreach (var r in reps.OrderBy(r => r.Start))
        {
            if (r.Start < pos) continue;
            sb.Append(text, pos, r.Start - pos).Append(r.Replacement);
            pos = r.Start + r.Length;
        }
        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    /// <summary>A money amount in a spreadsheet cell: scaled with <see cref="DocumentOptions.KeepTotals"/>, otherwise new digits.</summary>
    public double FakeAmountValue(double v, int decimals)
    {
        _counts["amount"] = _counts.GetValueOrDefault("amount") + 1;
        if (DocumentOptions.KeepTotals) return (double)Math.Round((decimal)v * AmountFactor, Math.Clamp(decimals, 0, 6));
        var s = Math.Abs(v).ToString("F" + Math.Clamp(decimals, 0, 6), Inv);
        var r = double.Parse(FakeDigits(s), Inv);
        return v < 0 ? -r : r;
    }

    /// <summary>Fake a number on its own (a spreadsheet cell). Keeps the number of digits and decimals.</summary>
    public string FakeNumberValue(string v, string? header = null)
    {
        int digits = v.Count(char.IsDigit);
        if (digits == 0) return v;
        if (digits == 1 && !Options.ReplaceSmallNumbers) return v;
        var r = Map("num", v, () => FakeDigits(v));
        if (r != v)
        {
            string kind = v.Contains('.') ? "amount" : "number";
            _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
            if (digits >= 6) _replaced.Add(v);
            _produced.Add(r);
        }
        return r;
    }

    /// <summary>Move a date by the document's offset (spreadsheet date cells).</summary>
    public DateTime ShiftDate(DateTime d)
    {
        _counts["date"] = _counts.GetValueOrDefault("date") + 1;
        try { return d.AddDays(DateOffsetDays); } catch { return d; }
    }

    // ─────────────────────────────── generators ───────────────────────────────

    private string Map(string kind, string original, Func<string> make)
    {
        if (!_consistent) return make();
        string key = kind + "\u0001" + original;
        if (_map.TryGetValue(key, out var v)) return v;
        v = make();
        _map[key] = v;
        return v;
    }

    /// <summary>Same shape: first digit stays non-zero (or zero), every other digit is random; separators stay.</summary>
    private string FakeDigits(string v)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var sb = new StringBuilder(v.Length);
            bool first = true, afterZero = false;
            foreach (var c in v)
            {
                if (char.IsDigit(c))
                {
                    if (first) sb.Append(c == '0' ? '0' : (char)('1' + _rng.Next(9)));
                    else if (afterZero && c != '0') sb.Append((char)('1' + _rng.Next(9))); // "07700" stays "07…", not "00…"
                    else sb.Append((char)('0' + _rng.Next(10)));
                    afterZero = first && c == '0';
                    first = false;
                }
                else sb.Append(c);
            }
            var r = sb.ToString();
            if (r != v || v.Count(char.IsDigit) <= 1 && v.All(ch => !char.IsDigit(ch) || ch == '0')) return r;
        }
        return v;
    }

    private string FakeCard(string v)
    {
        var digits = v.Where(char.IsDigit).ToArray();
        var nd = new char[digits.Length];
        nd[0] = digits[0];
        for (int i = 1; i < nd.Length - 1; i++) nd[i] = (char)('0' + _rng.Next(10));
        nd[^1] = LuhnDigit(new string(nd, 0, nd.Length - 1));
        int di = 0;
        return new string(v.Select(c => char.IsDigit(c) ? nd[di++] : c).ToArray());
    }

    private static char LuhnDigit(string body)
    {
        int sum = 0; bool dbl = true;
        for (int i = body.Length - 1; i >= 0; i--)
        {
            int d = body[i] - '0';
            if (dbl) { d *= 2; if (d > 9) d -= 9; }
            sum += d; dbl = !dbl;
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }

    /// <summary>A new IBAN for the same country, the same length and layout, with valid check digits.</summary>
    public string FakeIban(string v)
    {
        var chars = v.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray();
        string country = new(chars, 0, 2);
        var bban = new StringBuilder();
        for (int i = 4; i < chars.Length; i++)
            bban.Append(char.IsDigit(chars[i]) ? (char)('0' + _rng.Next(10)) : (char)('A' + _rng.Next(26)));
        int check = 98 - Mod97(bban + country + "00");
        string iban = country + check.ToString("00", Inv) + bban;
        if (iban.Equals(new string(chars), StringComparison.Ordinal)) return FakeIban(v);
        int k = 0;
        return new string(v.Select(c => char.IsLetterOrDigit(c) ? iban[k++] : c).ToArray());
    }

    public static bool IsValidIban(string v)
    {
        var s = new string(v.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        if (s.Length < 15 || s.Length > 34 || !char.IsLetter(s[0]) || !char.IsLetter(s[1]) || !char.IsDigit(s[2]) || !char.IsDigit(s[3])) return false;
        if (IbanLengths.TryGetValue(s[..2], out var len) && len != s.Length) return false;
        return Mod97(s[4..] + s[..4]) == 1;
    }

    private static int Mod97(string s)
    {
        int r = 0;
        foreach (var c in s)
        {
            if (char.IsDigit(c)) r = (r * 10 + (c - '0')) % 97;
            else { int n = char.ToUpperInvariant(c) - 'A' + 10; r = (r * 100 + n) % 97; }
        }
        return r;
    }

    private IEnumerable<(int start, int len)> FindIbans(string text)
    {
        foreach (Match m in RxIbanCandidate.Matches(text))
        {
            // The candidate can run into the next column ("… 9268 19 500.00"); take the longest prefix that is a valid IBAN
            // and ends at a word boundary. Labelled ones ("IBAN: …") are replaced even if the checksum is wrong.
            bool labelled = Regex.IsMatch(text[Math.Max(0, m.Index - 12)..m.Index], @"IBAN\W*$", RegexOptions.IgnoreCase);
            int best = -1;
            for (int end = m.Index + m.Length; end >= m.Index + 15; end--)
            {
                if (!char.IsLetterOrDigit(text[end - 1])) continue;
                if (end < text.Length && char.IsLetterOrDigit(text[end])) continue;
                var cand = text[m.Index..end];
                if (IsValidIban(cand)) { best = end; break; }
            }
            if (best < 0 && labelled)
            {
                var plain = Regex.Match(text[m.Index..], @"^[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4})+(?: ?[A-Z0-9]{1,3})?");
                if (plain.Success) best = m.Index + plain.Length;
            }
            if (best > 0) yield return (m.Index, best - m.Index);
        }
    }

    private string FakeBic(string v)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 4; i++) sb.Append((char)('A' + _rng.Next(26)));
        sb.Append(v, 4, 2);                      // country stays
        sb.Append((char)('A' + _rng.Next(26))).Append((char)('2' + _rng.Next(8)));
        if (v.Length == 11) sb.Append(v.EndsWith("XXX") ? "XXX" : _f.CharShape(v[8..]));
        return sb.ToString();
    }

    private string FakeUkPostcode(string v)
    {
        // Same shape (letters stay letters, digits stay digits), never the same district.
        string r;
        do r = _f.CharShape(v); while (r == v);
        return r;
    }

    private string FakeNameToken(string original, NameRole role)
    {
        string fake = Map("name:" + role, original.ToLowerInvariant(), () =>
        {
            var pool = role == NameRole.First ? Data.FirstNames : Data.LastNames;
            string pick;
            int guard = 0;
            do pick = _f.PickBySize(pool, original.Length); while (pick.Equals(original, StringComparison.OrdinalIgnoreCase) && ++guard < 5);
            return pick;
        });
        return ValueFaker.MatchCase(original, fake);
    }

    private string FakePhrase(string original, PhraseKind kind)
    {
        string fake = kind switch
        {
            PhraseKind.Name => FakeNamePhrase(original),
            PhraseKind.Street => FakeStreet(original),
            PhraseKind.Town => Map("town", original.ToLowerInvariant(), () => _f.PickBySize(_ukStyle ? UkTowns : _euroStyle ? EuroTowns : Data.Cities, original.Length)),
            _ => FakeCompany(original),
        };
        if (original.Any(char.IsLetter) && original.Where(char.IsLetter).All(char.IsUpper) && original.Count(char.IsLetter) > 1) fake = fake.ToUpperInvariant();
        return fake;
    }

    private string FakeNamePhrase(string original)
    {
        var words = Regex.Split(original, @"(\s+)");
        int lastWord = Array.FindLastIndex(words, w => w.Trim().Length > 0);
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            if (w.Trim().Length == 0) continue;
            if (w.TrimEnd('.').Length <= 1) words[i] = FakeInitial(w);
            else if (_nameTokens.TryGetValue(w, out var role)) words[i] = FakeNameToken(w, role);
            else words[i] = FakeNameToken(w, i == lastWord ? NameRole.Last : NameRole.First);
        }
        return string.Concat(words);
    }

    private string FakeInitial(string w) =>
        Map("initial", w.ToUpperInvariant(), () => ((char)('A' + _rng.Next(26))).ToString()) is var c && w.EndsWith('.') ? c + "." : (char.IsLower(w[0]) ? c.ToLowerInvariant() : c);

    private string FakeStreet(string original)
    {
        var words = original.Split(' ');
        int last = words.Length - 1;
        bool suffixLast = Regex.IsMatch(words[last], "^(?:" + StreetSuffixPattern + @")\.?$", RegexOptions.IgnoreCase);
        var outWords = new List<string>();
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            if (i == last && suffixLast) { outWords.Add(w); continue; }
            var m = Regex.Match(w, @"^(?<stem>[\p{L}'\-]+?)(?<sfx>straße|strasse|weg|gasse|allee|platz|gracht|straat|laan|plein|kade|singel|dijk|vej|gade|gatan|vägen|veien|gata)$", RegexOptions.IgnoreCase);
            if (m.Success) { outWords.Add(ValueFaker.MatchCase(w, Map("streetword", m.Groups["stem"].Value.ToLowerInvariant(), () => _f.Pick(Data.StreetNames))) + m.Groups["sfx"].Value); continue; }
            outWords.Add(MatchWords(w, Map("streetword", w.ToLowerInvariant(), () => _f.PickBySize(Data.StreetNames, w.Length))));
        }
        return string.Join(' ', outWords);
    }

    private string FakeCompany(string original)
    {
        var words = original.Split(' ');
        var outWords = new List<string>();
        bool changed = false;
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            string bare = w.TrimEnd('.', ',');
            if (GenericCompanyWords.Contains(bare) || Regex.IsMatch(bare, "^(?:" + CompanySuffixPattern + ")$") || w == "&") { outWords.Add(w); continue; }
            outWords.Add(MatchWords(w, Map("companyword", bare.ToLowerInvariant(), () => _f.PickBySize(Data.CompanyWords, bare.Length))));
            changed = true;
        }
        if (!changed && outWords.Count > 0) outWords[0] = _f.Pick(Data.CompanyWords);
        return string.Join(' ', outWords);
    }

    /// <summary>Case like the original word, applied to each word of a replacement that may have several ("Silver Oak").</summary>
    private static string MatchWords(string original, string replacement) =>
        string.Join(' ', replacement.Split(' ').Select(r => ValueFaker.MatchCase(original, r)));

    private void FakeMerchantWords(string text, Action<int, int, string?, string> claim)
    {
        // Aggressive levels: shop and payee names in transaction lines (upper-case words) are replaced as well.
        foreach (Match m in Regex.Matches(text, @"\b[A-Z][A-Z&']{2,}\b"))
        {
            if (BankingTerms.Contains(m.Value) || IsMonthOrDay(m.Value) || CurrencyCodes.Contains(m.Value)) continue;
            claim(m.Index, m.Length, Map("merchant", m.Value, () => _f.PickBySize(Data.Words, m.Length).ToUpperInvariant()), "merchant");
        }
    }

    // ─────────────────────────────── dates ───────────────────────────────

    private bool DayFirst => _dayFirstVotes > _monthFirstVotes || _dayFirstVotes == _monthFirstVotes && (_ukStyle || _euroStyle);

    private int BaseYear => _years.Count == 0 ? DateTime.Today.Year : _years.OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key).First().Key;

    private string? FakeNumericDate(Match m)
    {
        string a = m.Groups["a"].Value, b = m.Groups["b"].Value, c = m.Groups["c"].Value, s = m.Groups["s"].Value;
        int y, mo, d;
        bool ymd = a.Length == 4;
        bool dayFirst = DayFirst;
        if (ymd) { y = int.Parse(a, Inv); mo = int.Parse(b, Inv); d = int.Parse(c, Inv); if (c.Length > 2) return null; }
        else
        {
            if (a.Length > 2) return null;
            y = int.Parse(c, Inv);
            if (c.Length == 2) y += y < 70 ? 2000 : 1900;
            else if (c.Length == 3) return null;
            int x = int.Parse(a, Inv), z = int.Parse(b, Inv);
            if (dayFirst) { d = x; mo = z; } else { mo = x; d = z; }
            if (mo > 12 && d <= 12) { (mo, d) = (d, mo); dayFirst = !dayFirst; }
        }
        if (mo is < 1 or > 12 || d < 1 || y < 1900 || y > 2100 || d > DateTime.DaysInMonth(y, mo)) return null;
        var nd = new DateTime(y, mo, d).AddDays(DateOffsetDays);
        string P(int v, string like) => like.Length >= 2 ? v.ToString("00", Inv) : v.ToString(Inv);
        string Y(int v, string like) => like.Length == 2 ? (v % 100).ToString("00", Inv) : v.ToString("0000", Inv);
        if (ymd) return Y(nd.Year, a) + s + P(nd.Month, b) + s + P(nd.Day, c);
        string first = dayFirst ? P(nd.Day, a) : P(nd.Month, a);
        string second = dayFirst ? P(nd.Month, b) : P(nd.Day, b);
        return first + s + second + s + Y(nd.Year, c);
    }

    private string? FakeTextDate(Match m)
    {
        var dayG = m.Groups["d"]; var monG = m.Groups["mon"]; var yG = m.Groups["y"]; var wdG = m.Groups["wd"]; var ordG = m.Groups["ord"];
        int mo = MonthNumber(monG.Value);
        if (mo == 0) return null;
        int d = int.Parse(dayG.Value, Inv);
        int y = yG.Success ? int.Parse(yG.Value, Inv) : BaseYear;
        if (yG.Success && yG.Value.Length == 2) y += y < 70 ? 2000 : 1900;
        if (d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
        var nd = new DateTime(y, mo, d).AddDays(DateOffsetDays);

        var edits = new List<(int index, int length, string text)>
        {
            (dayG.Index, dayG.Length, dayG.Length == 2 ? nd.Day.ToString("00", Inv) : nd.Day.ToString(Inv)),
            (monG.Index, monG.Length, MonthLike(monG.Value, nd.Month)),
        };
        if (yG.Success) edits.Add((yG.Index, yG.Length, yG.Length == 2 ? (nd.Year % 100).ToString("00", Inv) : nd.Year.ToString(Inv)));
        if (ordG.Success) edits.Add((ordG.Index, ordG.Length, MatchCaseAll(ordG.Value, Ordinal(nd.Day))));
        if (wdG.Success) edits.Add((wdG.Index, wdG.Length, WeekdayLike(wdG.Value, nd.DayOfWeek)));
        return Rebuild(m, edits);
    }

    private string? FakeMonthYear(Match m)
    {
        var monG = m.Groups["mon"]; var yG = m.Groups["y"];
        int mo = MonthNumber(monG.Value);
        if (mo == 0) return null;
        var nd = new DateTime(int.Parse(yG.Value, Inv), mo, 15).AddDays(DateOffsetDays);
        return Rebuild(m, new() { (monG.Index, monG.Length, MonthLike(monG.Value, nd.Month)), (yG.Index, yG.Length, nd.Year.ToString(Inv)) });
    }

    private string FakeExpiry(string v)
    {
        var parts = v.Split('/');
        int mo = int.Parse(parts[0], Inv), y = 2000 + int.Parse(parts[1], Inv);
        var nd = new DateTime(y, Math.Clamp(mo, 1, 12), 1).AddDays(DateOffsetDays);
        return nd.Month.ToString("00", Inv) + "/" + (nd.Year % 100).ToString("00", Inv);
    }

    private static string Rebuild(Match m, List<(int index, int length, string text)> edits)
    {
        var s = m.Value;
        foreach (var (index, length, text) in edits.OrderByDescending(e => e.index))
        {
            int rel = index - m.Index;
            s = s[..rel] + text + s[(rel + length)..];
        }
        return s;
    }

    private static int MonthNumber(string v)
    {
        string k = v.TrimEnd('.').ToLowerInvariant();
        for (int i = 0; i < 12; i++)
            if (MonthNames[i].StartsWith(k, StringComparison.Ordinal) && k.Length >= 3) return i + 1;
        return 0;
    }

    private static string MonthLike(string like, int month)
    {
        string full = MonthNames[month - 1];
        string core = like.TrimEnd('.');
        string name = core.Length <= 3 ? full[..3] : core.Length == 4 && !MonthNames.Contains(core.ToLowerInvariant()) ? (month == 9 ? "sept" : full[..Math.Min(4, full.Length)]) : full;
        if (core.Length == 4 && MonthNames.Contains(core.ToLowerInvariant())) name = full;   // "June", "July"
        if (core.Length == 3 && MonthNames.Contains(core.ToLowerInvariant())) name = full.Length == 3 ? full : full[..3]; // "May"
        if (core.Length == 4 && core.ToLowerInvariant() is "june" or "july") name = full;
        return MatchCaseAll(core, name) + (like.EndsWith('.') ? "." : "");
    }

    private static string WeekdayLike(string like, DayOfWeek dow)
    {
        string full = dow.ToString().ToLowerInvariant();
        string name = like.Length <= 3 ? full[..3] : like.Length < full.Length && like.Length <= 4 ? full[..like.Length] : full;
        return MatchCaseAll(like, name);
    }

    private static string MatchCaseAll(string like, string value)
    {
        if (like.Length > 1 && like.All(c => !char.IsLetter(c) || char.IsUpper(c))) return value.ToUpperInvariant();
        if (like.Length > 0 && char.IsUpper(like[0])) return char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();
        return value.ToLowerInvariant();
    }

    private static string Ordinal(int d) => d is 11 or 12 or 13 ? "th" : (d % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    // ─────────────────────────────── helpers ───────────────────────────────

    private Regex PhraseRegex()
    {
        if (_phraseRegex != null && !_phrasesDirty) return _phraseRegex;
        var alts = _phrases.Keys.OrderByDescending(p => p.Length).Select(p => Regex.Escape(p).Replace(@"\ ", @"\s+"));
        _phraseRegex = new Regex(@"(?<![\p{L}\d])(?:" + string.Join("|", alts) + @")(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _phrasesDirty = false;
        return _phraseRegex;
    }

    private static readonly Regex RxAmountShape = new(@"^(?:\d{1,3}(?:([,.'’ ])\d{3})(?:\1\d{3})*|\d+)[.,]\d{2}$", RegexOptions.Compiled);

    private static bool IsStandalone(string text, int index, int length)
    {
        bool before = index == 0 || char.IsWhiteSpace(text[index - 1]) || text[index - 1] is '(' or 'x' or '×';
        int end = index + length;
        bool after = end >= text.Length || char.IsWhiteSpace(text[end]) || text[end] is ')' or 'x' or '×' or ',' or ';';
        return before && after;
    }

    /// <summary>"4,159.68" × factor, written the same way (same separators, same number of decimals).</summary>
    private string ScaleAmount(string v)
    {
        int lastSep = v.LastIndexOfAny(new[] { '.', ',' });
        bool hasDec = lastSep >= 0 && v.Length - lastSep - 1 is 1 or 2;
        char decSep = hasDec ? v[lastSep] : '.';
        string intPart = hasDec ? v[..lastSep] : v;
        string decPart = hasDec ? v[(lastSep + 1)..] : "";
        char? group = intPart.FirstOrDefault(c => !char.IsDigit(c)) is var g && g != default ? g : null;
        string digits = new(intPart.Where(char.IsDigit).ToArray());
        if (!decimal.TryParse(digits + (hasDec ? "." + decPart : ""), NumberStyles.Number, Inv, out var value)) return Map("num", v, () => FakeDigits(v));
        var scaled = Math.Round(value * AmountFactor, decPart.Length, MidpointRounding.AwayFromZero);
        string s = scaled.ToString("F" + decPart.Length, Inv);
        string ip = decPart.Length > 0 ? s[..s.IndexOf('.')] : s;
        string dp = decPart.Length > 0 ? s[(s.IndexOf('.') + 1)..] : "";
        if (group is char gc)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < ip.Length; i++)
            {
                if (i > 0 && (ip.Length - i) % 3 == 0) sb.Append(gc);
                sb.Append(ip[i]);
            }
            ip = sb.ToString();
        }
        return hasDec ? ip + decSep + dp : ip;
    }

    private static bool HasCurrencyNear(string text, int index)
    {
        int s = Math.Max(0, index - 4);
        return Regex.IsMatch(text[s..index], @"[$€£¥₹]|(?:USD|EUR|GBP|CHF)\s*$");
    }

    private static bool IsMonthOrDay(string w)
    {
        string l = w.ToLowerInvariant().TrimEnd('.');
        return l.Length >= 3 && (MonthNames.Any(m => m == l || m.StartsWith(l) && l.Length == 3) || WeekdayNames.Any(d => d == l || d.StartsWith(l) && l.Length == 3));
    }

    private bool LooksLikeKnownName(string phrase)
    {
        var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && (KnownFirstNames.Contains(words[0]) || words.All(w => _nameTokens.ContainsKey(w)));
    }

    private static bool IsSuiteWord(string w) => Regex.IsMatch(w, @"^(?:Suite|Flat|Apt|Apartment|Unit|Floor|Building|Room|PO|P\.O\.)\b", RegexOptions.IgnoreCase);

    private static string StripPostcode(string town) => Regex.Replace(town, @"\s+" + UkPostcodePattern + "$", "").Trim();

    // ─────────────────────────────── patterns ───────────────────────────────

    private const string UkPostcodePattern = @"(?:GIR ?0AA|[A-PR-UWYZ][A-HK-Y]?\d[A-Z\d]? ?\d[ABD-HJLNP-UW-Z]{2})";

    private const string StreetSuffixPattern =
        "Street|St|Road|Rd|Avenue|Ave|Av|Lane|Ln|Drive|Dr|Way|Court|Ct|Place|Pl|Crescent|Cres|Terrace|Terr|Close|Cl|Grove|Gardens|Gdns|Square|Sq|" +
        "Plaza|Boulevard|Blvd|Parade|Pde|Mews|Row|Rise|Walk|Wharf|Circle|Cir|Highway|Hwy|Parkway|Pkwy|Trail|Trl|Terrace|Loop|Pike|Alley|Hill|Green|Park|View|Quay|Yard";

    private const string CompanySuffixPattern =
        @"Ltd|LTD|Limited|LIMITED|LLC|L\.L\.C\.|LLP|PLC|plc|Plc|Inc|INC|Incorporated|Corp|CORP|Corporation|GmbH|AG|S\.A\.|SA|SAS|SARL|BV|B\.V\.|NV|N\.V\.|Pty|PTY|Co\.|AB|AS|ASA|Oy|SpA|S\.p\.A\.|Srl|KG|SE|ULC|LP";

    private static readonly string MonthAlt = BuildCaseAlt(new[]
        { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
          "Jan", "Feb", "Mar", "Apr", "Jun", "Jul", "Aug", "Sept", "Sep", "Oct", "Nov", "Dec" });

    private static readonly string WeekdayAlt = BuildCaseAlt(new[]
        { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday", "Mon", "Tues", "Tue", "Wed", "Thurs", "Thu", "Fri", "Sat", "Sun" });

    private static string BuildCaseAlt(IEnumerable<string> words) =>
        string.Join("|", words.SelectMany(w => new[] { w, w.ToUpperInvariant() }).Distinct().OrderByDescending(w => w.Length));

    private static readonly string[] MonthNames = { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };
    private static readonly string[] WeekdayNames = { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" };

    // An address can be split over two lines in a PDF ("name@north-⏎bank.example").
    private static readonly Regex RxEmail = new(@"[A-Za-z0-9._%+'\-]+@[A-Za-z0-9.\-]+(?:(?:[\u00AD\u02C7\u2010\u2011\uFFFE]\r?\n?|-?\r?\n)[A-Za-z0-9.\-]+)*\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex RxUrl = new(@"\b(?:https?://|www\.)[^\s<>""')\]]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxIbanCandidate = new(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,32}", RegexOptions.Compiled);
    private static readonly Regex RxBic = new(@"\b(?:BIC|SWIFT|BIC/SWIFT|SWIFT/BIC|SWIFT code|BIC code)\s*[:\-]?\s*(?<bic>[A-Z]{4}[A-Z]{2}[A-Z0-9]{2}(?:[A-Z0-9]{3})?)\b", RegexOptions.Compiled);
    private static readonly Regex RxCard = new(@"\b(?:\d{4}[ -]){3}\d{4}\b|\b\d{4}[ -]\d{6}[ -]\d{5}\b", RegexOptions.Compiled);
    private static readonly Regex RxNumericDate = new(@"(?<![\d/.\-])(?<a>\d{1,4})(?<s>[/.\-])(?<b>\d{1,2})\k<s>(?<c>\d{2,4})(?![\d/\-]|\.\d)", RegexOptions.Compiled);
    private static readonly Regex RxTextDate = new(
        @"(?<![\p{L}\d])(?:(?<wd>" + WeekdayAlt + @")\.?,?\s+)?(?:" +
        @"(?<d>\d{1,2})(?<ord>st|nd|rd|th|ST|ND|RD|TH)?(?:\s+|-|(?=[A-Z]{3}))(?:of\s+)?(?<mon>" + MonthAlt + @")\.?(?:(?:,?\s+|-)(?<y>\d{4}|\d{2}(?!\d)))?" +
        @"|(?<mon>" + MonthAlt + @")\.?\s+(?<d>\d{1,2})(?<ord>st|nd|rd|th)?(?:,?\s+(?<y>\d{4}))?" +
        @")(?![\p{L}\d]|[,.]\d)", RegexOptions.Compiled | RegexOptions.ExplicitCapture);
    private static readonly Regex RxMonthYear = new(@"(?<![\p{L}\d])(?<mon>" + MonthAlt + @")\.?,?\s+(?<y>(?:19|20)\d{2})(?![\p{L}\d])", RegexOptions.Compiled);
    private static readonly Regex RxExpiry = new(@"(?i:\b(?:exp(?:ires|iry|\.)?|valid\s+(?:thru|through|until|to)|good\s+thru)\s*:?\s*)(?<date>(?:0[1-9]|1[0-2])/\d{2})(?!\d|/)", RegexOptions.Compiled);
    private static readonly Regex RxTime = new(@"\b(?:[01]?\d|2[0-3]):[0-5]\d(?::[0-5]\d)?(?:\s?[AaPp]\.?[Mm]\.?)?\b", RegexOptions.Compiled);
    private static readonly Regex RxPageNumber = new(@"\b(?:Page|PAGE|page|Pg\.?|p\.)\s*\d+(?:\s*(?:of|/|OF)\s*\d+)?\b|\b\d+\s+of\s+\d+\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex RxUkPostcode = new(@"\b" + UkPostcodePattern + @"\b", RegexOptions.Compiled);
    private static readonly Regex RxUkPostcodeLine = new(@"^" + UkPostcodePattern + @"$", RegexOptions.Compiled);
    private static readonly Regex RxUsCityStateZip = new(
        @"(?<city>[A-Z][\p{L}'.\-]+(?:\s+[A-Z][\p{L}'.\-]+){0,2}),\s+(?<st>AL|AK|AZ|AR|CA|CO|CT|DE|DC|FL|GA|HI|ID|IL|IN|IA|KS|KY|LA|ME|MD|MA|MI|MN|MS|MO|MT|NE|NV|NH|NJ|NM|NY|NC|ND|OH|OK|OR|PA|RI|SC|SD|TN|TX|UT|VT|VA|WA|WV|WI|WY)\s+(?<zip>\d{5}(?:-\d{4})?)\b",
        RegexOptions.Compiled);
    private static readonly Regex RxDutchPostcode = new(@"\b[1-9]\d{3} ?(?!SA|SD|SS)[A-Z]{2}\b(?=\s+[A-Z][a-z])", RegexOptions.Compiled);
    private static readonly Regex RxPostcodeTown = new(@"\b(?:D-|F-|A-|CH-|NL-)?\d{4,5}(?: ?[A-Z]{2})?\s+(?<town>[A-Z][\p{L}\-]+(?:\s+(?:am|an|der|im|sur|[A-Z][\p{L}\-]+))?)(?=\s*$|,)", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex RxStreet = new(
        @"(?<![\p{L}\d])(?:\d{1,5}[A-Za-z]?(?:\s*[-–]\s*\d{1,5})?,?\s+)(?<street>(?:[A-Z][\p{L}'\-]+\s+){0,3}?(?:[A-Z][\p{L}'\-]+)\s+(?i:" + StreetSuffixPattern + @"))(?![\p{L}])\.?" +
        @"|(?<street>[A-Z][\p{L}\-]*(?:straße|strasse|weg|gasse|allee|platz|gracht|straat|laan|plein|kade|singel|dijk|vej|gade|gatan|vägen|veien|gata))\s+\d{1,4}[a-zA-Z]?\b",
        RegexOptions.Compiled);
    private static readonly Regex RxTitledName = new(
        @"\b(?:Mr|Mrs|Ms|Miss|Mx|Dr|Prof|Sir|Dame|Lady|Lord|Herr|Frau|Mme|Mlle|MR|MRS|MS|MISS|DR)\.?\s+(?<n>(?:[A-Z][\p{L}'\-]+|[A-Z]\.?)(?:[ \t]+(?:[A-Z][\p{L}'\-]+|[A-Z]\.?)){0,3})",
        RegexOptions.Compiled);
    private static readonly Regex RxLabelName = new(
        @"^\s*(?<label>(?i:account\s+(?:name|holder)|name\s+on\s+(?:card|account)|(?:customer|client|member|employee|patient|tenant|applicant|borrower|cardholder|beneficiary|payee|contact)\s*name|name|customer|client|payee|beneficiary|prepared\s+for|bill(?:ed)?\s+to|ship(?:ped)?\s+to|sold\s+to|invoice\s+to|attn|attention|borrower|applicant|cardholder|tenant|landlord|policy\s*holder|insured|patient|dear|signed|signature|employee|recipient|account\s+owner))\s*[:,\-]?(?:\s+|$)",
        RegexOptions.Compiled);
    private static readonly Regex RxNameWords = new(@"(?:(?:Mr|Mrs|Ms|Miss|Mx|Dr|Prof|MR|MRS|MS|DR)\.?\s+)?(?:[A-Z][\p{L}'\-]+|[A-Z]\.?)(?:[ \t]+(?:[A-Z][\p{L}'\-]+|[A-Z]\.?)){0,3}", RegexOptions.Compiled);
    private static readonly Regex RxCompany = new(
        @"(?<core>(?:[A-Z][\p{L}\d&'\-]*[ \t]+|&[ \t]+){1,5})(?<sfx>" + CompanySuffixPattern + @")(?![\p{L}])", RegexOptions.Compiled);
    private static readonly Regex RxCompanyEnd = new(@"\b(?:" + CompanySuffixPattern + @")\.?\s*$", RegexOptions.Compiled);
    private static readonly Regex RxBankName = new(
        @"(?<core>(?:[A-Z][\p{L}'\-]+[ \t]+){1,3})(?<sfx>Bank|BANK|Building Society|BUILDING SOCIETY|Credit Union|CREDIT UNION|Savings Bank|Banking)(?![\p{L}])", RegexOptions.Compiled);
    private static readonly Regex RxTransactionName = new(@"\b(?:FROM|TO|PAYEE|ORDER|BENEFICIARY|BY ORDER OF)[ \t]+(?<n>(?:[A-Z][ \t]+)?[A-Z]{2,}(?:[ \t]+[A-Z]{2,}){0,3})", RegexOptions.Compiled);
    private static readonly Regex RxKnownFirstLast = new(@"\b(?<first>[A-Z][a-z]+|[A-Z]{2,})(?:[ \t]+[A-Z]\.?)?[ \t]+(?<last>[A-Z][a-z'\-]+(?:-[A-Z][a-z]+)?|[A-Z]{2,})\b", RegexOptions.Compiled);
    private static readonly Regex RxWord = new(@"(?<![\p{L}\d@.])[\p{L}]+(?![\p{L}\d@])", RegexOptions.Compiled);
    private static readonly Regex RxCode = new(@"(?<![\p{L}\d])(?=[\p{L}\-]*\d)(?=[\d\-]*\p{L})[\p{L}\d]+(?:-[\p{L}\d]+)*(?![\p{L}\d])", RegexOptions.Compiled);
    private static readonly Regex RxOrdinal = new(@"^\d+(?:st|nd|rd|th|ST|ND|RD|TH)$", RegexOptions.Compiled);
    private static readonly Regex RxNumber = new(@"\d+(?:[,.'’]\d+)*", RegexOptions.Compiled);

    private static readonly Dictionary<string, int> IbanLengths = new()
    {
        ["AD"] = 24, ["AE"] = 23, ["AT"] = 20, ["BE"] = 16, ["BG"] = 22, ["CH"] = 21, ["CY"] = 28, ["CZ"] = 24, ["DE"] = 22, ["DK"] = 18,
        ["EE"] = 20, ["ES"] = 24, ["FI"] = 18, ["FR"] = 27, ["GB"] = 22, ["GI"] = 23, ["GR"] = 27, ["HR"] = 21, ["HU"] = 28, ["IE"] = 22,
        ["IS"] = 26, ["IT"] = 27, ["LI"] = 21, ["LT"] = 20, ["LU"] = 20, ["LV"] = 21, ["MC"] = 27, ["MT"] = 31, ["NL"] = 18, ["NO"] = 15,
        ["PL"] = 28, ["PT"] = 25, ["RO"] = 24, ["SA"] = 24, ["SE"] = 24, ["SI"] = 19, ["SK"] = 24, ["SM"] = 27, ["TR"] = 26,
    };

    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase)
        { "Mr", "Mrs", "Ms", "Miss", "Mx", "Dr", "Prof", "Sir", "Dame", "Lady", "Lord", "Herr", "Frau", "Mme", "Mlle", "Rev", "Hon" };

    private static readonly HashSet<string> CurrencyCodes = new(StringComparer.Ordinal)
        { "USD", "EUR", "GBP", "CHF", "JPY", "CAD", "AUD", "NZD", "SEK", "NOK", "DKK", "PLN", "CZK", "HUF", "INR", "CNY", "HKD", "SGD", "ZAR", "MXN", "BRL" };

    private static readonly HashSet<string> CompanyLeadStop = new(StringComparer.OrdinalIgnoreCase)
        { "The", "By", "From", "To", "At", "Pay", "Paid", "Salary", "Payment", "Payments", "Card", "Direct", "Debit", "Transfer", "Standing", "Order", "Faster", "Bill", "Dear", "Via", "And", "Of", "For", "Registered", "Questions", "Please", "International", "Call" };

    private static readonly HashSet<string> GenericCompanyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bank", "Banking", "Federal", "National", "Savings", "Building", "Society", "Credit", "Union", "Trust", "Group", "Holdings", "Services", "Service",
        "Consulting", "Partners", "Solutions", "Systems", "Technologies", "Technology", "Trading", "Insurance", "Capital", "Finance", "Financial",
        "Engineering", "Design", "Studio", "Studios", "Media", "Digital", "Global", "International", "Industries", "Enterprises", "Investments",
        "Properties", "Property", "Management", "Logistics", "Foods", "Energy", "Health", "Healthcare", "Legal", "Law", "Associates", "Company",
        "Co", "Corporation", "Personal", "Private", "Retail", "Software", "Labs", "Agency", "Construction", "Motors", "and", "of", "the", "&",
    };

    private static readonly HashSet<string> BankingTerms = new(StringComparer.Ordinal)
    {
        "REF", "REFERENCE", "RENT", "SAVINGS", "LTD", "PLC", "LLC", "INC", "PAYMENT", "PAYMENTS", "CARD", "DIRECT", "DEBIT", "CREDIT", "TRANSFER", "STANDING",
        "ORDER", "SALARY", "ATM", "WITHDRAWAL", "FASTER", "BILL", "LOAN", "MORTGAGE", "ACCOUNT", "INTEREST", "CHARGE", "CHARGES", "FEE", "FEES",
        "REFUND", "CASH", "DEPOSIT", "CHEQUE", "CHECK", "BACS", "CHAPS", "SEPA", "SWIFT", "ONLINE", "MOBILE", "BANKING", "THE", "AND", "FOR", "VIA",
        "POS", "CONTACTLESS", "PURCHASE", "OPENING", "CLOSING", "BALANCE", "BROUGHT", "FORWARD", "CARRIED", "TOTAL", "INVOICE", "BANK", "TFR",
        "FROM", "TO", "DD", "SO", "BGC", "FPI", "FPO", "VIS", "BP", "CR", "DR", "NOV", "DEC", "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT",
        "HIGH", "ST", "STREET", "ROAD", "LONDON", "WITH", "THANK", "YOU", "IBAN", "BIC", "SORT", "CODE", "NUMBER", "DATE", "AMOUNT", "DESCRIPTION",
        "PAID", "OUT", "IN", "MONEY", "STATEMENT", "PERIOD", "OVERDRAFT", "LIMIT", "PAGE", "OF", "NO", "NUM", "ID", "VAT", "TAX", "NET", "GROSS",
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Account", "Accounts", "Details", "Detail", "Number", "No", "Date", "Dates", "Statement", "Period", "Balance", "Total", "Amount", "Bank", "Street",
        "Road", "Page", "Invoice", "Customer", "Name", "Address", "Phone", "Telephone", "Email", "Sort", "Code", "Reference", "Ref", "Due", "Payment",
        "Opening", "Closing", "Money", "Paid", "Description", "Card", "Your", "Thank", "Thanks", "Dear", "Questions", "Regards", "Sincerely", "Summary",
        "Transactions", "Transaction", "Limited", "Ltd", "Plc", "Inc", "Group", "Overdraft", "Limit", "Interest", "Rate", "Credit", "Debit", "Subtotal",
        "Tax", "Sales", "Qty", "Quantity", "Price", "Unit", "Item", "Items", "Bill", "Ship", "To", "From", "For", "And", "The", "Of", "ID", "Pay", "Due",
        "Please", "Note", "Notes", "Terms", "Conditions", "Customer", "Client", "Contact", "Support", "Help", "Services", "Service", "Office",
        "Personal", "Business", "Private", "Branch", "Registered", "England", "Wales", "Scotland", "United", "Kingdom", "States", "America",
        "Authority", "Regulation", "Financial", "Conduct", "Prudential", "Authorised", "Authorized", "Signature", "Signed", "Officer", "Manager",
        "Director", "Lending", "Loan", "Offer", "Agreement", "Remaining", "Monthly", "Annual", "Month", "Year", "Week", "Day", "Today", "Tomorrow",
        "Online", "Mobile", "Banking", "Holder", "Owner", "IBAN", "BIC", "SWIFT", "Swift", "Iban", "Bic", "VAT", "Net", "Gross", "Fee", "Fees",
        "Charges", "Charge", "Deposit", "Withdrawal", "Transfer", "Direct", "Standing", "Order", "Salary", "Rent", "Savings", "Current", "Joint",
        "Brought", "Forward", "Carried", "Grove", "Lane", "Avenue", "Drive", "Close", "Court", "Plaza", "Suite", "Flat", "Apartment", "Floor",
        "Building", "Studio", "Design", "Engineering", "Upon", "Thames", "North", "South", "East", "West", "Central", "New", "Old", "Great", "Little",
        "All", "Any", "Our", "We", "You", "Hello", "Hi", "Welcome", "Re", "Subject", "Attn", "Attention", "Website", "Web", "Fax", "Mobile", "Tel",
    };

    // Common first names, used to spot "Firstname Lastname" in free text.
    private static readonly HashSet<string> KnownFirstNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "James", "John", "Robert", "Michael", "William", "David", "Richard", "Joseph", "Thomas", "Charles", "Christopher", "Daniel", "Matthew", "Anthony",
        "Mark", "Donald", "Steven", "Paul", "Andrew", "Joshua", "Kenneth", "Kevin", "Brian", "George", "Timothy", "Ronald", "Edward", "Jason", "Jeffrey",
        "Ryan", "Jacob", "Gary", "Nicholas", "Eric", "Jonathan", "Stephen", "Larry", "Justin", "Scott", "Brandon", "Benjamin", "Samuel", "Gregory",
        "Alexander", "Frank", "Patrick", "Raymond", "Jack", "Dennis", "Jerry", "Tyler", "Aaron", "Jose", "Adam", "Nathan", "Henry", "Douglas", "Zachary",
        "Peter", "Kyle", "Noah", "Ethan", "Jeremy", "Walter", "Christian", "Keith", "Roger", "Terry", "Austin", "Sean", "Gerald", "Carl", "Harold",
        "Dylan", "Arthur", "Lawrence", "Jordan", "Jesse", "Bryan", "Billy", "Bruce", "Gabriel", "Joe", "Logan", "Alan", "Juan", "Albert", "Willie",
        "Elijah", "Wayne", "Randy", "Vincent", "Mason", "Roy", "Ralph", "Bobby", "Russell", "Bradley", "Philip", "Eugene", "Oliver", "Harry", "Charlie",
        "Oscar", "Leo", "Archie", "Alfie", "Freddie", "Theo", "Arlo", "Finley", "Isaac", "Lucas", "Max", "Tommy", "Toby", "Reuben", "Hugo", "Louis",
        "Mary", "Patricia", "Jennifer", "Linda", "Elizabeth", "Barbara", "Susan", "Jessica", "Sarah", "Karen", "Lisa", "Nancy", "Betty", "Margaret",
        "Sandra", "Ashley", "Kimberly", "Emily", "Donna", "Michelle", "Carol", "Amanda", "Dorothy", "Melissa", "Deborah", "Stephanie", "Rebecca",
        "Sharon", "Laura", "Cynthia", "Kathleen", "Amy", "Angela", "Shirley", "Anna", "Brenda", "Pamela", "Emma", "Nicole", "Helen", "Samantha",
        "Katherine", "Christine", "Debra", "Rachel", "Carolyn", "Janet", "Catherine", "Maria", "Heather", "Diane", "Ruth", "Julie", "Olivia", "Joyce",
        "Virginia", "Victoria", "Kelly", "Lauren", "Christina", "Joan", "Evelyn", "Judith", "Megan", "Andrea", "Cheryl", "Hannah", "Jacqueline",
        "Martha", "Gloria", "Teresa", "Ann", "Sara", "Madison", "Frances", "Kathryn", "Janice", "Jean", "Abigail", "Alice", "Julia", "Judy", "Sophia",
        "Grace", "Denise", "Amber", "Doris", "Marilyn", "Danielle", "Beverly", "Isabella", "Theresa", "Diana", "Natalie", "Brittany", "Charlotte",
        "Marie", "Kayla", "Alexis", "Lori", "Amelia", "Isla", "Ava", "Mia", "Ivy", "Lily", "Freya", "Florence", "Poppy", "Ella", "Evie", "Rosie",
        "Sienna", "Matilda", "Elsie", "Phoebe", "Daisy", "Chloe", "Lucy", "Ruby", "Harriet", "Imogen", "Jessica", "Holly", "Zara", "Esme", "Maya",
        "Priya", "Aisha", "Fatima", "Mohammed", "Muhammad", "Ahmed", "Ali", "Omar", "Hassan", "Yusuf", "Ibrahim", "Raj", "Rahul", "Arjun", "Amit",
        "Sanjay", "Anil", "Sunil", "Deepak", "Vikram", "Ravi", "Neha", "Pooja", "Anjali", "Divya", "Sunita", "Wei", "Li", "Ming", "Hiroshi", "Yuki",
        "Kenji", "Hans", "Klaus", "Jurgen", "Stefan", "Andreas", "Markus", "Thomas", "Helena", "Ingrid", "Ursula", "Petra", "Sabine", "Monika",
        "Pierre", "Jean", "Jacques", "Michel", "Philippe", "Nicolas", "Camille", "Sophie", "Isabelle", "Nathalie", "Giovanni", "Marco", "Luca",
        "Giuseppe", "Francesca", "Giulia", "Alessandro", "Carlos", "Miguel", "Javier", "Pablo", "Carmen", "Lucia", "Elena", "Sofia", "Pedro", "Joao",
        "Ana", "Tomasz", "Piotr", "Krzysztof", "Agnieszka", "Katarzyna", "Magdalena", "Jan", "Lars", "Erik", "Sven", "Astrid", "Ingrid", "Sigrid",
        "Sean", "Liam", "Conor", "Ciaran", "Niamh", "Siobhan", "Aoife", "Dana", "Marcus", "Priyanka", "Jonas", "Lukas", "Finn", "Emil", "Leon",
        "Paula", "Oskar", "Dawn", "Gail", "Wendy", "Tracy", "Tracey", "Joanne", "Claire", "Clare", "Louise", "Gemma", "Kirsty", "Fiona", "Morag",
        "Alison", "Gillian", "Hazel", "Jill", "Kate", "Katie", "Jane", "Sue", "Liz", "Beth", "Ellie", "Molly", "Abby", "Megan", "Bethany", "Natasha",
        "Neil", "Ian", "Graham", "Stuart", "Craig", "Gavin", "Darren", "Wayne", "Lee", "Dean", "Shaun", "Martin", "Simon", "Nigel", "Colin", "Derek",
        "Trevor", "Barry", "Malcolm", "Gordon", "Duncan", "Hamish", "Angus", "Alastair", "Rory", "Callum", "Jamie", "Ross", "Euan", "Fraser",
    };

    private static readonly string[] UkTowns =
    {
        "Ashbourne", "Bramley", "Chesterford", "Dunmore", "Elmbridge", "Fairford", "Glenholme", "Harrowgate", "Ivybridge", "Kingsmere", "Larkhill",
        "Marlowe", "Northwick", "Oakhampton", "Pembury", "Queensbury", "Redcliffe", "Stowmarket", "Thornbury", "Upwell", "Wexcombe", "Yardley",
        "Ashby Green", "Bishops Hollow", "Castle Ferring", "Little Wenham", "Market Deeping", "Newton Abbey", "St Aldwyn",
    };

    private static readonly string[] EuroTowns =
    {
        "Aldenburg", "Bergheim", "Dornstadt", "Feldkirch", "Hagenau", "Lindau", "Mittelbach", "Neustadt", "Rosenthal", "Steinfeld", "Waldkirch",
        "Valmont", "Beaulieu", "Montclair", "Rivière", "Castelnovo", "Villanova", "Torrealta", "Santa Elvira", "Bergen op Zee",
    };
}
