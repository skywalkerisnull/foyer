namespace Prospera.Forecasting.Behaviours;

/// <summary>
/// A loan's interest up to the start, night by night since the last charge that its opening balance has. What was charged since
/// is posted on the first day, and what has accrued since then waits for the next charge.
/// </summary>
internal static class LoanCatchUp
{
    /// <summary>The charge days after what the balance has in it and before the start, with what each comes to at that day's rate.</summary>
    /// <param name="Waiting">The nights' debt since the last charge, added up.</param>
    public sealed record Interest(IReadOnlyList<(DateOnly On, long Cents)> Charges, long Waiting);

    public static Interest Of(DayContext day, PlanAccount account, LoanTerms terms, Known known)
    {
        var start = day.Plan.Start;
        var through = known.Through < start ? known.Through : start;
        var (charges, nights, charged) = (new List<(DateOnly, long)>(), 0L, 0L);
        for (var night = DayContext.LastOnOrBefore(through, terms.ChargeDay); night < start; night = night.AddDays(1))
        {
            if (night > through && DayContext.LastOnOrBefore(night, terms.ChargeDay) == night)
            {
                var cents = Rates.Interest(Rates.Accrue(nights, LoanBehaviour.RateOn(day.Records, terms, night).RateBp));
                charges.Add((night, cents));
                (nights, charged) = (0, charged + cents);
            }

            // What the balance has was owed until it was repaid, and what it lacks no longer was.
            var more = known.Has.Where(r => r.On > night).Sum(r => r.Cents) - known.Lacks.Where(r => r.On <= night).Sum(r => r.Cents);
            nights += LoanBehaviour.AccruesOn(day, account, charged + more);
        }

        return new(charges, nights);
    }
}
