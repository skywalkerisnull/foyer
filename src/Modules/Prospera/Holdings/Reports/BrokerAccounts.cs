namespace Prospera.Server.Holdings.Reports;

/// <summary>
/// Which shares account a report is for, by the prints of the broker's accounts it is from. A household can have several of them, one for each adult, and they must
/// not end up in one another's.
/// </summary>
internal static class BrokerAccounts
{
    /// <param name="prints">Those of the report; none when it doesn't say.</param>
    /// <param name="known">Those of the reports that were brought in, by shares account.</param>
    /// <returns>True when the account has had only others, or this one went into another account.</returns>
    public static bool IsOther(IReadOnlyCollection<string> prints, ILookup<Guid, string> known, Guid accountId)
    {
        var had = known[accountId].ToHashSet(StringComparer.Ordinal);
        return prints.Any(p => !had.Contains(p) && (had.Count > 0 || known.Any(a => a.Contains(p))));
    }

    /// <summary>The account it went into before, or else the only one there is. Null when neither says it for certain, so that a person does.</summary>
    /// <param name="open">Every account that a report can go into.</param>
    public static Guid? Choose(IReadOnlyCollection<string> prints, ILookup<Guid, string> known, IReadOnlyList<Guid> open)
    {
        var fits = open.Where(a => prints.Count > 0 && known[a].Any() && !IsOther(prints, known, a)).Take(2).ToList();
        if (fits.Count == 1) return fits[0];
        return open.Count == 1 && !IsOther(prints, known, open[0]) ? open[0] : null;
    }
}
