using Prospera.Server.Infrastructure;

namespace Prospera.Server.Accounts;

/// <summary>
/// How far an account's transactions go, and whether that is old for the account: an everyday account that has been silent for a
/// week probably needs a new file, and one that only gets a transfer each month doesn't.
/// </summary>
/// <param name="Latest">The day of the latest transaction up to today; null when there is none.</param>
/// <param name="DaysAgo">How long ago that is, or how long ago the account was opened when there is none.</param>
/// <param name="UsualDays">How long the account can be expected to go without one.</param>
/// <param name="QuietDays">Never old before this, however busy the account is.</param>
public sealed record AccountRecords(DateOnly? Latest, int DaysAgo, int UsualDays, int QuietDays)
{
    /// <summary>Whether something may be missing after the latest transaction.</summary>
    public bool IsOld => DaysAgo > QuietDays && DaysAgo > UsualDays;

    /// <param name="openedOn">The day of the account's opening balance.</param>
    /// <param name="days">Days with transactions, in any order. Those after today, and those too far back, are left out.</param>
    /// <param name="today">The day it is.</param>
    /// <param name="by">What the household goes by.</param>
    public static AccountRecords Of(DateOnly openedOn, IEnumerable<DateOnly> days, DateOnly today, RecordDays by)
    {
        var past = days.Where(d => d <= today).Distinct().Order().ToList();
        if (past.Count == 0) return new(null, today.DayNumber - openedOn.DayNumber, by.Unknown, by.Quiet);
        var latest = past[^1];
        var window = past.Where(d => d.DayNumber >= latest.DayNumber - by.Window).ToList();
        var usual = window.Count < by.Fewest ? by.Unknown : window.Zip(window.Skip(1), (a, b) => b.DayNumber - a.DayNumber).Max();
        return new(latest, today.DayNumber - latest.DayNumber, usual, by.Quiet);
    }
}

/// <summary>What <see cref="AccountRecords"/> goes by, as the household chose.</summary>
/// <param name="Window">How far before the latest transaction to look for what is usual.</param>
/// <param name="Quiet">Never old before this, however busy the account is.</param>
/// <param name="Fewest">With fewer days with transactions than this there is nothing to go by.</param>
/// <param name="Unknown">How long an account with nothing to go by is expected to go without one.</param>
public readonly record struct RecordDays(int Window, int Quiet, int Fewest, int Unknown)
{
    internal static RecordDays Of(HomeChoices settings) =>
        new(settings.Get(ProsperaSettings.RecordsLookBack), settings.Get(ProsperaSettings.RecordsQuiet), settings.Get(ProsperaSettings.RecordsFewest), settings.Get(ProsperaSettings.RecordsUnknown));
}
