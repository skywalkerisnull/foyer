namespace Tablinum.Upkeep;

/// <summary>When a job comes round: every so many weeks or months from when it was last done, or the same day every year.</summary>
public abstract record Rhythm
{
    private Rhythm() { }

    public sealed record Weeks(int Count) : Rhythm;
    public sealed record Months(int Count) : Rhythm;
    public sealed record Yearly(int Month, int Day) : Rhythm;
}

/// <summary>The date rules for upkeep, and nothing else: no clock, no database.</summary>
public static class UpkeepDates
{
    /// <summary>Done this close before its day of the year, a job counts as that year's.</summary>
    public const int EarlyDays = 60;

    /// <summary>
    /// When a job is next due after being done. Counted from the day it was done, late or early; a month without that day ends sooner
    /// (31 January and a month is 28 February). For a day of the year it's always the one after the one it was due for, so a job done early
    /// isn't asked for again days later; and one done so late that the next is less than <see cref="EarlyDays"/> away has done that one too.
    /// </summary>
    public static DateOnly Next(Rhythm rhythm, DateOnly doneOn, DateOnly wasDue) => rhythm switch
    {
        Rhythm.Weeks w => doneOn.AddDays(7 * w.Count),
        Rhythm.Months m => doneOn.AddMonths(m.Count),
        Rhythm.Yearly y => After(y, Later(wasDue, doneOn.AddDays(EarlyDays))),
        _ => throw new ArgumentOutOfRangeException(nameof(rhythm)),
    };

    /// <summary>
    /// When a job is due that has just been set up or changed: counted from when it was last done, or from today when it hasn't been. What's
    /// overdue by that stays so.
    /// </summary>
    public static DateOnly First(Rhythm rhythm, DateOnly? lastDone, DateOnly today) => rhythm switch
    {
        Rhythm.Yearly y when lastDone is { } done => After(y, Later(done.AddDays(EarlyDays), today.AddDays(-1))),
        Rhythm.Yearly y => After(y, today.AddDays(-1)),
        _ => Next(rhythm, lastDone ?? today, today),
    };

    /// <summary>The first one after a day.</summary>
    private static DateOnly After(Rhythm.Yearly y, DateOnly day) => On(y, day.Year) is var thisYear && thisYear > day ? thisYear : On(y, day.Year + 1);

    /// <summary>29 February is the 28th in a year without one.</summary>
    private static DateOnly On(Rhythm.Yearly y, int year) => new(year, y.Month, Math.Min(y.Day, DateTime.DaysInMonth(year, y.Month)));

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
