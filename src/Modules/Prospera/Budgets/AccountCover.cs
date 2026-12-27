namespace Prospera.Server.Budgets;

/// <summary>Something recurring that is still to come into or go out of one account.</summary>
/// <param name="Cents">From the account's side: positive for money in.</param>
/// <param name="Late">Past its day and not seen.</param>
/// <param name="OtherHasIt">Whether the account at the other end has shown it already.</param>
public sealed record AccountDue(Guid ItemId, string Name, DateOnly Due, long Cents, bool Late = false, bool OtherHasIt = false)
{
    /// <summary>The date of what will pay it in this account, entered already and still to come here.</summary>
    public DateOnly? EnteredOn { get; init; }

    /// <summary>Money in that can't be counted until it arrives: it is late, or was sent and isn't here yet.</summary>
    public bool IsAwaited => Cents > 0 && (Late || OtherHasIt);

    /// <summary>The day it changes the balance from. What is late goes out today, and what comes in today counts from tomorrow.</summary>
    public DateOnly CountedOn(DateOnly today) => Cents > 0 && Due <= today ? today.AddDays(1) : Due < today ? today : Due;
}

/// <summary>An account that won't hold enough for what is due from it before its next top-up.</summary>
/// <param name="ShortCents">How much is missing at the lowest, above zero.</param>
/// <param name="ShortFrom">The first day it would hold less than nothing.</param>
/// <param name="LowestOn">The day it would hold the least.</param>
/// <param name="Counted">Everything that takes it from what it holds today to there, by day.</param>
/// <param name="NextTopUp">The next money in; null when none is planned in the days looked at.</param>
/// <param name="Awaited">Money in that was due or sent and isn't here, which isn't counted.</param>
public sealed record AccountShortage(long ShortCents, DateOnly ShortFrom, DateOnly LowestOn, IReadOnlyList<AccountDue> Counted, AccountDue? NextTopUp, IReadOnlyList<AccountDue> Awaited);

/// <summary>Whether one account covers what is due from it. Safe to spend can't say: it takes a budget's accounts together.</summary>
public static class AccountCover
{
    /// <summary>
    /// The lowest the account comes to by the day of its next top-up, or in <see cref="SafeToSpend.WindowDays"/> days when none is
    /// planned. Null when that isn't below zero, or nothing is due out of it by then.
    /// </summary>
    public static AccountShortage? Of(long balanceCents, DateOnly today, IReadOnlyList<AccountDue> dues)
    {
        var last = today.AddDays(SafeToSpend.WindowDays - 1);
        var counted = dues.Where(d => !d.IsAwaited && d.CountedOn(today) <= last).OrderBy(d => d.CountedOn(today)).ThenBy(d => d.Due).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.ItemId).ToList();
        var topUp = counted.Find(d => d.Cents > 0);
        var until = topUp?.CountedOn(today) ?? last;
        // A balance changes only on days with something due, so those are the days to look at.
        var days = counted.Where(d => d.Cents < 0).Select(d => d.CountedOn(today)).Where(d => d <= until).Distinct().Select(day => (Day: day, Cents: HeldOn(day))).ToList();
        if (days.Count == 0 || days.MinBy(d => d.Cents) is not { Cents: < 0 } lowest) return null;
        return new(-lowest.Cents, days.First(d => d.Cents < 0).Day, lowest.Day, [.. counted.Where(d => d.CountedOn(today) <= lowest.Day)], topUp, [.. dues.Where(d => d.IsAwaited).OrderBy(d => d.Due)]);

        long HeldOn(DateOnly day) => balanceCents + counted.Where(d => d.CountedOn(today) <= day).Sum(d => d.Cents);
    }
}
