namespace Prospera.Server.Goals;

/// <summary>
/// A goal as a stretch of its account's balance: it begins at <paramref name="Floor"/> and is reached at <paramref name="Goal"/>.
/// Balances are signed, so paying a debt down and saving up are the same sum.
/// </summary>
/// <param name="Floor">What earlier goals on the account take, or a debt's lowest balance: the most that was owed.</param>
/// <param name="Goal">The balance at which it is reached.</param>
/// <param name="IsDebt">Whether amounts are what is still owed, instead of what is saved.</param>
internal readonly record struct GoalLine(long Floor, long Goal, bool IsDebt)
{
    /// <summary>The days of a pace that can be told: fewer say little.</summary>
    public const int LeastDays = 28;
    /// <summary>How far ahead anything is said.</summary>
    public const int YearsAhead = 10;

    /// <summary>What a balance means for the goal: saved towards it and no more than it takes, or still owed.</summary>
    public long Amount(long balance) => IsDebt ? Math.Max(0, -balance) : Math.Clamp(balance - Floor, 0, Goal - Floor);

    public bool IsReached(long balance) => balance >= Goal;

    /// <summary>The first of some balances that reaches it; null when none does.</summary>
    public DateOnly? FirstReached(IEnumerable<(DateOnly Date, long Cents)> balances)
    {
        foreach (var (date, cents) in balances)
        {
            if (IsReached(cents)) return date;
        }

        return null;
    }

    /// <summary>The first day it is reached, today when it is now, and the first after that on which there isn't enough any more.</summary>
    /// <param name="now">The balance now.</param>
    /// <param name="today">Today.</param>
    /// <param name="closes">The balance from each day that changes it, from today on.</param>
    public (DateOnly? Reached, DateOnly? ShortAgain) Days(long now, DateOnly today, IEnumerable<(DateOnly Date, long Cents)> closes)
    {
        DateOnly? reached = IsReached(now) ? today : null;
        foreach (var (date, cents) in closes)
        {
            if (reached is null && IsReached(cents)) reached = date;
            else if (reached is not null && !IsReached(cents)) return (reached, date);
        }

        return (reached, null);
    }

    /// <summary>How much of the way a balance is, from 0 to 10000. Only a goal that is reached is at 10000.</summary>
    public int ProgressBp(long balance) =>
        IsReached(balance) ? 10_000 : Goal <= Floor || balance <= Floor ? 0 : (int)((Int128)(balance - Floor) * 10_000 / (Goal - Floor));

    /// <summary>What a gain over some days comes to in an average month.</summary>
    public static long Monthly(long gain, int days) => (long)((Int128)gain * 365 / (12 * days));

    /// <summary>The balance some days ahead if a gain over some days goes on. It stops at the goal.</summary>
    public long AtPace(long balance, long gain, int days, int ahead)
    {
        var then = balance + (Int128)gain * ahead / days;
        return (long)Int128.Min(then, Math.Max(Goal, balance));
    }

    /// <summary>The first day on which that reaches the goal; null when it doesn't within ten years.</summary>
    public DateOnly? PaceDate(long balance, long gain, int days, DateOnly today)
    {
        if (IsReached(balance)) return today;
        if (gain <= 0) return null;
        var ahead = ((Int128)(Goal - balance) * days + gain - 1) / gain;
        var last = today.AddYears(YearsAhead);
        return ahead <= last.DayNumber - today.DayNumber ? today.AddDays((int)ahead) : null;
    }

    /// <summary>What more a week, rounded up to a cent, makes up an amount by a day.</summary>
    public static long ExtraWeekly(long shortCents, DateOnly today, DateOnly by)
    {
        var days = by.DayNumber - today.DayNumber;
        return days <= 0 || shortCents <= 0 ? 0 : (long)(((Int128)shortCents * 7 + days - 1) / days);
    }
}
