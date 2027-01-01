namespace Tablinum.Upkeep;

/// <summary>When a job comes round: every so many weeks or months from when it was last done, the same day every year, one time and no more, or only when it's wanted.</summary>
public abstract record Rhythm
{
    private Rhythm() { }

    public sealed record Weeks(int Count) : Rhythm;
    public sealed record Months(int Count) : Rhythm;
    public sealed record Yearly(int Month, int Day) : Rhythm;
    public sealed record Once : Rhythm;
    public sealed record WhenNeeded : Rhythm;
}

/// <summary>What made a job due when it is: being done, a schedule that's new or changed, or somebody saying so.</summary>
public enum DueBy
{
    Done = 0,
    Schedule = 1,
    Person = 2,
}

/// <summary>When a job is due, when it was last done, and what made it due then. Nothing is due of one that's over, or that waits to be wanted.</summary>
public sealed record JobDates(DateOnly? Due, DateOnly? Done, DueBy By = DueBy.Done);

/// <summary>One time a job was finished: its dates before, and when that made it due.</summary>
public sealed record Finished(Guid Id, DateOnly DoneOn, JobDates Before, DateOnly? DueAfter);

/// <summary>The date rules for upkeep, and nothing else: no clock, no database.</summary>
public static class UpkeepDates
{
    /// <summary>
    /// When a job is next due after being done. Counted from the day it was done, late or early; a month without that day ends sooner
    /// (31 January and a month is 28 February). For a day of the year it's always the one after the one it was due for, so a job done early
    /// isn't asked for again days later; and one done so late that the next is less than <paramref name="early"/> days away has done that one too
    /// (<see cref="TablinumSettings.EarlyCounts"/>). Null when there's no next time to say.
    /// </summary>
    public static DateOnly? Next(Rhythm rhythm, DateOnly doneOn, DateOnly? wasDue, int early) => rhythm switch
    {
        Rhythm.Weeks w => doneOn.AddDays(7 * w.Count),
        Rhythm.Months m => doneOn.AddMonths(m.Count),
        Rhythm.Yearly y => After(y, Later(wasDue ?? doneOn, doneOn.AddDays(early))),
        Rhythm.Once or Rhythm.WhenNeeded => null,
        _ => throw new ArgumentOutOfRangeException(nameof(rhythm)),
    };

    /// <summary>
    /// When a job is due that has just been set up or changed: counted from when it was last done, or from today when it hasn't been. What's
    /// overdue by that stays so. Null for one done once, whose day somebody has to say, and for one done only when it's wanted.
    /// </summary>
    public static DateOnly? First(Rhythm rhythm, DateOnly? lastDone, DateOnly today, int early) => rhythm switch
    {
        Rhythm.Yearly y when lastDone is { } done => After(y, Later(done.AddDays(early), today.AddDays(-1))),
        Rhythm.Yearly y => After(y, today.AddDays(-1)),
        _ => Next(rhythm, lastDone ?? today, today, early),
    };

    /// <summary>What a job's dates are once it's been done on a day. Writing down an older time changes neither.</summary>
    public static JobDates Finish(Rhythm rhythm, JobDates was, DateOnly doneOn, int early)
    {
        // Once is once, whenever it was.
        if (rhythm is Rhythm.Once) return new(null, was.Done > doneOn ? was.Done : doneOn);
        if (was.Done > doneOn) return was;
        // The same day again, and already past that: a day of the year would skip one.
        if (rhythm is Rhythm.Yearly && was.Done == doneOn && was.Due > doneOn) return was;
        return new(Next(rhythm, doneOn, was.Due, early), doneOn);
    }

    /// <summary>
    /// A job's records and dates once one record is gone, as if it had never been. The one after it takes over what it began from, and so on.
    /// A date somebody chose in between, or since, stays. One that a new schedule made is worked out again.
    /// </summary>
    public static (IReadOnlyList<Finished> Records, JobDates Dates) Without(Rhythm rhythm, IReadOnlyList<Finished> inOrder, Guid gone, JobDates now, int early)
    {
        var at = inOrder.TakeWhile(f => f.Id != gone).Count();
        var (rest, dates) = (inOrder.Take(at).ToList(), inOrder[at].Before);
        foreach (var next in inOrder.Skip(at + 1))
        {
            var before = Carry(next.Before);
            // Unchanged, it keeps what it did then: the schedule may have been another.
            dates = before != next.Before ? Finish(rhythm, before, next.DoneOn, early)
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
            : new(Rescheduled(rhythm, was, dates.Done, early), dates.Done, DueBy.Schedule);
    }

    /// <summary>
    /// The date a new schedule made, once the last time the job was done turns out to be another, or never. Never done, a job counted in weeks or
    /// months keeps the one it has: there's nothing else to count from.
    /// </summary>
    private static DateOnly? Rescheduled(Rhythm rhythm, JobDates was, DateOnly? done, int early)
    {
        if (rhythm is not Rhythm.Yearly y) return done is { } day ? Next(rhythm, day, was.Due, early) : was.Due;
        if (was.Due is not { } due) return null;
        // The year before's was passed over only because the job had just been done.
        var before = On(y, due.Year - 1);
        return was.Done is { } gone && before >= gone && before <= gone.AddDays(early) && !(done?.AddDays(early) >= before) ? before : was.Due;
    }

    /// <summary>The first one after a day.</summary>
    private static DateOnly After(Rhythm.Yearly y, DateOnly day) => On(y, day.Year) is var thisYear && thisYear > day ? thisYear : On(y, day.Year + 1);

    /// <summary>29 February is the 28th in a year without one.</summary>
    private static DateOnly On(Rhythm.Yearly y, int year) => new(year, y.Month, Math.Min(y.Day, DateTime.DaysInMonth(year, y.Month)));

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
