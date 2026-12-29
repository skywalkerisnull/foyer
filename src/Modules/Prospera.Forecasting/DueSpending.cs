namespace Prospera.Forecasting;

/// <summary>The day something first ran, once it has.</summary>
internal sealed class FirstDay
{
    public DateOnly? On { get; set; }
}

/// <summary>A spending line during a run, with what its bills and repayments were when its amount was decided.</summary>
internal sealed class DueSpending
{
    private readonly Plan _plan;
    private readonly DateOnly _decided;
    private readonly SetBills? _bills;
    private readonly Dictionary<Guid, long> _lastRepaid = [];
    private long? _repaidThen;
    private long _spare;

    public DueSpending(SpendingLine line, Plan plan, IReadOnlyList<Forecaster.DueFlow> flows)
    {
        (Line, _plan) = (line, plan);
        var asAt = line.Set?.From ?? line.AmountAsAt;
        _decided = asAt > plan.Start ? asAt.Value : plan.Start;
        Weekly = new(line.Set?.WeeklyCents ?? line.WeeklyCents, line.Index, 0, asAt, plan);
        if (line.Set is not null) _bills = new(line.Kept, plan, flows, _decided);
    }

    public SpendingLine Line { get; }

    /// <summary>The first day the thing it is spent on ran, by any of its lines; the lines of one thing share it.</summary>
    public required FirstDay First { get; init; }

    /// <summary>The amount; once decided, only what repayments leave of it, and for one that a scenario set also its bills.</summary>
    public Indexed Weekly { get; private set; }

    public bool Runs(DateOnly day) => day >= (Line.From ?? _plan.Start) && day <= (Line.To ?? _plan.End);

    /// <summary>
    /// Takes the repayments off on the day the amount is as at, even when the line starts later, because prices raise only the
    /// rest. It may be less than nothing, when the amount doesn't cover them.
    /// </summary>
    public void Decide(DateOnly day, Dictionary<Guid, long> repaid)
    {
        if (_bills is null && Line.Repays is null) return;
        if (_bills is not null) Remember(repaid);
        if (_repaidThen is not null || day < _decided) return;
        _repaidThen = _bills is null ? Repaid(repaid) : Taken();
        _spare = Weekly.Cents - _repaidThen.Value - (_bills?.Decide(day) ?? 0);
        Weekly = new(_spare, Line.Index, 0, day, _plan);
    }

    /// <summary>What is left of the amount today.</summary>
    public long Left(DateOnly day, Dictionary<Guid, long> repaid)
    {
        if (Line.Set is { } set) return IsDone(repaid) ? 0 : Rates.Portion(Math.Max(0, LeftOfSet(day)), set.ShareBp, 10_000);
        if (Line.Repays is null) return Weekly.Cents;
        return IsDone(repaid) ? 0 : Math.Max(0, Weekly.Cents - Math.Max(0, Repaid(repaid) - _repaidThen!.Value));
    }

    /// <summary>What a week comes to at a day's time of the year.</summary>
    public long InMonth(long left, DateOnly day) => Line.Months is { } months ? Rates.Portion(left, months[day.Month - 1], 10_000) : left;

    /// <summary>What an envelope's bills and repayments come to and the amount a scenario set for it, when they are more than that.</summary>
    public (long Needed, long Amount)? PassedBy(DateOnly day, Dictionary<Guid, long> repaid)
    {
        if (_bills is null || IsDone(repaid) || LeftOfSet(day) is not (< 0 and var left)) return null;
        var needed = _bills.Weekly(day) + Taken();
        return (needed, needed + left);
    }

    /// <summary>What a repayment that has just ended frees; with the last of them, also what they left, if nothing else is paid from it.</summary>
    public long Freed(long was, Dictionary<Guid, long> repaid) =>
        Share(was) + (Line.Repays!.Only && Repaid(repaid) == 0 ? Math.Max(0, _spare) : 0);

