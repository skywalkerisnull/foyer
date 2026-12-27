using Prospera.Server.Accounts;

namespace Prospera.Server.NetWorth;

/// <summary>An account's balance from the end of a date until the next step.</summary>
public sealed record BalanceStep(DateOnly Date, long BalanceCents);

/// <summary>
/// An account's balance over time. It counts from <paramref name="From"/> to <paramref name="To"/>, both included, or for good
/// when that is null. The steps are in date order and the first is on or before the first date asked about after From.
/// </summary>
public sealed record AccountSeries(Guid AccountId, DateOnly From, DateOnly? To, IReadOnlyList<Share> Shares, IReadOnlyList<BalanceStep> Steps);

/// <summary>Net worth on a date, for the household and each person, and the accounts that began to count since the date before.</summary>
public sealed record NetWorthPoint(DateOnly Date, long HouseholdCents, IReadOnlyDictionary<Guid, long> ByPerson, IReadOnlyList<Guid> AccountsAdded);

/// <summary>Adds accounts up over time.</summary>
public static class NetWorthCalculator
{
    /// <summary>The month ends from <paramref name="from"/> on, and today.</summary>
    public static IReadOnlyList<DateOnly> Dates(DateOnly from, DateOnly today)
    {
        var dates = new List<DateOnly>();
        for (var end = MonthEnd(from); end < today; end = MonthEnd(end.AddDays(1))) dates.Add(end);
        return [.. dates, today];
    }

    public static DateOnly MonthEnd(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    /// <summary>
    /// Net worth on each date, which must be in order. For the first date, the accounts added are those that began in its month.
    /// </summary>
    public static IReadOnlyList<NetWorthPoint> History(IReadOnlyList<AccountSeries> accounts, IReadOnlyList<DateOnly> dates)
    {
        var household = new long[dates.Count];
        var people = dates.Select(_ => accounts.SelectMany(a => a.Shares).Select(s => s.PersonId).Distinct().ToDictionary(id => id, _ => 0L)).ToList();
        var added = dates.Select(_ => new List<Guid>()).ToList();
        foreach (var account in accounts)
        {
            var step = -1;
            for (var i = 0; i < dates.Count; i++)
            {
                while (step + 1 < account.Steps.Count && account.Steps[step + 1].Date <= dates[i]) step++;
                if (step < 0 || dates[i] < account.From || dates[i] > account.To) continue;

                var before = i > 0 ? dates[i - 1] : new DateOnly(dates[i].Year, dates[i].Month, 1).AddDays(-1);
                if (account.From > before) added[i].Add(account.AccountId);
                household[i] += account.Steps[step].BalanceCents;
                foreach (var (person, part) in OwnershipShares.Split(account.Steps[step].BalanceCents, account.Shares)) people[i][person] += part;
            }
        }

        return [.. dates.Select((date, i) => new NetWorthPoint(date, household[i], people[i], added[i]))];
    }
}
