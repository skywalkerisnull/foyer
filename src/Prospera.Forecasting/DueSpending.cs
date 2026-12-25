namespace Prospera.Forecasting;

/// <summary>A spending line during a run, with what its repayments were when its amount was decided.</summary>
internal sealed class DueSpending(SpendingLine line, Plan plan)
{
    private readonly DateOnly _decided = line.AmountAsAt > plan.Start ? line.AmountAsAt.Value : plan.Start;
    private long? _repaidThen;
    private long _spare;
    private bool _asked;

    public SpendingLine Line => line;

    /// <summary>The amount; once decided, only what repayments leave of it.</summary>
    public Indexed Weekly { get; private set; } = new(line.WeeklyCents, line.Index, 0, line.AmountAsAt, plan);

    public bool Runs(DateOnly day) => day >= (line.From ?? plan.Start) && day <= (line.To ?? plan.End);

    /// <summary>
    /// Takes the repayments off on the day the amount is as at, even when the line starts later, because prices raise only the
    /// rest. It may be less than nothing, when the amount doesn't cover them.
    /// </summary>
    public void Decide(DateOnly day, IReadOnlyDictionary<Guid, long> repaid)
    {
        if (line.Repays is null || _repaidThen is not null || day < _decided) return;
        _repaidThen = Repaid(repaid);
        _spare = Weekly.Cents - _repaidThen.Value;
        Weekly = new(_spare, line.Index, 0, day, plan);
    }

    /// <summary>What is left of the amount today.</summary>
    public long Left(IReadOnlyDictionary<Guid, long> repaid)
    {
        if (line.Repays is null) return Weekly.Cents;
        var now = Repaid(repaid);
        return line.Repays.Only && now == 0 ? 0 : Math.Max(0, Weekly.Cents - Math.Max(0, now - _repaidThen!.Value));
    }

    /// <summary>What an envelope's bills and repayments come to, when that is more than a scenario set for it. Asked on its first day.</summary>
    public long? PassedBy(IReadOnlyDictionary<Guid, long> repaid)
    {
        if (line.SetCents is not { } set || _asked) return null;
        _asked = true;
        var needed = (line.Kept?.BillsWeekly ?? 0) + (line.Repays?.Accounts.Sum(a => repaid.GetValueOrDefault(a)) ?? 0);
        return needed > set ? needed : null;
    }

    /// <summary>What a repayment that has just ended frees; with the last of them, also what they left, if nothing else is paid from it.</summary>
    public long Freed(long was, IReadOnlyDictionary<Guid, long> repaid) =>
        Share(was) + (line.Repays!.Only && Repaid(repaid) == 0 ? Math.Max(0, _spare) : 0);

    private long Repaid(IReadOnlyDictionary<Guid, long> repaid) => Share(line.Repays!.Accounts.Sum(a => repaid.GetValueOrDefault(a)));

    private long Share(long cents) => Rates.Portion(cents, line.Repays!.ShareBp, 10_000);
}
