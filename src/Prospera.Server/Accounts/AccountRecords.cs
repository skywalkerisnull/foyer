namespace Prospera.Server.Accounts;

/// <summary>
/// How far an account's transactions go, and whether that is old for the account: an everyday account that has been silent for a
/// week probably needs a new file, and one that only gets a transfer each month doesn't.
/// </summary>
/// <param name="Latest">The day of the latest transaction up to today; null when there is none.</param>
/// <param name="DaysAgo">How long ago that is, or how long ago the account was opened when there is none.</param>
/// <param name="UsualDays">How long the account can be expected to go without one.</param>
public sealed record AccountRecords(DateOnly? Latest, int DaysAgo, int UsualDays)
{
    /// <summary>How far before the latest transaction to look for what is usual: 13 weeks.</summary>
    public const int WindowDays = 91;
    /// <summary>Never old before this, however busy the account is.</summary>
    private const int FreshDays = 7;
    /// <summary>With fewer days than this there is nothing to go by.</summary>
    private const int FewestDays = 3;
    private const int UnknownDays = 35;

    /// <summary>Whether something may be missing after the latest transaction.</summary>
    public bool IsOld => DaysAgo > FreshDays && DaysAgo > UsualDays;

    /// <param name="openedOn">The day of the account's opening balance.</param>
    /// <param name="days">Days with transactions, in any order. Those after today, and those too far back, are left out.</param>
    public static AccountRecords Of(DateOnly openedOn, IEnumerable<DateOnly> days, DateOnly today)
    {
        var past = days.Where(d => d <= today).Distinct().Order().ToList();
        if (past.Count == 0) return new(null, today.DayNumber - openedOn.DayNumber, UnknownDays);
        var latest = past[^1];
        var window = past.Where(d => d.DayNumber >= latest.DayNumber - WindowDays).ToList();
        var usual = window.Count < FewestDays ? UnknownDays : window.Zip(window.Skip(1), (a, b) => b.DayNumber - a.DayNumber).Max();
        return new(latest, today.DayNumber - latest.DayNumber, usual);
    }
}
