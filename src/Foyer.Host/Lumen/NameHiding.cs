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
    private const char Gap = ' ', Other = '\u0001';
    private readonly Dictionary<string, string> instead = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> given = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? names, written;

    public NameHiding(IEnumerable<(string Part, Hidden Hidden)> all)
    {
        var (patterns, kept, back) = (new List<(string Key, string Pattern)>(), new List<string>(), new List<string>());
        foreach (var (part, hidden) in all)
        {
            if (hidden.Kind.Length == 0 || !hidden.Kind.All(char.IsAsciiLetterLower)) throw new ArgumentException($"'{hidden.Kind}' isn't one lower-case word.");
            kept.Add($@"{part} *{hidden.Kind} *\d+");
            back.Add($@"{part}[-‐‑–_\s]?{hidden.Kind}[-‐‑–_\s]?\d+");
            var n = 0;
            foreach (var name in Sorted(hidden))
            {
                // D'Arcy, Darcy and D Arcy are one.
                var pieces = new string([.. Fold(new string([.. name.Select(c => IsApostrophe(c) ? ' ' : c)]), false).Text.ToString().Select(c => c == Other ? Gap : c)]).Split(Gap, StringSplitOptions.RemoveEmptyEntries);
                var key = string.Concat(pieces);
                if (key.Length == 0) continue;
                var token = $"{part}-{hidden.Kind}-{n + 1}";
                if (!instead.TryAdd(key, token)) continue;
                n++;
                given[token] = name;
                var pattern = string.Join(" *", pieces.Select(Regex.Escape));
                // Some scripts leave no space between a name and the next word.
                patterns.Add((key, key.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter) ? pattern : $@"(?<!\p{{L}}){pattern}(?=s?(?!\p{{L}}))"));
            }
        }

        if (patterns.Count == 0) return;
        // "Mary Ann" before "Mary", and what has been swapped already before either.
        names = new($@"(?<kept>(?<!\p{{L}})(?:{string.Join('|', kept)}))|{string.Join('|', patterns.OrderByDescending(p => p.Key.Length).Select(p => p.Pattern))}", RegexOptions.CultureInvariant);
        written = new($@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', back)})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>The same for as long as the same names are hidden, and different otherwise.</summary>
    public static string KeyOf(Hidden? hidden) => hidden is null ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', Sorted(hidden).Prepend(hidden.Kind)))))[..16];

    private static IEnumerable<string> Sorted(Hidden hidden) =>
        hidden.Names.Select(n => n.Normalize().Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ThenBy(n => n, StringComparer.Ordinal);

    /// <summary>Without the names: read once as JSON or an address would be, and once as it stands, since "\nina" can be Ina on a new line or Nina after a stroke.</summary>
    public string Out(string text) => names is null ? text : Swap(Swap(text, true), false);

    public string Back(string text) => written?.Replace(text, m =>
    {
        var parts = Regex.Split(m.Value, @"[-‐‑–_\s]");
        var plain = string.Join('-', parts);
        return given.TryGetValue(plain, out var name) ? name : m.Value;
    }) ?? text;

    private string Swap(string text, bool escapes)
    {
        if (escapes && !text.Contains('\\', StringComparison.Ordinal)) return text;
        var folded = Fold(text, escapes);
        var (made, at) = (new StringBuilder(), 0);
        foreach (Match m in names!.Matches(folded.Text.ToString()))
        {
            if (m.Groups["kept"].Success) continue;
            made.Append(text, at, folded.Start[m.Index] - at).Append(instead[m.Value.Replace(" ", "", StringComparison.Ordinal)]);
            at = folded.End[m.Index + m.Length - 1];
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
                if (!IsApostrophe(c)) Add(char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : c is '-' or '+' or '_' || char.IsWhiteSpace(c) ? Gap : Other, start, end);
                return;
            }

            if (rune.IsBmp && IsApostrophe((char)rune.Value)) return;
            foreach (var part in rune.ToString().Normalize(NormalizationForm.FormKD).EnumerateRunes())
            {
                var kind = Rune.GetUnicodeCategory(part);
                if (kind is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.Control)
                {
                    // Goes with the letter it follows.
                    if (End.Count > 0 && kind != UnicodeCategory.Control) End[^1] = end;
                }
                else if (Rune.IsLetterOrDigit(part) || kind == UnicodeCategory.SpacingCombiningMark) foreach (var c in Plain(Rune.ToLowerInvariant(part))) Add(c, start, end);
                else Add(kind is UnicodeCategory.DashPunctuation or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || part.Value == 0x2212 ? Gap : Other, start, end);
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
