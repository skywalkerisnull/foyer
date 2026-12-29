using Prospera.Server.Infrastructure;

namespace Prospera.Server.Accounts;

/// <summary>
/// How far an account's transactions go, and whether that is old for the account: an everyday account that has been silent for a
/// week probably needs a new file, and one that only gets a transfer each month doesn't.
/// </summary>
/// <param name="Latest">How far it is here: the day of the latest transaction up to today, or the last that a bank feed has whole when that is later; null when there is neither.</param>
/// <param name="DaysAgo">How long ago that is, or how long ago the account was opened when there is none.</param>
/// <param name="UsualDays">How long the account can be expected to go without one.</param>
/// <param name="QuietDays">Never old before this, however busy the account is.</param>
public sealed record AccountRecords(DateOnly? Latest, int DaysAgo, int UsualDays, int QuietDays)
{
    /// <summary>Whether something may be missing after the latest transaction.</summary>
    public bool IsOld => DaysAgo > QuietDays && DaysAgo > UsualDays;

    /// <summary>
    /// Whether the silence can hardly be the account's own, so that something was paid in it that isn't here. A card that is used now and then goes longer than its longest gap so far by chance: after a few
    /// purchases that says nothing yet.
    /// </summary>
    public bool IsMissingSome { get; private init; }

    /// <param name="openedOn">The day of the account's opening balance.</param>
    /// <param name="days">Days with transactions, in any order. Those after today, and those too far back, are left out.</param>
    /// <param name="today">The day it is.</param>
    /// <param name="by">What the household goes by.</param>
    /// <param name="coveredTo">The last day that a bank feed has whole, which says that a quiet week was quiet; null without one. What is usual still goes by the transactions.</param>
    public static AccountRecords Of(DateOnly openedOn, IEnumerable<DateOnly> days, DateOnly today, RecordDays by, DateOnly? coveredTo = null)
    {
        var covered = coveredTo > today ? today : coveredTo;
        var past = days.Where(d => d <= today).Distinct().Order().ToList();
        if (past.Count == 0) return new(covered, today.DayNumber - (covered ?? openedOn).DayNumber, by.Unknown, by.Quiet);
        var latest = past[^1];
        var window = past.Where(d => d.DayNumber >= latest.DayNumber - by.Window).ToList();
        var gaps = window.Zip(window.Skip(1), (a, b) => b.DayNumber - a.DayNumber).ToList();
        var usual = window.Count < by.Fewest ? by.Unknown : gaps.Max();
        var until = covered > latest ? covered.Value : latest;
        var ago = today.DayNumber - until.DayNumber;
        return new(until, ago, usual, by.Quiet) { IsMissingSome = window.Count >= by.Fewest && (IsEven(gaps) || IsEvenSlowly(past) || ChanceOf(gaps, ago) <= LeastChance) };
    }

    /// <summary>With less than this it isn't taken for chance.</summary>
    private const double LeastChance = 0.1;

    /// <summary>Like clockwork, as weekly shopping or a monthly repayment, so that one that didn't come is missed at once.</summary>
    private static bool IsEven(List<int> gaps) => gaps.Count >= 3 && gaps.Max() <= 2 * gaps.Min();

    /// <summary>
    /// How far back to look for payments that are weeks apart: four monthly ones are 89 to 92 days from the first to the last, so 13 weeks seldom have them all.
    /// </summary>
    internal const int SlowWindow = 182;

    private const int Slow = 14;

    /// <summary>The same of the last four, when each came two weeks or more after the one before.</summary>
    private static bool IsEvenSlowly(List<DateOnly> past)
    {
        var last = past.TakeLast(4).ToList();
        if (last.Count < 4 || last[^1].DayNumber - last[0].DayNumber > SlowWindow) return false;
        var gaps = last.Zip(last.Skip(1), (a, b) => b.DayNumber - a.DayNumber).ToList();
        return gaps.Min() >= Slow && IsEven(gaps);
    }

    /// <summary>
    /// How likely an account whose payments come by chance is to go so long without one, when so many gaps came to so many days: (sum / (sum + days)) ^ gaps. Two gaps of 28 days in all and then 52 days
    /// of nothing are 12 in a hundred. Four of 8 days in all and then 17 are 1.
    /// </summary>
    private static double ChanceOf(List<int> gaps, int days) => Math.Pow((double)gaps.Sum() / (gaps.Sum() + days), gaps.Count);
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
