using System.Text;

namespace Fakeify.Core;

/// <summary>
/// Relaxed object literals that aren't strict JSON: JavaScript / TypeScript objects (<c>{name: 'Bob'}</c>),
/// JSON5, and Python dicts/lists (<c>{'ok': True, 'x': None}</c>). Keys (quoted or not) are kept, values are faked,
/// comments, quotes, trailing commas and surrounding code (<c>const user = …;</c>) are left exactly as they were.
/// </summary>
internal static class JsObjectFaker
{
    private enum Kind { String, Number, Ident, Punct, Space, Comment }

    private readonly record struct Token(Kind Kind, int Start, int Length, char Quote = '\0');

    /// <summary>True when the text has at least one <c>key: value</c> pair inside braces.</summary>
    public static bool Looks(string text)
    {
        try
        {
            var tokens = Tokenize(text);
            int depth = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.Kind == Kind.Punct && text[t.Start] == '{') depth++;
                if (depth > 0 && t.Kind is Kind.String or Kind.Ident && NextSignificant(tokens, i, text) == ':') return true;
            }
        }
        catch (FormatException) { }
        return false;
    }

    public static string Fake(string text, ValueFaker f)
    {
        var tokens = Tokenize(text);
        var sb = new StringBuilder(text.Length + 64);
        var stack = new Stack<(char open, string? hint)>();
        string? lastKey = null;

        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string raw = text.Substring(t.Start, t.Length);
            string? hint = stack.Count == 0 ? null : stack.Peek().open == '{' ? lastKey : stack.Peek().hint;
            bool isKey = stack.Count > 0 && stack.Peek().open == '{' && t.Kind is Kind.String or Kind.Ident or Kind.Number && NextSignificant(tokens, i, text) == ':';

            switch (t.Kind)
            {
                case Kind.Punct:
                    char c = raw[0];
                    if (c is '{' or '[' or '(') stack.Push((c, hint));
                    else if (c is '}' or ']' or ')' && stack.Count > 0) stack.Pop();
                    sb.Append(raw);
                    break;

                case Kind.String:
                {
                    string inner = Unescape(raw[1..^1], t.Quote);
                    if (isKey)
                    {
                        lastKey = inner;
                        string fk = f.FakeKey(inner);
                        sb.Append(fk == inner ? raw : Quote(fk, t.Quote));
                    }
                    else if (stack.Count == 0 || (t.Quote == '`' && inner.Contains("${")))
                    {
                        sb.Append(raw); // code outside the object, or a template with ${…}: leave it alone
                    }
                    else
                    {
                        string fake = f.Fake(inner, hint);
                        sb.Append(fake == inner ? raw : Quote(fake, t.Quote));
                    }
                    break;
                }

                case Kind.Number:
                    if (isKey) { lastKey = raw; sb.Append(f.FakeKey(raw)); break; }
                    if (stack.Count == 0 || raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { sb.Append(raw); break; }
                    {
                        string fake = f.Fake(raw, hint);
                        sb.Append(System.Text.RegularExpressions.Regex.IsMatch(fake, @"^-?\d+(\.\d+)?([eE][+-]?\d+)?$") ? fake : raw);
                    }
                    break;

                case Kind.Ident:
                    if (isKey) { lastKey = raw; sb.Append(f.FakeKey(raw)); break; }
                    if (stack.Count > 0 && raw is "true" or "false" or "True" or "False") sb.Append(f.FakeBoolLiteral(raw));
                    else sb.Append(raw); // null, None, undefined, function names, new Date(...) …
                    break;

                default:
                    sb.Append(raw);
                    break;
            }
        }
        return sb.ToString();
    }

    private static char NextSignificant(List<Token> tokens, int i, string text)
    {
        for (int j = i + 1; j < tokens.Count; j++)
        {
            if (tokens[j].Kind is Kind.Space or Kind.Comment) continue;
            return text[tokens[j].Start];
        }
        return '\0';
    }

    private static string Quote(string value, char q)
    {
        var sb = new StringBuilder(value.Length + 2).Append(q);
        foreach (var c in value)
        {
            if (c == q || c == '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else sb.Append(c);
        }
        return sb.Append(q).ToString();
    }

    private static string Unescape(string s, char q)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            char n = s[++i];
            switch (n)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u' when i + 4 < s.Length && int.TryParse(s.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out int code):
                    sb.Append((char)code); i += 4; break;
                default: sb.Append(n); break;
            }
        }
        return sb.ToString();
    }

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            int start = i;
            if (char.IsWhiteSpace(c))
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                tokens.Add(new Token(Kind.Space, start, i - start));
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/' || c == '#' && (i == 0 || s[i - 1] is '\n' or ' ' or '\t'))
            {
                while (i < s.Length && s[i] != '\n') i++;
                tokens.Add(new Token(Kind.Comment, start, i - start));
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? s.Length : end + 2;
                tokens.Add(new Token(Kind.Comment, start, i - start));
            }
            else if (c is '"' or '\'' or '`')
            {
                // Python triple quotes count as one string.
                bool triple = c != '`' && i + 2 < s.Length && s[i + 1] == c && s[i + 2] == c;
                i += triple ? 3 : 1;
                while (i < s.Length)
                {
                    if (s[i] == '\\') { i += 2; continue; }
                    if (s[i] == c && (!triple || (i + 2 < s.Length && s[i + 1] == c && s[i + 2] == c))) { i += triple ? 3 : 1; goto closed; }
                    if (s[i] == '\n' && !triple && c != '`') throw new FormatException("Unterminated string");
                    i++;
                }
                throw new FormatException("Unterminated string");
            closed:
                if (triple) tokens.Add(new Token(Kind.Ident, start, i - start)); // keep triple-quoted blocks untouched
                else tokens.Add(new Token(Kind.String, start, i - start, c));
            }
            else if (char.IsDigit(c) || (c is '-' or '+' or '.' && i + 1 < s.Length && char.IsDigit(s[i + 1]) && PrevAllowsNumber(tokens, s)))
            {
                i++;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '.' or '_' || (s[i] is '+' or '-' && s[i - 1] is 'e' or 'E'))) i++;
                tokens.Add(new Token(Kind.Number, start, i - start));
            }
            else if (char.IsLetter(c) || c is '_' or '$')
            {
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                tokens.Add(new Token(Kind.Ident, start, i - start));
            }
            else
            {
                i++;
                tokens.Add(new Token(Kind.Punct, start, 1));
            }
        }
        return tokens;
    }

    private static bool PrevAllowsNumber(List<Token> tokens, string s)
    {
        for (int j = tokens.Count - 1; j >= 0; j--)
        {
            if (tokens[j].Kind is Kind.Space or Kind.Comment) continue;
            return tokens[j].Kind == Kind.Punct && s[tokens[j].Start] is ':' or ',' or '[' or '(' or '=' or '{';
        }
        return true;
    }
}
