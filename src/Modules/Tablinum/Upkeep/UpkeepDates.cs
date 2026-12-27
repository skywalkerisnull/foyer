namespace Tablinum.Upkeep;

/// <summary>When a job comes round: every so many weeks or months from when it was last done, or the same day every year.</summary>
public abstract record Rhythm
{
    private Rhythm() { }

    public sealed record Weeks(int Count) : Rhythm;
    public sealed record Months(int Count) : Rhythm;
    public sealed record Yearly(int Month, int Day) : Rhythm;
}

/// <summary>What made a job due when it is: being done, a schedule that's new or changed, or somebody saying so.</summary>
public enum DueBy
{
    Done = 0,
    Schedule = 1,
    Person = 2,
}

/// <summary>When a job is due, when it was last done, and what made it due then.</summary>
public sealed record JobDates(DateOnly Due, DateOnly? Done, DueBy By = DueBy.Done);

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
    /// A date somebody chose in between, or since, stays. One that a new schedule made is worked out again.
    /// </summary>
    public static (IReadOnlyList<Finished> Records, JobDates Dates) Without(Rhythm rhythm, IReadOnlyList<Finished> inOrder, Guid gone, JobDates now)
    {
        var at = inOrder.TakeWhile(f => f.Id != gone).Count();
        var (rest, dates) = (inOrder.Take(at).ToList(), inOrder[at].Before);
        foreach (var next in inOrder.Skip(at + 1))
        {
            var before = Carry(next.Before);
            // Unchanged, it keeps what it did then: the schedule may have been another.
            dates = before != next.Before ? Finish(rhythm, before, next.DoneOn)
                : before.Done >= next.DoneOn && next.DueAfter == before.Due ? before
                : new(next.DueAfter, before.Done > next.DoneOn ? before.Done : next.DoneOn);
            rest.Add(next with { Before = before, DueAfter = dates.Due });
        }

        return (rest, Carry(now));

        // What a date becomes that came after the one that's gone. It never depends on the day it's taken back, or what's overdue would be put off.
        JobDates Carry(JobDates was) =>
            was.By == DueBy.Person ? was with { Done = dates.Done }
            : was.By == DueBy.Done ? dates
            : was.Done == dates.Done ? was
            : dates.By == DueBy.Person ? dates
            : new(Rescheduled(rhythm, was, dates.Done), dates.Done, DueBy.Schedule);
    }

    /// <summary>
    /// The date a new schedule made, once the last time the job was done turns out to be another, or never. Never done, a job counted in weeks or
    /// months keeps the one it has: there's nothing else to count from.
    /// </summary>
    private static DateOnly Rescheduled(Rhythm rhythm, JobDates was, DateOnly? done)
    {
        if (rhythm is not Rhythm.Yearly y) return done is { } day ? Next(rhythm, day, was.Due) : was.Due;
        // The year before's was passed over only because the job had just been done.
        var before = On(y, was.Due.Year - 1);
        return was.Done is { } gone && before >= gone && before <= gone.AddDays(EarlyDays) && !(done?.AddDays(EarlyDays) >= before) ? before : was.Due;
    }

    /// <summary>The first one after a day.</summary>
    private static DateOnly After(Rhythm.Yearly y, DateOnly day) => On(y, day.Year) is var thisYear && thisYear > day ? thisYear : On(y, day.Year + 1);

    /// <summary>29 February is the 28th in a year without one.</summary>
    private static DateOnly On(Rhythm.Yearly y, int year) => new(year, y.Month, Math.Min(y.Day, DateTime.DaysInMonth(year, y.Month)));

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
