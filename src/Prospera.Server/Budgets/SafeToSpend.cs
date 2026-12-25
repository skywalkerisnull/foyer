namespace Prospera.Server.Budgets;

/// <summary>What the accounts would hold at the end of a day.</summary>
public sealed record SafeDay(DateOnly Date, long Cents);

/// <summary>What can be spent until the next pay, and the working behind it.</summary>
/// <param name="SafeCents">The low point less what is held; negative when the accounts would run short.</param>
/// <param name="LowPointOn">The first day the accounts would hold the least.</param>
/// <param name="HeldCents">What is set aside for bills after these days.</param>
/// <param name="NextPay">The day of the next pay, or the day taken for it when none is known.</param>
public sealed record SafeToSpendResult(
    long SafeCents, long CashCents, long LowPointCents, DateOnly LowPointOn, long HeldCents, DateOnly NextPay, IReadOnlyList<SafeDay> Days);

/// <summary>
/// How much can be spent before the next pay without the accounts running short in the five weeks from today, if the plan is
/// otherwise followed.
/// </summary>
public static class SafeToSpend
{
    /// <summary>How many days it looks at, today included.</summary>
    public const int WindowDays = 35;
    /// <summary>How far off the next pay is taken to be when none is known.</summary>
    public const int DaysToAnUnknownPay = 7;

    /// <param name="cashCents">What the accounts hold today, a card's debt being negative.</param>
    /// <param name="nextPay">The next day money comes in after today; null when none is known.</param>
    /// <param name="scheduled">What is still to come in, positive, and go out, negative. Anything before today counts today.</param>
    /// <param name="spendingWeekly">The Spending envelopes' weekly amounts. They are reserved from the next pay on.</param>
    /// <param name="setAside">For each Set aside envelope, what is left and the bills it has to pay in these days.</param>
    public static SafeToSpendResult Calculate(
        long cashCents, DateOnly today, DateOnly? nextPay, IReadOnlyList<(DateOnly Date, long Cents)> scheduled, IReadOnlyList<long> spendingWeekly,
        IReadOnlyList<(long LeftCents, long DueInWindowCents)> setAside)
    {
        var pay = nextPay ?? today.AddDays(DaysToAnUnknownPay);
        var days = Enumerable.Range(0, WindowDays).Select(today.AddDays)
            .Select(day => new SafeDay(day, cashCents + scheduled.Where(s => s.Date <= day).Sum(s => s.Cents) - spendingWeekly.Sum(weekly => BudgetCalendar.PartsBetween(weekly, pay, day))))
            .ToList();
        var low = days.MinBy(d => d.Cents)!;
        var held = setAside.Sum(e => Math.Max(0, e.LeftCents - e.DueInWindowCents));
        return new(low.Cents - held, cashCents, low.Cents, low.Date, held, pay, days);
    }
}
