using System;
using System.Text.RegularExpressions;

namespace Feeding.Helpers;

/// <summary>
/// Spelling-tolerant matching for food/meal name searches. The catalogue uses
/// Australian spellings (e.g. "Greek Yoghurt"), so a caregiver typing the US
/// spelling ("greek yogurt") got "No matches" from a plain substring search and
/// could only create a duplicate. This normalises BOTH the candidate name and
/// the query to a canonical form before matching, so either spelling works.
/// Extend <see cref="Synonyms"/> as more AU/US (or common-typo) variants surface.
/// </summary>
public static class FoodSearch
{
    // Applied to both sides, so a match works whichever spelling each uses.
    // Keep these to true spelling variants of the SAME ingredient — not
    // different foods (don't map e.g. courgette↔zucchini here if a future
    // catalogue might list both distinctly).
    private static readonly (string Variant, string Canonical)[] Synonyms =
    {
        ("yoghurt", "yogurt"),
        ("yoghourt", "yogurt"),
    };

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Lower-case, trim, collapse whitespace and fold known spelling
    /// variants to a canonical form.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = text.Trim().ToLowerInvariant();
        foreach (var (variant, canonical) in Synonyms)
            s = s.Replace(variant, canonical, StringComparison.Ordinal);
        return Whitespace.Replace(s, " ");
    }

    /// <summary>True if <paramref name="candidate"/> contains <paramref name="query"/>
    /// after spelling-tolerant normalisation. An empty query matches everything.</summary>
    public static bool Contains(string? candidate, string? query)
    {
        var q = Normalize(query);
        if (q.Length == 0) return true;
        return Normalize(candidate).Contains(q, StringComparison.Ordinal);
    }

    /// <summary>True if the two names are the same food after normalisation —
    /// used to suppress a "+ Add 'x'" affordance that would duplicate an
    /// existing catalogue entry under a different spelling.</summary>
    public static bool SameName(string? a, string? b) =>
        Normalize(a) == Normalize(b);
}
