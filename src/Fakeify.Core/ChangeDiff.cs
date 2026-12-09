using System.Text.RegularExpressions;

namespace Fakeify.Core;

public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Finds which parts of the input were replaced and where they ended up in the output, so a UI can highlight them.
/// Works line by line, then word by word inside lines that differ. Fakeify keeps the layout, so this is cheap and exact
/// for its own output, and still reasonable for any two similar texts.
/// </summary>
public static class ChangeDiff
{
    private static readonly Regex RxToken = new(@"[\p{L}\p{N}_]+|\s+|.", RegexOptions.Compiled);

    // Unchanged text this short and without these characters between two changes is merged into one highlight,
    // so "sarah.connor@cyberdyne.com" lights up as one value instead of five pieces.
    private static readonly Regex RxMergeGap = new(@"^[^\s""',;=<>\[\]{}|()]{1,3}$", RegexOptions.Compiled);

    public static (List<TextSpan> Before, List<TextSpan> After) Compute(string before, string after)
    {
        var a = SplitLines(before);
        var b = SplitLines(after);
        var spansA = new List<TextSpan>();
        var spansB = new List<TextSpan>();

        foreach (var (ia, ib) in AlignLines(a, b, before, after))
        {
            if (ia < 0) { AddWhole(spansB, b[ib], after); continue; }
            if (ib < 0) { AddWhole(spansA, a[ia], before); continue; }
            string la = before.Substring(a[ia].Start, a[ia].Length), lb = after.Substring(b[ib].Start, b[ib].Length);
            if (la == lb) continue;
            DiffLine(la, a[ia].Start, lb, b[ib].Start, spansA, spansB);
        }
        return (spansA, spansB);
    }

    private static List<TextSpan> SplitLines(string s)
    {
        var lines = new List<TextSpan>();
        int start = 0;
        for (int i = 0; i <= s.Length; i++)
        {
            if (i == s.Length || s[i] == '\n')
            {
                int end = i > start && s[i - 1] == '\r' ? i - 1 : i;
                lines.Add(new TextSpan(start, end - start));
                start = i + 1;
            }
        }
        return lines;
    }

    private static IEnumerable<(int a, int b)> AlignLines(List<TextSpan> a, List<TextSpan> b, string sa, string sb)
    {
        if (a.Count == b.Count)
        {
            for (int i = 0; i < a.Count; i++) yield return (i, i);
            yield break;
        }

        // Different line counts: match identical lines with an LCS, pair up whatever is left in between.
        string[] la = a.Select(t => sa.Substring(t.Start, t.Length)).ToArray();
        string[] lb = b.Select(t => sb.Substring(t.Start, t.Length)).ToArray();
        var matches = (long)la.Length * lb.Length <= 4_000_000 ? Lcs(la, lb) : new List<(int, int)>();
        int pa = 0, pb = 0;
        foreach (var (ma, mb) in matches.Append((la.Length, lb.Length)))
        {
            int ga = ma - pa, gb = mb - pb;
            for (int k = 0; k < Math.Max(ga, gb); k++)
                yield return (k < ga ? pa + k : -1, k < gb ? pb + k : -1);
            if (ma < la.Length) yield return (ma, mb);
            pa = ma + 1; pb = mb + 1;
        }
    }

    private static void DiffLine(string la, int offA, string lb, int offB, List<TextSpan> outA, List<TextSpan> outB)
    {
        var ta = RxToken.Matches(la).Select(m => (m.Index, m.Value)).ToArray();
        var tb = RxToken.Matches(lb).Select(m => (m.Index, m.Value)).ToArray();
        var changedA = new bool[ta.Length];
        var changedB = new bool[tb.Length];

        if ((long)ta.Length * tb.Length <= 250_000)
        {
            Array.Fill(changedA, true);
            Array.Fill(changedB, true);
            foreach (var (i, j) in Lcs(ta.Select(t => t.Value).ToArray(), tb.Select(t => t.Value).ToArray()))
            {
                changedA[i] = false;
                changedB[j] = false;
            }
        }
        else
        {
            // Very long line: common prefix/suffix only.
            int p = 0;
            while (p < ta.Length && p < tb.Length && ta[p].Value == tb[p].Value) p++;
            int s = 0;
            while (s < ta.Length - p && s < tb.Length - p && ta[^(s + 1)].Value == tb[^(s + 1)].Value) s++;
            for (int i = p; i < ta.Length - s; i++) changedA[i] = true;
            for (int j = p; j < tb.Length - s; j++) changedB[j] = true;
        }

        Collect(ta, changedA, la, offA, outA);
        Collect(tb, changedB, lb, offB, outB);
    }

    private static void Collect((int Index, string Value)[] tokens, bool[] changed, string line, int offset, List<TextSpan> output)
    {
        var spans = new List<TextSpan>();
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!changed[i] || string.IsNullOrWhiteSpace(tokens[i].Value)) continue;
            int start = tokens[i].Index, end = start + tokens[i].Value.Length;
            if (spans.Count > 0)
            {
                var last = spans[^1];
                string gap = line[last.End..start];
                if (gap.Length == 0 || RxMergeGap.IsMatch(gap) || (gap.Trim().Length == 0 && gap.Length <= 1 && GapBetweenWords(line, last.End, start)))
                {
                    spans[^1] = new TextSpan(last.Start, end - last.Start);
                    continue;
                }
            }
            spans.Add(new TextSpan(start, end - start));
        }
        foreach (var sp in spans) output.Add(new TextSpan(sp.Start + offset, sp.Length));
    }

    // "Jonathan Harker" → "Aria Edwards": join words separated by a single space into one highlight.
    private static bool GapBetweenWords(string line, int gapStart, int gapEnd) =>
        gapStart > 0 && gapEnd < line.Length && char.IsLetterOrDigit(line[gapStart - 1]) && char.IsLetterOrDigit(line[gapEnd]);

    private static void AddWhole(List<TextSpan> spans, TextSpan line, string text)
    {
        if (line.Length > 0 && text.Substring(line.Start, line.Length).Trim().Length > 0) spans.Add(line);
    }

    /// <summary>Longest common subsequence; returns matched index pairs in order.</summary>
    private static List<(int, int)> Lcs(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length;
        // Trim common prefix/suffix first: usually leaves very little to compare.
        int pre = 0;
        while (pre < n && pre < m && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < n - pre && suf < m - pre && a[n - 1 - suf] == b[m - 1 - suf]) suf++;

        var result = new List<(int, int)>();
        for (int i = 0; i < pre; i++) result.Add((i, i));

        int ra = n - pre - suf, rb = m - pre - suf;
        if (ra > 0 && rb > 0)
        {
            var dp = new int[ra + 1, rb + 1];
            for (int i = ra - 1; i >= 0; i--)
                for (int j = rb - 1; j >= 0; j--)
                    dp[i, j] = a[pre + i] == b[pre + j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            int x = 0, y = 0;
            while (x < ra && y < rb)
            {
                if (a[pre + x] == b[pre + y]) { result.Add((pre + x, pre + y)); x++; y++; }
                else if (dp[x + 1, y] >= dp[x, y + 1]) x++;
                else y++;
            }
        }

        for (int i = 0; i < suf; i++) result.Add((n - suf + i, m - suf + i));
        return result;
    }
}
