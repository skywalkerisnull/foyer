namespace Prospera.Server.Budgets;

/// <summary>What the accounts would hold at the end of a day.</summary>
public sealed record SafeDay(DateOnly Date, long Cents);

/// <summary>What can be spent until the next pay, and the working behind it.</summary>
/// <param name="SafeCents">The low point less what is held; negative when the accounts would run short.</param>
/// <param name="LowPointOn">The first day the accounts would hold the least.</param>
/// <param name="HeldCents">What is set aside for bills after these days.</param>
/// <param name="NextPay">The day of the next pay; null when there is none in these days.</param>
/// <param name="ReservedFrom">The day the envelopes' amounts are reserved from: the next pay, or tomorrow without one.</param>
public sealed record SafeToSpendResult(
    long SafeCents, long CashCents, long LowPointCents, DateOnly LowPointOn, long HeldCents, DateOnly? NextPay, DateOnly ReservedFrom, IReadOnlyList<SafeDay> Days);

/// <summary>A Spending envelope: what its amounts come to between two days, and its unpaid bills as positive amounts.</summary>
public sealed record SpendingReserve(Func<DateOnly, DateOnly, long> BudgetBetween, IReadOnlyList<(DateOnly Due, long Cents)> Bills);

/// <summary>
/// How much can be spent before the next pay without the accounts running short in the days it looks at, if the plan is
/// otherwise followed.
/// </summary>
public static class SafeToSpend
{
    /// <summary>The day the Spending envelopes' amounts are reserved from. A pay after the days it looks at is no help in them.</summary>
    public static DateOnly ReservedFrom(DateOnly today, int days, DateOnly? nextPay) => Within(today, days, nextPay) ?? today.AddDays(1);

    /// <param name="cashCents">What the accounts hold today, a card's debt being negative.</param>
    /// <param name="ahead">How many days it looks at, today included: <see cref="ProsperaSettings.SafeWindow"/>.</param>
    /// <param name="nextPay">The next day money comes in after today; null when none is known.</param>
    /// <param name="scheduled">
    /// What is still to come in, positive, and go out, negative, apart from the Spending envelopes' bills. Anything before today
    /// counts today, and money in that is due today is given as tomorrow's until it arrives.
    /// </param>
    /// <param name="spending">
    /// The Spending envelopes. From the next pay on, each takes the larger of its amount so far and its bills so far, because the
    /// amount is there to pay them. Until then its bills come off as they fall due.
    /// </param>
    /// <param name="setAside">For each Set aside envelope, what is left and the bills it has to pay in these days.</param>
    public static SafeToSpendResult Calculate(
        long cashCents, DateOnly today, int ahead, DateOnly? nextPay, IReadOnlyList<(DateOnly Date, long Cents)> scheduled, IReadOnlyList<SpendingReserve> spending,
        IReadOnlyList<(long LeftCents, long DueInWindowCents)> setAside)
    {
        var from = ReservedFrom(today, ahead, nextPay);
        var days = Enumerable.Range(0, ahead).Select(today.AddDays)
            .Select(day => new SafeDay(day, cashCents + scheduled.Where(s => s.Date <= day).Sum(s => s.Cents) - spending.Sum(e => Taken(e, day))))
            .ToList();
        var low = days.MinBy(d => d.Cents)!;
        var held = setAside.Sum(e => Math.Max(0, e.LeftCents - e.DueInWindowCents));
        return new(low.Cents - held, cashCents, low.Cents, low.Date, held, Within(today, ahead, nextPay), from, days);

        long Taken(SpendingReserve e, DateOnly day) => e.Bills.Where(b => b.Due < from && b.Due <= day).Sum(b => b.Cents)
            + Math.Max(e.BudgetBetween(from, day), e.Bills.Where(b => b.Due >= from && b.Due <= day).Sum(b => b.Cents));
    }

    private static DateOnly? Within(DateOnly today, int days, DateOnly? pay) => pay > today && pay < today.AddDays(days) ? pay : null;
}