    /// <summary>What is left as prices raise it, less what has changed since the amount was set.</summary>
    private long LeftOfSet(DateOnly day) => Weekly.Cents - _bills!.Since(day) - (Taken() - _repaidThen!.Value);

    private bool IsDone(Dictionary<Guid, long> repaid) => Line.Repays is { Only: true } && Repaid(repaid) == 0;

    /// <summary>What repayments take of a set amount. One that has ended still does: its money is freed, not spent.</summary>
    private long Taken() => _lastRepaid.Values.Sum();

    private void Remember(Dictionary<Guid, long> repaid)
    {
        foreach (var account in Line.Repays?.Accounts ?? [])
        {
            if (repaid.GetValueOrDefault(account) is > 0 and var now) _lastRepaid[account] = now;
        }
    }

    private long Repaid(Dictionary<Guid, long> repaid)
    {
        // Asked for each envelope each day, so without anything to throw away.
        var (accounts, sum) = (Line.Repays!.Accounts, 0L);
        for (var i = 0; i < accounts.Count; i++) sum = checked(sum + repaid.GetValueOrDefault(accounts[i]));
        return Share(sum);
    }

    private long Share(long cents) => Rates.Portion(cents, Line.Repays!.ShareBp, 10_000);

    /// <summary>The bills in an envelope that a scenario set, as every change leaves them.</summary>
    private sealed class SetBills
    {
        private readonly List<Bill> _bills = [];
        /// <summary>Those that aren't in the plan by themselves, which nothing changes.</summary>
        private readonly long _others;

        public SetBills(Kept? kept, Plan plan, IReadOnlyList<Forecaster.DueFlow> flows, DateOnly decided)
        {
            _others = kept?.BillsWeekly ?? 0;
            foreach (var bill in kept?.Bills ?? [])
            {
                var recorded = (plan.Records ?? plan).Flows.Where(f => f.Id == bill.Flow && f.Schedule.PerYear > 0).ToList();
                if (recorded.Count == 0) continue;
                _others -= bill.Weekly;
                var last = recorded.Any(f => f.Schedule.Last is null) ? null : recorded.Max(f => f.Schedule.Last);
                _bills.Add(new([.. flows.Where(f => f.Flow.Id == bill.Flow && f.Flow.Schedule.PerYear > 0).OrderBy(f => f.Flow.Schedule.Last ?? DateOnly.MaxValue)], last, decided));
            }
        }

        public long Decide(DateOnly day)
        {
            foreach (var bill in _bills) bill.Decide(day);
            return Weekly(day);
        }

        public long Weekly(DateOnly day) => _others + _bills.Sum(b => b.Weekly(day));

        /// <summary>How much more they take than when the amount was set, besides their yearly rise, which the amount has too.</summary>
        public long Since(DateOnly day) => _bills.Sum(b => b.Since(day));
    }

    /// <param name="parts">Its parts by date, as changes have split it.</param>
    /// <param name="last">Its last day in the records, if it ends by itself.</param>
    private sealed class Bill(List<Forecaster.DueFlow> parts, DateOnly? last, DateOnly decided)
    {
        private Forecaster.DueFlow? _then;

        public void Decide(DateOnly day) => _then = On(day);

        public long Weekly(DateOnly day) => Of(On(day));

        public long Since(DateOnly day) => On(day) is var now && now == _then ? 0 : Of(now) - Of(_then);

        private static long Of(Forecaster.DueFlow? part) => part is null ? 0 : Rates.Weekly(part.Amount.Cents * part.Flow.Schedule.PerYear);

        /// <summary>The part in force on a day. One that has ended by itself since the amount was set goes on being kept for.</summary>
        private Forecaster.DueFlow? On(DateOnly day)
        {
            foreach (var part in parts)
            {
                if (part.Flow.Schedule.NextAfter(day.AddDays(-1)) is not null) return part;
            }

            return parts.Count > 0 && last is not null && parts[^1].Flow.Schedule.Last == last && parts[^1].Flow.Schedule.NextAfter(decided.AddDays(-1)) is not null ? parts[^1] : null;
        }
    }
}
