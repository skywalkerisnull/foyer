namespace Prospera.Forecasting;

/// <summary>
/// What comes in less what goes out on each day of a run, as <see cref="MonthPoint"/> defines them. Money that moves only once and
/// tax that is settled are kept apart, because an average a week would hide them. Together the three are money in, less money out,
/// and one-off.
/// </summary>
public sealed class DailyMoney
{
    private readonly long[] _regular;   // to the close of each day, so that any stretch is one subtraction
    private readonly long[] _spent;
    private readonly Dictionary<Guid, long[]> _byPerson = [];
    private readonly Dictionary<(Guid Source, DateOnly On), OnceMoney> _once = [];

    public DailyMoney(ForecastResult result)
    {
        Result = result;
        var plan = result.Plan;
        var counting = new CashFlow(plan);
        // What was already owed at the start comes on one day, but it is a part of something regular.
        var once = plan.Flows.Where(f => !f.CaughtUp && f.Schedule.Frequency == Frequency.Once).Select(f => f.Id)
            .Concat(plan.Pays.Where(p => p.Schedule.Frequency == Frequency.Once).Select(p => p.Id)).ToHashSet();
        var days = plan.End.DayNumber - plan.Start.DayNumber + 1;
        (_regular, _spent) = (new long[days], new long[days]);
        foreach (var person in plan.People) _byPerson[person.Id] = new long[days];
        var accounts = plan.Accounts.ToDictionary(a => a.Id, a => (a.Owners, Sums: a.Owners.Select(o => _byPerson[o.PersonId]).ToArray()));
        Span<long> moved = stackalloc long[Math.Max(1, plan.Accounts.Select(a => a.Owners.Count).DefaultIfEmpty().Max())];

        foreach (var e in result.Events)
        {
            if (counting.Of(e) == CashFlowKind.None) continue;
            if (e.Kind is EventKind.TaxBill or EventKind.TaxRefund) TaxCents += e.AmountCents;
            else if (e.Source is SourceKind.Flow or SourceKind.Pay && once.Contains(e.SourceId))
            {
                var before = _once.GetValueOrDefault((e.SourceId, e.Date))?.Cents ?? 0;
                _once[(e.SourceId, e.Date)] = new(e.Label, e.Date, before + e.AmountCents);
            }
            else
            {
                var day = e.Date.DayNumber - plan.Start.DayNumber;
                _regular[day] += e.AmountCents;
                if (e.Kind == EventKind.Spending) _spent[day] -= e.AmountCents;
                var (owners, sums) = accounts[e.AccountId];
                // How far it moves each one's share of the balance, as the forecast of one person has it.
                Shares.Moved(e.BalanceAfterCents - e.AmountCents, e.BalanceAfterCents, owners, moved);
                for (var i = 0; i < sums.Length; i++) sums[i][day] += moved[i];
            }
        }

        foreach (var sums in _byPerson.Values.Append(_regular).Append(_spent))
        {
            for (var day = 1; day < days; day++) sums[day] += sums[day - 1];
        }
    }

    public ForecastResult Result { get; }

    /// <summary>Refunds less tax bills.</summary>
    public long TaxCents { get; }

    /// <summary>What moves only once, by what moves it and when.</summary>
    internal IReadOnlyDictionary<(Guid Source, DateOnly On), OnceMoney> Once => _once;

    /// <summary>What is left over in some days, both ends included. Negative when more goes out.</summary>
    public long Left(DateOnly from, DateOnly to) => Sum(_regular, from, to);

    /// <summary>What week-to-week spending takes in some days. It is out of what is left.</summary>
    internal long Spent(DateOnly from, DateOnly to) => Sum(_spent, from, to);

    internal long Left(Guid person, DateOnly from, DateOnly to) => Sum(_byPerson[person], from, to);

    private long Sum(long[] sums, DateOnly from, DateOnly to)
    {
        var first = Result.Plan.Start.DayNumber;
        return sums[to.DayNumber - first] - (from.DayNumber == first ? 0 : sums[from.DayNumber - first - 1]);
    }
}

/// <summary>Money that moves on one day only. Negative when it leaves the everyday, offset and savings accounts.</summary>
public sealed record OnceMoney(string Name, DateOnly On, long Cents);
