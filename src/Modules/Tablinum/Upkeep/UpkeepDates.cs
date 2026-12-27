namespace Tablinum.Upkeep;

/// <summary>When a job comes round: every so many weeks or months from when it was last done, or the same day every year.</summary>
public abstract record Rhythm
{
    private Rhythm() { }

    public sealed record Weeks(int Count) : Rhythm;
    public sealed record Months(int Count) : Rhythm;
    public sealed record Yearly(int Month, int Day) : Rhythm;
}

/// <summary>When a job is due and when it was last done.</summary>
public sealed record JobDates(DateOnly Due, DateOnly? Done);

/// <summary>One time a job was finished: its dates before, and when that made it due.</summary>
public sealed record Finished(Guid Id, DateOnly DoneOn, JobDates Before, DateOnly DueAfter);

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

    /// <summary>What a job's dates are once it's been done on a day. Writing down an older time changes neither.</summary>
    public static JobDates Finish(Rhythm rhythm, JobDates was, DateOnly doneOn)
    {
        if (was.Done > doneOn) return was;
        // The same day again, and already past that: a day of the year would skip one.
        if (rhythm is Rhythm.Yearly && was.Done == doneOn && was.Due > doneOn) return was;
        return new(Next(rhythm, doneOn, was.Due), doneOn);
    }

    /// <summary>
    /// A job's records and dates once one record is gone, as if it had never been. The one after it takes over what it began from, and so on.
    /// A date somebody chose in between, or since, isn't any record's and stays.
    /// </summary>
    public static (IReadOnlyList<Finished> Records, JobDates Dates) Without(Rhythm rhythm, IReadOnlyList<Finished> inOrder, Guid gone, DateOnly dueNow)
    {
        var at = inOrder.TakeWhile(f => f.Id != gone).Count();
        var (rest, dates, moved) = (inOrder.Take(at).ToList(), inOrder[at].Before, inOrder[at].DueAfter);
        foreach (var next in inOrder.Skip(at + 1))
        {
            var before = new JobDates(next.Before.Due == moved ? dates.Due : next.Before.Due, dates.Done);
            moved = next.DueAfter;
            // Unchanged, it keeps what it did then: the schedule may have been another.
            dates = before == next.Before ? new(next.DueAfter, before.Done > next.DoneOn ? before.Done : next.DoneOn) : Finish(rhythm, before, next.DoneOn);
            rest.Add(next with { Before = before, DueAfter = dates.Due });
        }

        return (rest, dates with { Due = dueNow == moved ? dates.Due : dueNow });
    }

    /// <summary>The first one after a day.</summary>
    private static DateOnly After(Rhythm.Yearly y, DateOnly day) => On(y, day.Year) is var thisYear && thisYear > day ? thisYear : On(y, day.Year + 1);

    /// <summary>29 February is the 28th in a year without one.</summary>
    private static DateOnly On(Rhythm.Yearly y, int year) => new(year, y.Month, Math.Min(y.Day, DateTime.DaysInMonth(year, y.Month)));

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
