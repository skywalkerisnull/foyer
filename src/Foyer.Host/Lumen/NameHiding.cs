using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Foyer.Host.Lumen;

/// <summary>
/// Swaps the names the parts keep back for "mise-child-1" and so on, and puts them back. The part's id is in it, so two parts can't mean different people by one,
/// and it's nothing anyone would write. A name is looked for in a copy without case, accents, unseen letters or escapes, each letter of which knows where it came from.
/// </summary>
internal sealed class NameHiding
{
    private const char Gap = ' ', Other = '\uFFFD';
    /// <summary>What stands for each name, by its group in the pattern, with the marks the name itself starts and ends with.</summary>
    private readonly Dictionary<string, (string Token, string Head, string Tail)> instead = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> given = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? names, written;

    public NameHiding(IEnumerable<(string Part, Hidden Hidden)> all)
    {
        var (patterns, kept, back) = (new List<(int Length, string Pattern)>(), new List<string>(), new List<string>());
        foreach (var (part, hidden) in all)
        {
            if (hidden.Kind.Length == 0 || !hidden.Kind.All(char.IsAsciiLetterLower)) throw new ArgumentException($"'{hidden.Kind}' isn't one lower-case word.");
            kept.Add($@"{part} *{hidden.Kind} *\d+");
            back.Add($@"{part}[-‐‑–_\s]?{hidden.Kind}[-‐‑–_\s]?\d+");
            var (n, seen) = (0, new HashSet<string>(StringComparer.Ordinal));
            foreach (var name in Sorted(hidden))
            {
                if (PatternOf(name) is not var (key, pattern, head, tail) || !seen.Add(key)) continue;
                var (token, group) = ($"{part}-{hidden.Kind}-{++n}", $"n{instead.Count}");
                instead[group] = (token, head, tail);
                given[token] = name;
                patterns.Add((key.Length, $"(?<{group}>{pattern})"));
            }
        }

        if (patterns.Count == 0) return;
        // "Mary Ann" before "Mary", and what has been swapped already before either.
        names = new($@"(?<kept>(?<![a-z])(?:{string.Join('|', kept)}))|{string.Join('|', patterns.OrderByDescending(p => p.Length).Select(p => p.Pattern))}", RegexOptions.CultureInvariant);
        written = new($@"(?:(?<=[A-Za-z]_?)_)?(?<![A-Za-z])(?<token>{string.Join('|', back)})(?!\d)(?:_(?=_?\d))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>The same for as long as the same names are hidden, and different otherwise.</summary>
    public static string KeyOf(Hidden? hidden) => hidden is null ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Sorted(hidden).Prepend(hidden.Kind)))))[..16];

    private static IEnumerable<string> Sorted(Hidden hidden) =>
        hidden.Names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal);

    /// <summary>Without the names: read once as JSON or an address would be, and once as it stands, since "\nina" can be Ina on a new line or Nina after a stroke.</summary>
    public string Out(string text) => names is null ? text : Swap(Swap(text, true), false);

    public string Back(string text) => written?.Replace(text, m =>
    {
        var plain = string.Join('-', Regex.Split(m.Groups["token"].Value, @"[-‐‑–_\s]"));
        return given.TryGetValue(plain, out var name) ? name : m.Value;
    }) ?? text;

    /// <summary>
    /// How to find a name in a folded copy, or null for one with no letter, digit or picture in it: a full stop tells nobody anything, and is everywhere. Between its words any mark will do where the name has one.
    /// Where it hasn't, only what's written inside a name: a comma, or the end of a sentence, is between two people.
    /// </summary>
    private static (string Key, string Pattern, string Head, string Tail)? PatternOf(string name)
    {
        var copy = Fold(name, false);
        var folded = copy.Text.ToString();
        var letters = Letters(folded);
        var (first, last) = (Array.IndexOf(letters, true), Array.LastIndexOf(letters, true));
        var marksOnly = first < 0;
        if (marksOnly) (first, last) = (folded.Length - folded.TrimStart(Gap).Length, folded.TrimEnd(Gap).Length - 1);
        if (marksOnly && !folded.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.OtherSymbol)) return null;
        var (head, tail) = (name[..copy.Start[first]], name[copy.End[last]..]);
        if (marksOnly) return (folded[first..(last + 1)], Regex.Escape(folded[first..(last + 1)]), head, tail);

        var (key, pattern, ended) = (new StringBuilder(), new StringBuilder(), 0);
        for (int i = first, from = first; i <= last + 1; i++)
        {
            if (i <= last && letters[i]) continue;
            if (i > from)
            {
                if (key.Length > 0)
                {
                    // D'Arcy, Darcy and D Arcy are one. So are "St. Clair" and "St Clair", but "I saw Anna. Lee came" isn't Anna Lee.
                    var between = folded[ended..from];
                    pattern.Append(between != "'" && between.Trim(Gap).Length > 0 ? @"[^\p{L}\p{N}]*"
                        // The apostrophe may have a space beside it, a stroke before it or another after it. Elsewhere 'Anna' 'Lee' are two people.
                        : between == "'" || key.Length == 1 ? @"(?:[ *~·.'\\]{0,3}| *)" : Regex.Match(pattern.ToString(), @"[\p{L}\p{N}]{4}\z").Success ? @"(?:'|(?:[ *~·]|\.(?! ))*)" : "(?:'|[ *~·.]*)");
                }

                var word = Regex.Escape(folded[from..i]);
                // O'Neil and D'Arcy, saved without.
                pattern.Append(key.Length == 0 && word.Length > 2 && word[0] is ('o' or 'd') ? $@"{word[0]}(?:[ \\]?' ?)?{word[1..]}" : word);
                key.Append(folded[from..i]);
                ended = i;
            }

            from = i + 1;
        }

        var all = key.ToString();
        var made = $"{(char.IsDigit(all[0]) ? @"(?<!\d)" : "")}{pattern}{(char.IsDigit(all[^1]) ? @"(?!\d)" : "")}";
        // Some scripts leave no space between a name and the next word.
        if (all.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter)) return (all, made, head, tail);
        // Several of them: Mias, Jameses. Of one letter that's a word: "is", "as".
        var plural = all.Length == 1 ? "" : Regex.IsMatch(all, "(?:[sxz]|[cs]h)$") ? "(?:es|s)?" : "s?";
        // "It's" isn't about a child called S.
        var cut = all is "s" or "t" or "d" or "m" or "ll" or "re" or "ve" ? @"(?<!\p{L}')" : "";
        // Nor is "don't" about one called Don.
        var whole = all is "don" or "can" or "won" or "ain" or "shan" or "aren" or "isn" or "didn" or "hasn" ? @"(?![ \\]*'ts?(?!\p{L}))" : all == "ma" ? @"(?![ \\]*'am(?!\p{L}))" : "";
        return (all, $@"(?<!\p{{L}}){cut}{made}{whole}(?={plural}(?!\p{{L}}))", head, tail);
    }

    /// <summary>Which of them are part of a letter or a digit.</summary>
    private static bool[] Letters(string folded)
    {
        var (letters, at) = (new bool[folded.Length], 0);
        foreach (var rune in folded.EnumerateRunes())
        {
            Array.Fill(letters, Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpacingCombiningMark, at, rune.Utf16SequenceLength);
            at += rune.Utf16SequenceLength;
        }

        return letters;
    }

    private string Swap(string text, bool escapes)
    {
        if (escapes && !text.Contains('\\', StringComparison.Ordinal)) return text;
        var folded = Fold(text, escapes);
        var (made, at) = (new StringBuilder(), 0);
        foreach (Match m in names!.Matches(folded.Text.ToString()))
        {
            var (first, last) = (m.Index, m.Index + m.Length - 1);
            // Taken already, or only part of a letter that comes apart in the copy.
            if (m.Groups["kept"].Success || (first > 0 && folded.Start[first - 1] == folded.Start[first]) || (last + 1 < folded.Start.Count && folded.Start[last + 1] == folded.Start[last])) continue;
            var (token, head, tail) = instead[m.Groups.Values.First(g => g.Success && g.Name[0] == 'n').Name];
            var (start, end) = (folded.Start[first], folded.End[last]);
            // The marks that are the name's own come back with it.
            if (start - head.Length >= at && text.AsSpan(at, start - at).EndsWith(head, StringComparison.Ordinal)) start -= head.Length;
            if (text.AsSpan(end).StartsWith(tail, StringComparison.Ordinal)) end += tail.Length;
            made.Append(text, at, start - at);
            // A letter before it would be read as part of it, and digits after it as more of its number. Going back takes these out.
            if (start > at && (char.IsAsciiLetter(text[start - 1]) || (text[start - 1] == '_' && start - 1 > at && char.IsAsciiLetter(text[start - 2])))) made.Append('_');
            made.Append(token);
            if (end < text.Length && (char.IsDigit(text[end]) || (text[end] == '_' && end + 1 < text.Length && char.IsDigit(text[end + 1])))) made.Append('_');
            at = end;
        }

        return at == 0 ? text : made.Append(text, at, text.Length - at).ToString();
    }

    private sealed class Copy
    {
        public StringBuilder Text { get; } = new();
        public List<int> Start { get; } = [];
        public List<int> End { get; } = [];

        public void Add(char c, int start, int end)
        {
            Text.Append(c);
            Start.Add(start);
            End.Add(end);
        }

        public void Add(Rune rune, int start, int end)
        {
            if (rune.IsAscii)
            {
                var c = (char)rune.Value;
                Add(IsApostrophe(c) ? '\'' : char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : c is '-' or '+' or '_' || char.IsWhiteSpace(c) ? Gap : c, start, end);
                return;
            }

            // One mark for all of them: a name may have one in it, and anywhere else it's the edge of a word ("Mia'll").
            if (rune.IsBmp && IsApostrophe((char)rune.Value))
            {
                Add('\'', start, end);
                return;
            }

            foreach (var part in rune.ToString().Normalize(NormalizationForm.FormKD).EnumerateRunes())
            {
                var kind = Rune.GetUnicodeCategory(part);
                if (kind is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.Control)
                {
                    // Goes with the letter it follows.
                    if (End.Count > 0 && kind != UnicodeCategory.Control) End[^1] = end;
                }
                else if (Rune.IsLetterOrDigit(part) || kind == UnicodeCategory.SpacingCombiningMark) foreach (var c in Plain(Rune.ToLowerInvariant(part))) Add(c, start, end);
                else if (kind is UnicodeCategory.DashPunctuation or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || part.Value == 0x2212) Add(Gap, start, end);
                else foreach (var c in part.ToString()) Add(c, start, end);
            }
        }

        /// <summary>Letters that are others with a stroke through them, which taking the accents off leaves as they are.</summary>
        private static string Plain(Rune letter) => letter.Value switch
        {
            'ß' => "ss", 'æ' => "ae", 'œ' => "oe", 'ø' => "o", 'ł' => "l", 'đ' or 'ð' => "d", 'þ' => "th", 'ı' => "i", 'ħ' => "h", _ => letter.ToString(),
        };
    }

    private static bool IsApostrophe(char c) => c is '\'' or '’' or '‘' or 'ʼ' or 'ʻ' or '`' or '´' or '′' or '＇' or '‛';

    private static Copy Fold(string text, bool escapes)
    {
        var copy = new Copy();
        for (var i = 0; i < text.Length;)
        {
            var from = i;
            switch (text[i])
            {
                case '\\' when escapes:
                    while (i < text.Length && text[i] == '\\') i++;
                    if (Unit(text, i) is { } unit)
                    {
                        i += 5;
                        var j = i;
                        while (char.IsHighSurrogate(unit) && j < text.Length && text[j] == '\\') j++;
                        if (j > i && Unit(text, j) is { } low && char.IsLowSurrogate(low))
                        {
                            i = j + 5;
                            copy.Add(new Rune(unit, low), from, i);
                        }
                        else if (Rune.TryCreate(unit, out var one)) copy.Add(one, from, i);
                        else copy.Add(Other, from, i);
                    }
                    else copy.Add(Gap, from, i < text.Length && text[i] is 'n' or 'r' or 't' or 'b' or 'f' ? ++i : i);
                    continue;
                case '%' when Bytes(text, i) is { Length: > 0 } bytes:
                    for (var rest = bytes.AsSpan(); rest.Length > 0;)
                    {
                        var good = Rune.DecodeFromUtf8(rest, out var rune, out var took) == OperationStatus.Done;
                        if (good) copy.Add(rune, i, i + (3 * took));
                        else copy.Add(Other, i, i + (3 * took));
                        i += 3 * took;
                        rest = rest[took..];
                    }

                    continue;
                case '&' when text.IndexOf(';', i, Math.Min(12, text.Length - i)) is > 0 and var end && WebUtility.HtmlDecode(text[i..(end + 1)]) is var read && read != text[i..(end + 1)]:
                    i = end + 1;
                    foreach (var rune in read.EnumerateRunes()) copy.Add(rune, from, i);
                    continue;
            }

            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var next, out var length) == OperationStatus.Done) copy.Add(next, i, i + length);
            else copy.Add(Other, i, i + length);
            i += length;
        }

        return copy;
    }

    private static char? Unit(string text, int at) =>
        at + 5 <= text.Length && text[at] == 'u' && ushort.TryParse(text.AsSpan(at + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit) ? (char)unit : null;

    private static byte[] Bytes(string text, int at)
    {
        var bytes = new List<byte>();
        for (; at + 3 <= text.Length && text[at] == '%' && byte.TryParse(text.AsSpan(at + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var one); at += 3) bytes.Add(one);
        return [.. bytes];
    }
}
