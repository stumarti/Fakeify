using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fakeify.Core;

/// <summary>
/// Turns one real value into a fake value of the same kind (email → email, date → date in the same format,
/// number → number with the same shape, and so on). The optional key (column, property, element or attribute name)
/// is used as a hint, so "first_name": "Bob" becomes another first name instead of a random word.
/// </summary>
public sealed class ValueFaker
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly Random _rng;
    internal Random Rng => _rng;
    private readonly bool _consistent;
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

    public int ReplacedCount { get; private set; }

    /// <summary>When true, keys/headers/labels are never changed (see <see cref="FakeOptions.PreserveKeys"/>).</summary>
    public bool PreserveKeys { get; }

    /// <summary>The options this faker was created with (aggressiveness switches etc.).</summary>
    public FakeOptions Options { get; }

    private readonly HashSet<string> _usedKeyNames = new(StringComparer.Ordinal);

    public ValueFaker(FakeOptions options)
    {
        _rng = options.Seed is int s ? new Random(s) : new Random();
        _consistent = options.ConsistentValues;
        PreserveKeys = options.PreserveKeys;
        Options = options;
    }

    /// <summary>
    /// Fake a key (property name, YAML/INI key) — only when keys aren't preserved and the key is itself data
    /// (an email, ID, UUID, date, IP, phone…). Always consistent so references to the same key still match.
    /// </summary>
    public string FakeKey(string key)
    {
        bool rename = Options.RenameAllKeys && key.Trim().Length > 0;
        if (!rename && (PreserveKeys || !LooksLikeDataKey(key))) return key;
        // Keys are always mapped consistently (even when values aren't), or the structure would fall apart.
        string cacheKey = "#key\u0001" + key;
        if (_cache.TryGetValue(cacheKey, out var cached)) return Count(key, cached);
        string fake = LooksLikeDataKey(key) ? (LooksNumeric(key) ? FakeNumber(key, "id") : FakeString(key, ""))
                                            : RenameIdentifier(key);
        // Two different keys must never end up with the same name.
        string unique = fake;
        for (int n = 2; !_usedKeyNames.Add(unique); n++) unique = fake + (fake.Contains('_') || fake.All(c => !char.IsUpper(c)) ? "_" : "") + n;
        _cache[cacheKey] = unique;
        return Count(key, unique);
    }

    /// <summary>first_name → maple_river, lastLogin → cedarBridge, Customer-ID → Amber-Lake: same style, same word count.</summary>
    private string RenameIdentifier(string key)
    {
        var words = Regex.Matches(key, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+").Select(m => m.Value).ToList();
        if (words.Count == 0) return CharShape(key);
        var fresh = words.Select(w => w.All(char.IsDigit) ? DigitShape(w) : PickBySize(Data.Words.Where(x => x.Length >= 3).ToArray(), w.Length)).ToList();
        // Re-apply the original separators and casing word by word.
        var sb = new StringBuilder();
        int pos = 0;
        for (int i = 0; i < words.Count; i++)
        {
            int at = key.IndexOf(words[i], pos, StringComparison.Ordinal);
            sb.Append(key, pos, at - pos);
            sb.Append(MatchCase(words[i], fresh[i]));
            pos = at + words[i].Length;
        }
        sb.Append(key, pos, key.Length - pos);
        return sb.ToString();
    }

    public static bool LooksLikeDataKey(string key)
    {
        string k = key.Trim();
        if (k.Length == 0) return false;
        return RxEmail.IsMatch(k) || RxUuid.IsMatch(k) || RxIpv4.IsMatch(k) || RxUrl.IsMatch(k)
            || Regex.IsMatch(k, @"^\+?[\d\s().\-]{7,}$")                       // phone
            || Regex.IsMatch(k, @"^\d{4}-\d{2}-\d{2}")                          // date
            || Regex.IsMatch(k, @"^-?\d+(\.\d+)?$")                             // 1042
            || Regex.IsMatch(k, @"^[A-Za-z]{1,6}[-_]?\d{3,}$");                  // C-5521, user_88123
    }

    // ───────────────────────────── public entry points ─────────────────────────────

    /// <summary>Fake any scalar value given as text.</summary>
    public string Fake(string value, string? key = null)
    {
        if (string.IsNullOrWhiteSpace(value) || IsNullWord(value)) return value;

        // Leading/trailing whitespace is kept exactly as it was.
        int lead = value.Length - value.TrimStart().Length;
        int trail = value.Length - value.TrimEnd().Length;
        string core = value.Trim();
        if (lead > 0 || trail > 0)
            return value[..lead] + Fake(core, key) + value[(value.Length - trail)..];

        string hint = NormalizeKey(key);

        // Numbers and booleans are not cached: mapping every "1" to the same value would look unnatural.
        if (TryBool(core, out var b)) return Options.ReplaceBooleans ? Count(core, b) : core;
        if (LooksNumeric(core))
        {
            if (!Options.ReplaceSmallNumbers && !IsIdKey(hint) && Regex.IsMatch(core, @"^[+-]?(?:\d|10)$")) return core;
            // IDs are cached so foreign keys and WHERE clauses still line up.
            if (!_consistent || !IsIdKey(hint)) return Count(core, FakeNumber(core, key));
            string idKey = "#id\u0001" + core;
            if (!_cache.TryGetValue(idKey, out var fakeId)) _cache[idKey] = fakeId = FakeNumber(core, key);
            return Count(core, fakeId);
        }

        string cacheKey = hint + "\u0001" + core;
        if (_consistent && _cache.TryGetValue(cacheKey, out var cached)) return Count(core, cached);

        string fake = FakeString(core, hint);
        if (_consistent) _cache[cacheKey] = fake;
        return Count(core, fake);
    }

    /// <summary>Fake a number literal and keep it a valid number of the same shape (int stays int, 2 decimals stay 2 decimals).</summary>
    public string FakeNumber(string text, string? key = null)
    {
        string hint = NormalizeKey(key);
        string t = text.Trim();

        // Unix timestamps (seconds or milliseconds) on time-like keys.
        if (Regex.IsMatch(t, @"^\d{10}$|^\d{13}$") && (IsTimeKey(hint) || LooksLikeEpoch(t)))
        {
            bool ms = t.Length == 13;
            long v = long.Parse(t, Inv);
            var dt = ms ? DateTimeOffset.FromUnixTimeMilliseconds(v) : DateTimeOffset.FromUnixTimeSeconds(v);
            var shifted = ShiftDate(dt.UtcDateTime);
            var off = new DateTimeOffset(DateTime.SpecifyKind(shifted, DateTimeKind.Utc));
            return ms ? off.ToUnixTimeMilliseconds().ToString(Inv) : off.ToUnixTimeSeconds().ToString(Inv);
        }

        var m = Regex.Match(t, @"^([+-]?)(\d[\d,_ ]*)(?:\.(\d+))?([eE][+-]?\d+)?(%?)$");
        if (!m.Success) return DigitShape(t);

        string sign = m.Groups[1].Value;
        string intPart = m.Groups[2].Value;
        string frac = m.Groups[3].Value;
        string exp = m.Groups[4].Value;
        string pct = m.Groups[5].Value;
        string digitsOnly = Regex.Replace(intPart, @"[,_ ]", "");
        bool hasFrac = m.Groups[3].Success;
        decimal.TryParse(digitsOnly + (hasFrac ? "." + frac : ""), NumberStyles.Number, Inv, out var orig);

        // Domain-aware ranges.
        if (hint.Contains("latitude") || hint is "lat")
            return FormatLike(sign == "-" || orig < 0 ? -1 : 1, RandDec(-90, 90), frac.Length, allowSignChange: true);
        if (hint.Contains("longitude") || hint is "lng" or "lon" or "long")
            return FormatLike(1, RandDec(-180, 180), frac.Length, allowSignChange: true);
        if (hint is "age" || hint.EndsWith("age") && !hint.Contains("page") && !hint.Contains("percentage") && !hasFrac && digitsOnly.Length <= 3)
            return sign + _rng.Next(18, 90).ToString(Inv);
        if ((hint is "year" || hint.EndsWith("year")) && digitsOnly.Length == 4 && !hasFrac)
            return _rng.Next(1975, 2031).ToString(Inv);
        if ((hint is "month") && digitsOnly.Length <= 2 && !hasFrac)
            return Pad(_rng.Next(1, 13), digitsOnly.Length);
        if ((hint is "day") && digitsOnly.Length <= 2 && !hasFrac)
            return Pad(_rng.Next(1, 29), digitsOnly.Length);
        if ((hint is "hour") && digitsOnly.Length <= 2 && !hasFrac)
            return Pad(_rng.Next(0, 24), digitsOnly.Length);
        if ((hint is "minute" or "second" or "minutes" or "seconds") && digitsOnly.Length <= 2 && !hasFrac)
            return Pad(_rng.Next(0, 60), digitsOnly.Length);
        if ((hint.Contains("rating") || hint.Contains("stars") || hint.Contains("score")) && orig <= 5 && orig >= 0)
            return hasFrac ? (Math.Round((decimal)(_rng.NextDouble() * 4 + 1), frac.Length)).ToString("F" + frac.Length, Inv) : _rng.Next(1, 6).ToString(Inv);

        // Leading zeros (zip codes, codes) → keep digit-for-digit shape.
        if (digitsOnly.Length > 1 && digitsOnly[0] == '0' && !hasFrac)
            return sign + DigitShape(intPart) + pct;

        string newInt;
        if (!hasFrac && digitsOnly.Length == 1)
        {
            // Small integers: 0/1 flags stay 0/1, other single digits stay single digits.
            newInt = IsIdKey(hint) ? _rng.Next(1, 10).ToString(Inv)
                : digitsOnly is "0" or "1" ? _rng.Next(0, 2).ToString(Inv) : _rng.Next(2, 10).ToString(Inv);
        }
        else if (digitsOnly.Length == 1)
        {
            newInt = _rng.Next(0, 10).ToString(Inv);
        }
        else
        {
            var sb = new StringBuilder();
            sb.Append((char)('1' + _rng.Next(9)));
            for (int i = 1; i < digitsOnly.Length; i++) sb.Append((char)('0' + _rng.Next(10)));
            newInt = sb.ToString();
        }

        // Re-insert thousands separators where they were.
        if (intPart.Length != digitsOnly.Length)
        {
            char sep = intPart.First(c => c is ',' or '_' or ' ');
            newInt = GroupThousands(newInt, sep);
        }

        string newFrac = "";
        if (hasFrac)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < frac.Length; i++) sb.Append((char)('0' + _rng.Next(10)));
            newFrac = "." + sb;
        }

        return sign + newInt + newFrac + exp + pct;
    }

    /// <summary>Return a random boolean literal in the same spelling/case as the original.</summary>
    public string FakeBoolLiteral(string literal)
    {
        if (!Options.ReplaceBooleans) return literal;
        TryBool(literal, out var r);
        return Count(literal, r);
    }

    // ───────────────────────────── string detection ─────────────────────────────

    private string FakeString(string v, string hint)
    {
        // 1. Value-shape detection (strong signals first).
        // Technical values that carry no personal data stay as they are: MIME types, charsets.
        if (RxMime.IsMatch(v)) return v;
        if (RxUuid.IsMatch(v)) return FakeUuid(v);
        if (RxEmail.IsMatch(v)) return FakeEmail(v);
        if (RxUrl.IsMatch(v)) return FakeUrl(v);
        if (RxIpv4.IsMatch(v)) return $"{_rng.Next(10, 223)}.{_rng.Next(0, 256)}.{_rng.Next(0, 256)}.{_rng.Next(1, 255)}";
        if (RxIpv6.IsMatch(v) && v.Contains(':') && v.Count(c => c == ':') >= 2) return HexShape(v);
        if (RxMac.IsMatch(v)) return HexShape(v);
        if (TryFakeDate(v, out var date)) return date;
        if (RxTime.IsMatch(v)) return FakeTime(v);
        if (RxHexColor.IsMatch(v)) return "#" + RandomHex(v.Length - 1, char.IsUpper(v.Where(char.IsLetter).DefaultIfEmpty('a').First()));
        if (RxCard.IsMatch(v) && LuhnValid(Digits(v))) return FakeCard(v);
        if (RxSsn.IsMatch(v)) return DigitShape(v);
        if (RxPhone.IsMatch(v) && Digits(v).Length >= 7 && (hint.Contains("phone") || hint.Contains("mobile") || hint.Contains("tel") || hint.Contains("fax") || v.StartsWith('+') || v.Contains('(') || Regex.IsMatch(v, @"\d[\s.\-]\d")))
            return FakePhone(v);
        if (RxMoney.IsMatch(v)) return FakeMoneyLike(v);
        if (RxJwt.IsMatch(v)) return string.Join('.', v.Split('.').Select(p => RandomFromCharset(p, Base64UrlChars)));

        // 2. Enum-like values (status, role, gender …): swap within the same group.
        var group = Data.EnumGroups.FirstOrDefault(g => g.Contains(v.ToLowerInvariant()));
        if (group != null) return Options.ReplaceEnums ? MatchCase(v, Pick(group)) : v;

        // 3. Key-hint driven semantic fakes.
        var semantic = FakeByKey(v, hint);
        if (semantic != null) return semantic;

        // 4. Secrets / hashes / tokens.
        if (RxHex.IsMatch(v) && v.Length >= 16) return RandomHex(v.Length, v.Any(char.IsUpper) && !v.Any(char.IsLower));
        if (v.Length >= 20 && !v.Contains(' ') && RxTokenish.IsMatch(v)) return RandomFromCharset(v, null);

        // 5. Codes with digits ("INV-2024-0042", "AB12CD") → keep letters (usually a type prefix), new digits.
        if (v.Any(char.IsDigit) && !v.Contains(' ')) return Options.ReplaceCodePrefixes ? CharShape(v) : DigitShape(v);

        // 6. Two or three capitalised words with no other hint → probably a person's name.
        if (Regex.IsMatch(v, @"^[A-Z][a-z]+(?: [A-Z]\.?)? [A-Z][a-z]+(?:-[A-Z][a-z]+)?$") && IsNameyKey(hint))
            return FullName(v);

        // 7. Free text: replace word-by-word keeping capitalisation, punctuation and length roughly the same.
        return FakeText(v);
    }

    private string? FakeByKey(string v, string k)
    {
        if (k.Length == 0) return null;

        if (k is "firstname" or "fname" or "givenname" or "forename" or "first") return MatchCase(v, Pick(Data.FirstNames));
        if (k is "lastname" or "lname" or "surname" or "familyname" or "last") return MatchCase(v, Pick(Data.LastNames));
        if (k is "middlename" or "middle") return v.Length <= 2 ? ((char)('A' + _rng.Next(26))) + (v.EndsWith('.') ? "." : "") : MatchCase(v, Pick(Data.FirstNames));
        if (k is "initials") return CharShape(v);
        if (k is "username" or "login" or "handle" or "nickname" or "screenname" || (k is "user" or "userid" && !v.Any(char.IsDigit)))
            return Username(v);
        if (k is "name" or "fullname" or "displayname" or "contactname" or "customername" or "customer" or "author" or "owner"
            or "employee" or "employeename" or "person" or "assignee" or "reporter" or "sender" or "recipient" or "manager"
            or "createdby" or "updatedby" or "modifiedby" || k.EndsWith("fullname") || k.EndsWith("personname"))
        {
            int words = v.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            // Only "Sarah Connor"-shaped values are names; "Leather-bound journal" under a "name" key is not a person.
            bool personShaped = Regex.IsMatch(v, @"^[\p{L}'.\- ,]+$")
                && v.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).All(w => char.IsUpper(w[0]) || w is "van" or "von" or "de" or "da" or "del" or "di" or "le" or "la" or "bin" or "al");
            if (words >= 2 && personShaped) return FullName(v);
            if (k is "name") return FakeText(v);
            return MatchCase(v, Pick(Data.FirstNames));
        }
        if (k.Contains("company") || k.Contains("organization") || k.Contains("organisation") || k is "org" or "employer" or "vendor" or "supplier" or "business" or "brand" or "manufacturer" or "publisher")
            return Company();
        if (k.Contains("jobtitle") || k is "position" or "role" && v.Contains(' ') || k is "occupation" or "profession" or "designation")
            return Pick(Data.JobTitles);
        if (k is "city" or "town" or "locality" || k.EndsWith("city")) return Pick(Data.Cities);
        if (k is "state" or "province" or "region" or "county" || k.EndsWith("state") && !k.Contains("status"))
            return v.Length == 2 ? Pick(Data.StateCodes) : Pick(Data.States);
        if (k is "country" or "nation" || k.EndsWith("country") || k is "countrycode")
            return v.Length switch { 2 => Pick(Data.CountryCodes2), 3 => Pick(Data.CountryCodes3), _ => Pick(Data.Countries) };
        if (k is "zip" or "zipcode" or "postal" or "postalcode" or "postcode" || k.EndsWith("zip") || k.EndsWith("postalcode")) return CharShape(v);
        if (k is "street" or "address" or "address1" or "addressline1" or "streetaddress" or "line1" or "addr" or "addressline" || k.EndsWith("street") || k.EndsWith("address") && !k.Contains("email") && !k.Contains("ip") && !k.Contains("mac"))
        {
            if (v.Contains(',')) return $"{_rng.Next(10, 9999)} {Pick(Data.StreetNames)} {Pick(Data.StreetSuffixes)}, {Pick(Data.Cities)}";
            return $"{_rng.Next(10, 9999)} {Pick(Data.StreetNames)} {Pick(Data.StreetSuffixes)}";
        }
        if (k is "address2" or "addressline2" or "line2" or "suite" or "apt" or "unit") return CharShape(v);
        if (k.Contains("domain") || k is "host" or "hostname" or "server") return $"{Pick(Data.Words)}{Pick(Data.Words)}.{Pick(Data.Tlds)}";
        if (k.Contains("password") || k.Contains("passwd") || k.Contains("secret") || k.Contains("token") || k.Contains("apikey")
            || k.Contains("accesskey") || k is "key" or "hash" or "salt" or "signature" or "pin" or "otp" or "nonce" || k.EndsWith("key") && !k.Contains("monkey"))
            return RandomFromCharset(v, null);
        if (k is "color" or "colour" || k.EndsWith("color") || k.EndsWith("colour")) return MatchCase(v, Pick(Data.Colors));
        if (k is "product" or "productname" or "item" or "itemname" or "sku" && !v.Any(char.IsDigit) || k.EndsWith("productname"))
            return $"{Pick(Data.ProductAdjectives)} {Pick(Data.ProductNouns)}";
        if (k is "title" or "subject" or "headline" or "heading" or "caption" or "label" or "summary")
            return TitleCaseIfNeeded(v, LoremWords(Math.Max(1, WordCount(v))));
        if (k.Contains("description") || k.Contains("comment") || k.Contains("note") || k.Contains("message") || k.Contains("bio")
            || k is "text" or "body" or "content" or "details" or "remarks" or "reason" or "review" or "feedback" or "answer" or "question" or "msg" or "detail")
            return FakeText(v, useLorem: true);
        return null;
    }

    // ───────────────────────────── generators ─────────────────────────────

    private string FullName(string original)
    {
        var parts = original.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool lastFirst = original.Contains(',');
        string first = Pick(Data.FirstNames), last = Pick(Data.LastNames);
        string result;
        if (lastFirst) result = $"{last}, {first}";
        else if (parts.Length >= 3) result = $"{first} {(char)('A' + _rng.Next(26))}. {last}";
        else result = $"{first} {last}";
        if (original == original.ToUpperInvariant()) result = result.ToUpperInvariant();
        else if (original == original.ToLowerInvariant()) result = result.ToLowerInvariant();
        return result;
    }

    private string Username(string original)
    {
        string first = Pick(Data.FirstNames).ToLowerInvariant(), last = Pick(Data.LastNames).ToLowerInvariant();
        string sep = original.Contains('.') ? "." : original.Contains('_') ? "_" : original.Contains('-') ? "-" : "";
        string u = _rng.Next(3) switch
        {
            0 => first + sep + last,
            1 => first[0] + sep + last,
            _ => first + sep + _rng.Next(10, 999),
        };
        if (original.Any(char.IsDigit) && !u.Any(char.IsDigit)) u += _rng.Next(1, 99);
        if (original.StartsWith('@')) u = "@" + u;
        return u;
    }

    private string Company() =>
        _rng.Next(3) == 0
            ? $"{Pick(Data.CompanyWords)} & {Pick(Data.LastNames)}"
            : $"{Pick(Data.CompanyWords)} {Pick(Data.CompanySuffixes)}";

    private string FakeEmail(string v)
    {
        var at = v.LastIndexOf('@');
        string local = v[..at];
        string first = Pick(Data.FirstNames).ToLowerInvariant(), last = Pick(Data.LastNames).ToLowerInvariant();
        string newLocal = local.Contains('.') ? $"{first}.{last}"
            : local.Contains('_') ? $"{first}_{last}"
            : local.Any(char.IsDigit) ? $"{first}{_rng.Next(1, 999)}"
            : $"{first[0]}{last}";
        if (local.Contains('+')) newLocal += "+" + Pick(Data.Words);
        string email = newLocal + "@" + Pick(Data.Domains);
        if (v.Any(char.IsUpper) && v == v.ToUpperInvariant()) email = email.ToUpperInvariant();
        return email;
    }

    private string FakeUrl(string v)
    {
        var m = Regex.Match(v, @"^(?<scheme>[a-zA-Z][\w+.-]*://)?(?<auth>[^@/?#\s]+@)?(?<host>[^/?#:@]+)(?<port>:\d+)?(?<path>/[^?#]*)?(?<query>\?[^#]*)?(?<frag>#.*)?$");
        if (!m.Success) return CharShape(v);
        string scheme = m.Groups["scheme"].Value;
        string host = m.Groups["host"].Value;
        string newHost;
        if (host is "localhost" || RxIpv4.IsMatch(host)) newHost = host;
        else
        {
            var labels = host.Split('.');
            string sub = labels.Length > 2 ? labels[0] switch { "www" => "www.", "api" => "api.", _ => Pick(Data.Words) + "." } : "";
            newHost = $"{sub}{Pick(Data.Words)}{Pick(Data.Words)}.{Pick(Data.Tlds)}";
        }
        string path = m.Groups["path"].Value;
        if (path.Length > 1)
        {
            path = Regex.Replace(path, @"[^/]+", seg =>
            {
                var s = seg.Value;
                var ext = Regex.Match(s, @"\.[A-Za-z0-9]{1,5}$").Value;
                var stem = s[..^ext.Length];
                if (stem.Length == 0) return s;
                if (Options.ReplaceUrlShape) return (stem.All(char.IsDigit) ? DigitShape(stem) : stem.Any(char.IsDigit) ? CharShape(stem) : PickBySize(Data.Words, stem.Length)) + ext;
                if (Regex.IsMatch(stem, @"^v\d+(\.\d+)*$")) return s;
                if (stem.All(char.IsDigit)) return DigitShape(stem) + ext;
                if (RxUuid.IsMatch(stem)) return FakeUuid(stem) + ext;
                if (stem.Any(char.IsDigit)) return CharShape(stem) + ext;
                if (stem.Contains('-')) return string.Join('-', stem.Split('-').Select(_ => Pick(Data.Words))) + ext;
                return (stem.Length <= 3 || stem is "api" or "users" or "items") ? s : Pick(Data.Words) + ext;
            });
        }
        string query = m.Groups["query"].Value;
        if (query.Length > 1) query = "?" + QueryStringFaker.FakePairs(query[1..], this);
        string auth = m.Groups["auth"].Value;
        if (auth.Length > 0)
        {
            var up = auth[..^1].Split(':', 2);
            auth = Username(up[0]).TrimStart('@') + (up.Length > 1 ? ":" + RandomFromCharset(up[1], null) : "") + "@";
        }
        return scheme + auth + newHost + m.Groups["port"].Value + path + query + m.Groups["frag"].Value;
    }

    private string FakeUuid(string v)
    {
        string g = Guid.NewGuid().ToString("N");
        // Use the RNG so seeded runs are reproducible.
        var bytes = new byte[16];
        _rng.NextBytes(bytes);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40); // version 4
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variant
        g = new Guid(bytes).ToString("N");
        int gi = 0;
        var sb = new StringBuilder();
        foreach (var c in v)
        {
            if (Uri.IsHexDigit(c)) { var n = g[gi++ % 32]; sb.Append(char.IsUpper(c) ? char.ToUpperInvariant(n) : n); }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private string FakeCard(string v)
    {
        string digits = Digits(v);
        var sb = new StringBuilder();
        sb.Append(digits[0]); // keep the network (4 = Visa, 5 = Mastercard …)
        for (int i = 1; i < digits.Length - 1; i++) sb.Append((char)('0' + _rng.Next(10)));
        sb.Append(LuhnCheckDigit(sb.ToString()));
        string nd = sb.ToString();
        int di = 0;
        return new string(v.Select(c => char.IsDigit(c) ? nd[di++] : c).ToArray());
    }

    private string FakeMoneyLike(string v)
    {
        // "$1,234.56", "€ 12,50", "USD 99.00", "1.234,56 €" → keep symbols, replace digits, keep separators.
        return Regex.Replace(v, @"\d[\d.,\s']*\d|\d", m =>
        {
            var s = m.Value;
            var sb = new StringBuilder();
            bool first = true;
            foreach (var c in s)
            {
                if (char.IsDigit(c)) { sb.Append(first ? (char)('1' + _rng.Next(9)) : (char)('0' + _rng.Next(10))); first = false; }
                else sb.Append(c);
            }
            return sb.ToString();
        });
    }

    private string FakeTime(string v)
    {
        var m = RxTime.Match(v);
        bool ampm = m.Groups[4].Success;
        int h = ampm ? _rng.Next(1, 13) : _rng.Next(0, 24);
        string hs = m.Groups[1].Value.Length == 2 ? h.ToString("00", Inv) : h.ToString(Inv);
        string res = hs + ":" + _rng.Next(0, 60).ToString("00", Inv);
        if (m.Groups[2].Success) res += ":" + _rng.Next(0, 60).ToString("00", Inv);
        if (m.Groups[3].Success) res += "." + new string(Enumerable.Range(0, m.Groups[3].Value.Length - 1).Select(_ => (char)('0' + _rng.Next(10))).ToArray());
        if (ampm)
        {
            string ap = m.Groups[4].Value;
            string newAp = _rng.Next(2) == 0 ? "AM" : "PM";
            if (ap.Trim().All(char.IsLower)) newAp = newAp.ToLowerInvariant();
            res += (ap.StartsWith(' ') ? " " : "") + newAp;
        }
        if (m.Groups[5].Success) res += m.Groups[5].Value;
        return res;
    }

    // ───────────────────────────── dates ─────────────────────────────

    private static readonly Regex RxIsoDate = new(
        @"^(?<y>\d{4})(?<s>[-/.]?)(?<mo>\d{2})\k<s>(?<d>\d{2})(?:(?<t>[T ])(?<h>\d{2})(?<cs>:?)(?<mi>\d{2})(?:\k<cs>(?<sec>\d{2})(?<f>[.,]\d+)?)?(?<z>\s?(?:Z|z|UTC|GMT|[+-]\d{2}(?::?\d{2})?))?)?$",
        RegexOptions.Compiled);

    private static readonly string[] DateFormats =
    {
        "MM/dd/yyyy HH:mm:ss", "MM/dd/yyyy HH:mm", "MM/dd/yyyy h:mm tt", "MM/dd/yyyy hh:mm tt", "MM/dd/yyyy h:mm:ss tt", "M/d/yyyy h:mm:ss tt", "M/d/yyyy h:mm tt", "M/d/yyyy HH:mm",
        "MM/dd/yyyy", "M/d/yyyy", "MM/dd/yy", "M/d/yy",
        "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy", "d/M/yyyy",
        "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy",
        "dd-MM-yyyy", "MM-dd-yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd-MMM-yy", "yyyy-MMM-dd",
        "ddd, dd MMM yyyy HH:mm:ss 'GMT'", "ddd, d MMM yyyy HH:mm:ss 'GMT'", "ddd, dd MMM yyyy HH:mm:ss zzz", "ddd, dd MMM yyyy HH:mm:ss",
        "dddd, MMMM d, yyyy", "dddd, MMMM dd, yyyy", "dddd, d MMMM yyyy", "ddd, MMM d, yyyy", "ddd MMM dd HH:mm:ss yyyy", "ddd MMM d HH:mm:ss yyyy",
        "MMMM d, yyyy", "MMMM dd, yyyy", "MMM d, yyyy", "MMM dd, yyyy", "MMM d yyyy", "MMM. d, yyyy",
        "d MMMM yyyy", "dd MMMM yyyy", "d MMM yyyy", "dd MMM yyyy", "MMMM yyyy", "MMM yyyy",
        "MMM d, yyyy h:mm tt", "MMM dd, yyyy h:mm tt", "MMM d, yyyy, h:mm tt", "MMMM d, yyyy 'at' h:mm tt",
        "yyyyMMdd", "yyyy/MM/dd HH:mm:ss", "dd/MMM/yyyy:HH:mm:ss zzz",
    };

    private bool TryFakeDate(string v, out string result)
    {
        result = v;
        if (v.Length < 6 || v.Length > 48 || !v.Any(char.IsDigit)) return false;

        var m = RxIsoDate.Match(v);
        if (m.Success && (m.Groups["s"].Value.Length > 0 || m.Groups["t"].Success || v.Length == 8))
        {
            int y = int.Parse(m.Groups["y"].Value, Inv), mo = int.Parse(m.Groups["mo"].Value, Inv), d = int.Parse(m.Groups["d"].Value, Inv);
            if (mo is < 1 or > 12 || d is < 1 or > 31 || y < 1000) return false;
            if (v.Length == 8 && m.Groups["s"].Value.Length == 0 && (y < 1900 || y > 2100)) return false;
            DateTime dt;
            try
            {
                dt = new DateTime(y, mo, Math.Min(d, DateTime.DaysInMonth(y, mo)));
                if (m.Groups["t"].Success)
                    dt = dt.AddHours(Math.Min(23, int.Parse(m.Groups["h"].Value, Inv))).AddMinutes(Math.Min(59, int.Parse(m.Groups["mi"].Value, Inv)))
                           .AddSeconds(m.Groups["sec"].Success ? Math.Min(59, int.Parse(m.Groups["sec"].Value, Inv)) : 0);
            }
            catch { return false; }
            var nd = ShiftDate(dt);
            string s = m.Groups["s"].Value;
            var sb = new StringBuilder();
            sb.Append(nd.Year.ToString("0000", Inv)).Append(s).Append(nd.Month.ToString("00", Inv)).Append(s).Append(nd.Day.ToString("00", Inv));
            if (m.Groups["t"].Success)
            {
                string cs = m.Groups["cs"].Value;
                sb.Append(m.Groups["t"].Value).Append(nd.Hour.ToString("00", Inv)).Append(cs).Append(nd.Minute.ToString("00", Inv));
                if (m.Groups["sec"].Success)
                {
                    sb.Append(cs).Append(nd.Second.ToString("00", Inv));
                    if (m.Groups["f"].Success)
                    {
                        string f = m.Groups["f"].Value;
                        sb.Append(f[0]);
                        for (int i = 1; i < f.Length; i++) sb.Append((char)('0' + _rng.Next(10)));
                    }
                }
                if (m.Groups["z"].Success) sb.Append(m.Groups["z"].Value);
            }
            result = sb.ToString();
            return true;
        }

        if (!Regex.IsMatch(v, @"[/.\-, ]|^\d{8}$")) return false;
        foreach (var f in DateFormats)
        {
            if (DateTime.TryParseExact(v, f, Inv, DateTimeStyles.AllowWhiteSpaces, out var dt))
            {
                // Day-first vs month-first: when the original only parses one way, keep that way.
                var nd = ShiftDate(dt);
                result = nd.ToString(f, Inv);
                if (f.Contains("zzz"))
                {
                    var z = Regex.Match(v, @"[+-]\d{2}:?\d{2}$");
                    if (z.Success) result = Regex.Replace(result, @"[+-]\d{2}:?\d{2}$", z.Value);
                }
                if (v.All(c => !char.IsLetter(c) || char.IsUpper(c)) && v.Any(char.IsLetter)) result = result.ToUpperInvariant();
                return true;
            }
        }
        return false;
    }

    private DateTime ShiftDate(DateTime dt)
    {
        // Somewhere within about ±2 years of the original, random time of day if it had one.
        var shifted = Options.DatesAnywhere
            ? new DateTime(1970, 1, 1).AddDays(_rng.Next(0, 365 * 65)).Add(dt.TimeOfDay)
            : dt.AddDays(_rng.Next(-730, 730));
        if (dt.TimeOfDay != TimeSpan.Zero || dt.Millisecond != 0)
            shifted = shifted.Date.AddSeconds(_rng.Next(0, 86400)).AddMilliseconds(dt.Millisecond == 0 ? 0 : _rng.Next(1, 1000));
        return shifted;
    }

    // ───────────────────────────── text ─────────────────────────────

    private string FakeText(string v, bool useLorem = false)
    {
        if (!useLorem && WordCount(v) >= 4 && !Options.ReplaceAllWords) return FakeSentence(v);
        // Emails, URLs, numbers and dates inside the text get their proper fakes (an email must stay on a reserved
        // example domain); every other word is replaced with a random word of similar length, keeping case and punctuation.
        return PlainTextFaker.FakeTokens(v, this, gap => Regex.Replace(gap, @"[\p{L}']+|\d+", m =>
        {
            string w = m.Value;
            if (char.IsDigit(w[0])) return DigitShape(w);
            if (w.Length == 1 && (w == "I" || w == "a" || w == "A")) return w;
            string pool = useLorem ? PickBySize(Data.Lorem, w.Length) : PickBySize(Data.Words, w.Length);
            return MatchCase(w, pool);
        }));
    }

    /// <summary>Free text in plain-text formats: with "replace every word" on, nothing readable is left.</summary>
    public string FakeFreeText(string line) => PlainTextFaker.FakeTokens(line, this, gap => Regex.Replace(gap, @"[\p{L}']+", w =>
        w.Value.Length == 1 && w.Value is "I" or "a" or "A" ? w.Value : Count(w.Value, MatchCase(w.Value, PickBySize(Data.Words, w.Value.Length)))));

    /// <summary>
    /// Longer free text: keep the sentence so it still reads naturally, but replace anything identifying —
    /// emails, URLs, numbers, dates, IDs (via the plain-text token rules) and capitalised proper nouns.
    /// </summary>
    private string FakeSentence(string v)
    {
        string s = PlainTextFaker.FakeTokens(v, this);
        return Regex.Replace(s, @"(?<=[\p{L}\d,;:)]\s+)(?:[A-Z][a-z]+)(?:\s+[A-Z][a-z]+)*", m =>
        {
            var words = m.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 2 && words.Length <= 3) return FullName(m.Value);
            // A single capitalised word in a sentence is most often a first name ("Thanks Sarah, …").
            if (words.Length == 1 && words[0].Length >= 3 && !Data.EnumGroups.Any(g => g.Contains(m.Value.ToLowerInvariant())))
                return MatchCase(words[0], Pick(Data.FirstNames));
            if (words.Length == 1 && Data.EnumGroups.Any(g => g.Contains(m.Value.ToLowerInvariant()))) return m.Value;
            return string.Join(' ', words.Select(w => MatchCase(w, PickBySize(Data.Words, w.Length))));
        });
    }

    private string LoremWords(int n) => string.Join(' ', Enumerable.Range(0, n).Select(_ => Pick(Data.Lorem)));

    private static string TitleCaseIfNeeded(string original, string text)
    {
        var words = original.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool title = words.Length > 0 && words.Count(w => char.IsUpper(w[0])) * 2 > words.Length;
        bool upper = original == original.ToUpperInvariant() && original.Any(char.IsLetter);
        if (upper) return text.ToUpperInvariant();
        if (title) return string.Join(' ', text.Split(' ').Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w));
        string res = text.Length > 0 && original.Length > 0 && char.IsUpper(original[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
        if (original.Length > 0 && ".!?".Contains(original[^1])) res += original[^1];
        return res;
    }

    internal string PickBySize(string[] pool, int len)
    {
        var candidates = pool.Where(w => Math.Abs(w.Length - len) <= Math.Max(1, len / 4) && w.Length >= Math.Min(len, 3)).ToArray();
        return Pick(candidates.Length > 0 ? candidates : pool);
    }

    // ───────────────────────────── shape helpers ─────────────────────────────

    private string FakePhone(string v)
    {
        var m = Regex.Match(v, @"^(\s*\+\d{1,3}[\s.\-])(.*)$");
        string cc = m.Success ? m.Groups[1].Value : "";
        string rest = m.Success ? m.Groups[2].Value : v;
        // First digit of the local number is never 0 so it still reads like a phone number.
        var sb = new StringBuilder(rest.Length);
        bool first = true;
        foreach (var c in rest)
        {
            if (char.IsDigit(c)) { sb.Append(first ? (char)('2' + _rng.Next(8)) : (char)('0' + _rng.Next(10))); first = false; }
            else sb.Append(c);
        }
        return cc + sb;
    }

    /// <summary>Replace digits with random digits, keep everything else.</summary>
    public string DigitShape(string v)
    {
        var sb = new StringBuilder(v.Length);
        foreach (var c in v) sb.Append(char.IsDigit(c) ? (char)('0' + _rng.Next(10)) : c);
        return sb.ToString();
    }

    /// <summary>Replace letters with random letters (same case) and digits with random digits.</summary>
    internal string CharShape(string v)
    {
        var sb = new StringBuilder(v.Length);
        foreach (var c in v)
        {
            if (char.IsDigit(c)) sb.Append((char)('0' + _rng.Next(10)));
            else if (c is >= 'A' and <= 'Z') sb.Append((char)('A' + _rng.Next(26)));
            else if (c is >= 'a' and <= 'z') sb.Append((char)('a' + _rng.Next(26)));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private string HexShape(string v)
    {
        var sb = new StringBuilder(v.Length);
        foreach (var c in v)
        {
            if (Uri.IsHexDigit(c)) { var h = "0123456789abcdef"[_rng.Next(16)]; sb.Append(char.IsUpper(c) ? char.ToUpperInvariant(h) : h); }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private const string Base64UrlChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private string RandomFromCharset(string v, string? charset)
    {
        var pfx = Regex.Match(v, @"^(?:[a-z]{2,6}[_-](?:live|test|prod|dev)?[_-]?|[A-Z]{2,5}[_-])(?=[A-Za-z0-9]{12,})");
        if (pfx.Success && pfx.Length < v.Length && !Options.ReplaceCodePrefixes) return pfx.Value + RandomFromCharset(v[pfx.Length..], charset);
        if (charset == null)
        {
            var sb0 = new StringBuilder();
            if (v.Any(char.IsUpper)) sb0.Append("ABCDEFGHIJKLMNOPQRSTUVWXYZ");
            if (v.Any(char.IsLower)) sb0.Append("abcdefghijklmnopqrstuvwxyz");
            if (v.Any(char.IsDigit)) sb0.Append("0123456789");
            charset = sb0.Length == 0 ? "abcdefghijklmnopqrstuvwxyz0123456789" : sb0.ToString();
        }
        var sb = new StringBuilder(v.Length);
        foreach (var c in v) sb.Append(char.IsLetterOrDigit(c) ? charset[_rng.Next(charset.Length)] : c);
        return sb.ToString();
    }

    private string RandomHex(int len, bool upper)
    {
        var sb = new StringBuilder(len);
        for (int i = 0; i < len; i++) sb.Append((upper ? "0123456789ABCDEF" : "0123456789abcdef")[_rng.Next(16)]);
        return sb.ToString();
    }

    internal static string MatchCase(string original, string replacement)
    {
        if (original.Length == 0 || replacement.Length == 0) return replacement;
        if (original.All(c => !char.IsLetter(c) || char.IsUpper(c)) && original.Count(char.IsLetter) > 1) return replacement.ToUpperInvariant();
        if (char.IsUpper(original[0])) return char.ToUpperInvariant(replacement[0]) + replacement[1..].ToLowerInvariant();
        if (original.All(c => !char.IsLetter(c) || char.IsLower(c))) return replacement.ToLowerInvariant();
        return replacement;
    }

    internal string Pick(string[] arr) => arr[_rng.Next(arr.Length)];

    private decimal RandDec(double min, double max) => (decimal)(min + _rng.NextDouble() * (max - min));

    private static string FormatLike(int _, decimal value, int decimals, bool allowSignChange) =>
        Math.Round(value, Math.Max(decimals, 0)).ToString(decimals > 0 ? "F" + decimals : "0", Inv);

    private static string Pad(int v, int width) => v.ToString(new string('0', Math.Max(1, width)), Inv);

    private static string GroupThousands(string digits, char sep)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < digits.Length; i++)
        {
            if (i > 0 && (digits.Length - i) % 3 == 0) sb.Append(sep);
            sb.Append(digits[i]);
        }
        return sb.ToString();
    }

    private bool TryBool(string v, out string result)
    {
        result = v;
        string l = v.ToLowerInvariant();
        string[]? pair = l switch
        {
            "true" or "false" => new[] { "true", "false" },
            "yes" or "no" => new[] { "yes", "no" },
            "y" or "n" => new[] { "y", "n" },
            "on" or "off" => new[] { "on", "off" },
            "t" or "f" => null, // too ambiguous
            _ => null,
        };
        if (pair == null) return false;
        string pick = pair[_rng.Next(2)];
        result = v == v.ToUpperInvariant() ? pick.ToUpperInvariant() : char.IsUpper(v[0]) ? char.ToUpperInvariant(pick[0]) + pick[1..] : pick;
        return true;
    }

    internal string Count(string original, string fake)
    {
        if (!string.Equals(original, fake, StringComparison.Ordinal)) ReplacedCount++;
        return fake;
    }

    private static bool IsNullWord(string v) => v.Trim() is "null" or "NULL" or "Null" or "nil" or "None" or "N/A" or "n/a" or "NaN" or "undefined" or "~" or "-" or "--";

    private static bool LooksNumeric(string v) => Regex.IsMatch(v, @"^[+-]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?(?:[eE][+-]?\d+)?%?$");

    private static bool LooksLikeEpoch(string v)
    {
        long n = long.Parse(v, Inv);
        return v.Length == 10 ? n is > 946684800 and < 2524608000 : n is > 946684800000 and < 2524608000000;
    }

    private static bool IsTimeKey(string k) =>
        k.Contains("time") || k.Contains("date") || k.EndsWith("at") || k.Contains("timestamp") || k is "ts" or "exp" or "iat" or "nbf" or "epoch" or "created" or "updated" or "modified" or "expires" or "expiry";

    private static bool IsIdKey(string k) => k is "id" or "pk" or "key" || k.EndsWith("id") || k.EndsWith("number") || k.EndsWith("no") || k.EndsWith("ref");

    private static bool IsNameyKey(string k) => k.Length == 0 || k is "td" or "dd" or "li" or "span" or "strong" or "b" or "p"
        || new[] { "contact", "person", "customer", "user", "by", "manager", "owner", "author", "employee", "member", "patient", "student", "client", "agent", "rep", "signer", "guest", "attendee", "driver", "doctor", "teacher", "lead", "supervisor" }.Any(k.Contains);

    private static string Digits(string v) => new(v.Where(char.IsDigit).ToArray());

    private static int WordCount(string v) => v.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    private static bool LuhnValid(string digits)
    {
        if (digits.Length < 13 || digits.Length > 19) return false;
        int sum = 0; bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            if (dbl) { d *= 2; if (d > 9) d -= 9; }
            sum += d; dbl = !dbl;
        }
        return sum % 10 == 0;
    }

    private static char LuhnCheckDigit(string partial)
    {
        int sum = 0; bool dbl = true;
        for (int i = partial.Length - 1; i >= 0; i--)
        {
            int d = partial[i] - '0';
            if (dbl) { d *= 2; if (d > 9) d -= 9; }
            sum += d; dbl = !dbl;
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }

    public static string NormalizeKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        // Strip namespaces/prefixes and anything that isn't a letter or digit: "customer.first_name" → "firstname".
        var k = key;
        int idx = Math.Max(k.LastIndexOf(':'), k.LastIndexOf('.'));
        if (idx >= 0 && idx < k.Length - 1) k = k[(idx + 1)..];
        return new string(k.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    // ───────────────────────────── regexes ─────────────────────────────

    public static readonly Regex RxUuid = new(@"^\{?[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\}?$", RegexOptions.Compiled);
    public static readonly Regex RxEmail = new(@"^[A-Za-z0-9._%+'\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$", RegexOptions.Compiled);
    public static readonly Regex RxUrl = new(@"^(?:[a-zA-Z][\w+.-]*://[^\s]+|www\.[^\s]+\.[a-z]{2,}[^\s]*)$", RegexOptions.Compiled);
    public static readonly Regex RxIpv4 = new(@"^(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)$", RegexOptions.Compiled);
    private static readonly Regex RxIpv6 = new(@"^[0-9a-fA-F:]{2,39}$", RegexOptions.Compiled);
    private static readonly Regex RxMac = new(@"^[0-9A-Fa-f]{2}(?:[:-][0-9A-Fa-f]{2}){5}$", RegexOptions.Compiled);
    private static readonly Regex RxTime = new(@"^(\d{1,2}):\d{2}(:\d{2})?(\.\d{1,6})?(\s?[AaPp][Mm])?(Z|[+-]\d{2}:?\d{2})?$", RegexOptions.Compiled);
    private static readonly Regex RxHexColor = new(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);
    private static readonly Regex RxCard = new(@"^\d{4}[ -]?\d{4,6}[ -]?\d{4,5}(?:[ -]?\d{1,4})?$", RegexOptions.Compiled);
    private static readonly Regex RxSsn = new(@"^\d{3}-\d{2}-\d{4}$", RegexOptions.Compiled);
    private static readonly Regex RxPhone = new(@"^\+?[\d\s().\-]{7,20}(?:\s*(?:x|ext\.?)\s*\d{1,5})?$", RegexOptions.Compiled);
    private const string Currencies = "USD|EUR|GBP|JPY|CAD|AUD|CHF|CNY|INR|NZD|SEK|NOK|DKK|PLN|MXN|BRL|ZAR|SGD|HKD|KRW";
    private static readonly Regex RxMoney = new(@"^(?:[$€£¥₹₩]|(?:" + Currencies + @")\s?)\s?-?\d[\d.,'\s]*$|^-?\d[\d.,'\s]*\s?(?:[$€£¥₹₩]|" + Currencies + ")$", RegexOptions.Compiled);
    private static readonly Regex RxJwt = new(@"^[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}$", RegexOptions.Compiled);
    private static readonly Regex RxMime = new(@"^(?:application|text|image|audio|video|multipart|font|message|model)/[a-z0-9.+\-]+(?:\s*;\s*[a-z\-]+=[""a-z0-9.\-]+[""]?)*$|^charset=[a-z0-9\-]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxHex = new(@"^[0-9a-fA-F]+$", RegexOptions.Compiled);
    private static readonly Regex RxTokenish = new(@"^[A-Za-z0-9+/=_\-]+$", RegexOptions.Compiled);
}
