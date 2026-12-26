using Prospera.Contracts.V1;

namespace Prospera.Server.Holdings;

/// <summary>What holdings were worth over a period against what was put in, for a chart.</summary>
internal static class HoldingHistory
{
    /// <summary>The day whose end a period starts from; null for all time.</summary>
    public static DateOnly? StartOf(HoldingPeriod period, DateOnly today) => period switch
    {
        HoldingPeriod.OneMonth => today.AddMonths(-1),
        HoldingPeriod.ThreeMonths => today.AddMonths(-3),
        HoldingPeriod.SixMonths => today.AddMonths(-6),
        HoldingPeriod.OneYear => today.AddYears(-1),
        HoldingPeriod.FinancialYear => new(FinancialYear(today) - 1, 6, 30),
        _ => null,
    };

    /// <summary>The year that a day's financial year ends in.</summary>
    public static int FinancialYear(DateOnly day) => day.Month >= 7 ? day.Year + 1 : day.Year;

    /// <summary>Each day up to three months, each week up to a year, else each month's end; the first and the last always.</summary>
    public static IReadOnlyList<DateOnly> Dates(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber;
        var dates = new SortedSet<DateOnly> { from, to };
        if (days <= 366)
        {
            for (var day = to; day > from; day = day.AddDays(days <= 93 ? -1 : -7)) dates.Add(day);
        }
        else
        {
            for (var month = new DateOnly(from.Year, from.Month, 1).AddMonths(1); month <= to; month = month.AddMonths(1)) dates.Add(month.AddDays(-1));
        }

        return [.. dates];
    }

    /// <summary>One point for each date. A holding whose gain isn't known over the whole period is left out of all of them.</summary>
    public static (IReadOnlyList<(DateOnly Date, long Worth, long PutIn)> Points, int LeavesOut) Of(IReadOnlyList<(SecurityBook Book, HoldingLine Line)> all, DateOnly? start, DateOnly today)
    {
        if (all.Count == 0) return ([], 0);
        var known = all.Where(h => HoldingReturn.Of(h.Book, h.Line, start, today).GainCents is not null).ToList();
        if (known.Count == 0) return ([], all.Count);
        var first = known.Min(h => h.Line.First);
        var points = Dates(start > first ? start.Value : first, today).Select(date =>
        {
            var (worth, gain) = (0L, 0L);
            foreach (var (book, line) in known)
            {
                var did = HoldingReturn.Of(book, line, start, date);
                (worth, gain) = checked((worth + did.EndCents, gain + did.GainCents!.Value));
            }

            return (date, worth, worth - gain);
        });
        return ([.. points], all.Count - known.Count);
    }
}
