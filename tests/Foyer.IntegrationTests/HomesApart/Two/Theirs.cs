using System.Globalization;
using System.Text.RegularExpressions;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// How a thing of the first home's is another home's, and nobody's. Each id becomes another that's as good, and that can be told wherever it turns up: in a page, a log, a file or a row. So what's asked
/// about one home's things is asked about the other's by changing the ids, and about things nobody has the same way.
/// </summary>
public static partial class Theirs
{
    /// <summary>In the other home's words, where a person could have written something.</summary>
    public const string Mark = "Theirsonly";

    private const string Start = "b0b0b0b0", NobodysStart = "0b0d";
    /// <summary>A number by itself, though an address may have it after a %20.</summary>
    private const string NotInside = "(?:(?<![0-9])|(?<=%[0-9A-F][0-9A-F]))";
    private const long Numbers = 730_000_000, NobodysNumbers = 910_000_000;

    public static string IdOf(string own) => Changed(own, Start, Numbers);

    public static string NobodysOf(string own, int nth) => Changed(own, $"{NobodysStart}{nth % 0x10000:x4}", NobodysNumbers + (nth % 900 * 10_000));

    /// <summary>For a question of its own: what was asked about once may have been made by it.</summary>
    public static int Another() => Interlocked.Increment(ref nobody);

    private static int nobody;

    private static string Changed(string own, string start, long numbers) => long.TryParse(own, out var number) ? $"{numbers + number}" : start + own[8..];

    /// <summary>Every id in a text, but those that are the same in every home.</summary>
    public static string In(string text, IReadOnlySet<string> same) => Id().Replace(text, m => same.Contains(m.Value.ToLowerInvariant()) ? m.Value : IdOf(m.Value.ToLowerInvariant()));

    /// <summary>Words of the other home's. Some are left as they are, as two homes have much by the same name, but the same words always become the same.</summary>
    public static string Words(string own, int longest)
    {
        var plain = own.Trim().ToLowerInvariant();
        if (plain.Length == 0 || plain is "alex" or "sam" || plain.Sum(c => c) % 4 == 0) return own;
        var (mark, cased) = (" " + (own == own.ToLowerInvariant() ? Mark.ToLowerInvariant() : Mark), own);
        return (cased.Length + mark.Length > longest ? cased[..Math.Max(0, longest - mark.Length)] : cased) + mark;
    }

    /// <summary>What of the other home's is in a text, apart from the ids it was asked with.</summary>
    public static IEnumerable<string> FoundIn(string text, string asked = "") => Anything().Matches(text).Where(m => !asked.Contains(m.Value, StringComparison.OrdinalIgnoreCase))
        .Select(m => text[Math.Max(0, m.Index - 60)..Math.Min(text.Length, m.Index + m.Length + 40)].ReplaceLineEndings(" ")).Distinct().Take(3);

    /// <summary>An answer about a thing of theirs, and the same about a thing nobody has, read alike: the ids asked with are the one difference there may be.</summary>
    public static string Alike(string answer) => NobodysNumber().Replace(NobodysId().Replace(answer, Start), m => $"{Numbers + (long.Parse(m.Value, CultureInfo.InvariantCulture) % 10_000)}");

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    public static partial Regex Id();

    [GeneratedRegex($"(?i:{Mark})|{Start}-?[0-9a-f]{{4}}-?[0-9a-f]{{4}}-?[0-9a-f]{{4}}-?[0-9a-f]{{12}}|{NotInside}730[0-9]{{6}}(?![0-9])")]
    private static partial Regex Anything();

    [GeneratedRegex(NotInside + "91[0-8][0-9]{6}(?![0-9])")]
    private static partial Regex NobodysNumber();

    [GeneratedRegex(NobodysStart + "[0-9a-f]{4}(?=-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12})", RegexOptions.IgnoreCase)]
    private static partial Regex NobodysId();
}
