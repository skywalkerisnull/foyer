namespace Prospera.Forecasting.Behaviours;

/// <summary>
/// An account's interest up to the start, night by night since the last interest that its opening balance has. What was due since
/// is posted on the first day, and what has accrued since then waits for the next time.
/// </summary>
internal static class InterestCatchUp
{
    /// <param name="interestDay">The day of the month it is charged or paid.</param>
    /// <param name="atClose">Whether that is at the day's close, for its own night too, as savings are paid. A debt is charged before.</param>
    /// <param name="bearing">What earns or is charged interest, when the balance was this much more than at the opening.</param>
    /// <param name="post">Posts what is due on a day for the nights added up, given how much more the balance was, and says what it came to.</param>
    /// <param name="counts">Whether a night bears interest at all. All do when it is left out.</param>
    /// <returns>The nights since the last interest, added up.</returns>
    public static long Of(DateOnly start, Known known, int interestDay, bool atClose, Func<long, long> bearing, Func<DateOnly, long, long, long> post, Func<DateOnly, bool>? counts = null)
    {
        var through = known.Through < start ? known.Through : start;
        var last = DayContext.LastOnOrBefore(through, interestDay);
        var (nights, posted) = (0L, 0L);
        for (var night = atClose ? last.AddDays(1) : last; night < start; night = night.AddDays(1))
        {
            var isDue = night > through && DayContext.LastOnOrBefore(night, interestDay) == night;
            if (isDue && !atClose) Post(night);
            if (counts?.Invoke(night) != false) nights += bearing(known.Since(night) + posted);
            if (isDue && atClose) Post(night);
        }

        return nights;

        void Post(DateOnly on)
        {
            posted += post(on, nights, known.Since(on) + posted);
            nights = 0;
        }
    }
}
