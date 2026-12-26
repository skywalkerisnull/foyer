namespace Prospera.Server.Reconciliations;

/// <summary>A transaction as the search for a difference sees it.</summary>
/// <param name="MatchText">Its description as duplicate checks compare it.</param>
/// <param name="Ticked">Ticked in the reconciliation under way.</param>
/// <param name="Reconciled">On a finished statement already.</param>
internal sealed record Line(Guid Id, DateOnly Date, long Cents, string MatchText, bool Ticked = false, bool Reconciled = false);

internal enum HintType { TickExact, UntickExact, WrongSign, Repeat, JustAfter, EarlierStatement, OpeningBalance }

/// <summary>One possible explanation. <see cref="Line"/> and <see cref="Other"/> are the transactions it is about.</summary>
internal sealed record Hint(HintType Type, Line? Line = null, Line? Other = null, DateOnly? Date = null, long Cents = 0);

/// <summary>What is being explained.</summary>
/// <param name="Difference">The statement's balance less what the ticked transactions come to.</param>
/// <param name="Lines">Those on no finished statement, dated up to the statement date.</param>
/// <param name="Reconciled">Some already on finished statements, to notice one of these arriving twice.</param>
/// <param name="After">Transactions dated after the statement date.</param>
/// <param name="Earlier">The first earlier statement that doesn't agree, and by how much.</param>
/// <param name="FirstTime">Nothing was reconciled before.</param>
internal sealed record Search(long Difference, DateOnly StatementDate, IReadOnlyList<Line> Lines, IReadOnlyList<Line> Reconciled, IReadOnlyList<Line> After,
    (DateOnly Date, long Cents)? Earlier, bool FirstTime, DateOnly OpeningDate, long OpeningCents);

/// <summary>
/// Looks for the usual reasons a statement doesn't come out: one transaction, one the wrong way round, one there twice, one
/// that fell after the date, or a start that was already wrong. It only suggests; any of them may be chance.
/// </summary>
internal static class DifferenceFinder
{
    /// <summary>How far apart two can be and still look like one thing twice.</summary>
    public const int RepeatDays = 3;
    /// <summary>How long after the statement date still counts as just after.</summary>
    public const int AfterDays = 5;
    /// <summary>The most of one kind.</summary>
    public const int Most = 3;

    public static IReadOnlyList<Hint> Find(Search search)
    {
        var difference = search.Difference;
        if (difference == 0) return [];
        var newest = search.Lines.OrderByDescending(l => l.Date).ThenBy(l => l.Id).ToList();
        var hints = new List<Hint>();

        hints.AddRange(newest.Where(l => !l.Ticked && l.Cents == difference).Take(Most).Select(l => new Hint(HintType.TickExact, l)));
        hints.AddRange(newest.Where(l => l.Ticked && l.Cents == -difference).Take(Most).Select(l => new Hint(HintType.UntickExact, l)));
        // A ticked one entered the wrong way round is out by twice itself. An unticked one would need to be the other way to fit.
        hints.AddRange(newest.Where(l => l.Ticked ? l.Cents * 2 == -difference : l.Cents == -difference).Take(Most).Select(l => new Hint(HintType.WrongSign, l)));
        hints.AddRange(Repeats(search).Take(Most));
        hints.AddRange(search.After
            .Where(l => l.Cents == difference && l.Date > search.StatementDate && l.Date <= search.StatementDate.AddDays(AfterDays))
            .OrderBy(l => l.Date).ThenBy(l => l.Id).Take(Most).Select(l => new Hint(HintType.JustAfter, l)));
        if (search.Earlier is var (date, cents)) hints.Add(new(HintType.EarlierStatement, Date: date, Cents: cents));
        // With something still to tick, it is too soon to blame where the account started, unless it was out by this much before.
        if (search.FirstTime && (search.Lines.All(l => l.Ticked) || search.Earlier?.Cents == difference))
        {
            hints.Add(new(HintType.OpeningBalance, Date: search.OpeningDate, Cents: search.OpeningCents + difference));
        }

        return hints;
    }

    /// <summary>Pairs with one amount and description a few days apart, the ones the size of the difference first.</summary>
    private static IEnumerable<Hint> Repeats(Search search) =>
        search.Lines.Concat(search.Reconciled)
            .GroupBy(l => (l.Cents, l.MatchText))
            .SelectMany(same =>
            {
                var inOrder = same.OrderBy(l => l.Date).ThenBy(l => l.Id).ToList();
                return inOrder.Zip(inOrder.Skip(1))
                    .Where(p => !(p.First.Reconciled && p.Second.Reconciled) && p.Second.Date.DayNumber - p.First.Date.DayNumber <= RepeatDays);
            })
            .OrderByDescending(p => Math.Abs(p.First.Cents) == Math.Abs(search.Difference))
            .ThenByDescending(p => p.Second.Date).ThenBy(p => p.First.Id)
            .Select(p => new Hint(HintType.Repeat, p.First, p.Second));
}
