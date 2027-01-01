using System.Globalization;

namespace Tablinum.Bins;

/// <summary>When a bin is collected.</summary>
public abstract record BinTimes
{
    /// <param name="Known">Any day of a week it's collected in, from which the rest are counted. Null only for every week.</param>
    /// <param name="Day">Null for the home's usual day.</param>
    public sealed record Every(int Weeks, DateOnly? Known, DayOfWeek? Day) : BinTimes;
    public sealed record Weekly(IReadOnlyList<DayOfWeek> Days) : BinTimes;
    public sealed record On(IReadOnlyList<DateOnly> Days) : BinTimes;
}

/// <summary>What a public holiday does to collections.</summary>
public enum HolidayRule
{
    /// <summary>Nothing.</summary>
    Usual,
    /// <summary>That day's are a day later.</summary>
    Later,
    /// <summary>That day's and the rest of the week's are a day later.</summary>
    Week,
    /// <summary>Somebody says each time.</summary>
    Ask,
}

/// <summary>One bin, as far as its days go.</summary>
/// <param name="Changes">What somebody said of a day its schedule has: the day it's collected instead, or null for not at all.</param>
public sealed record BinPlan(Guid Id, BinTimes Times, DateOnly? PausedFrom = null, DateOnly? PausedUntil = null, IReadOnlyDictionary<DateOnly, DateOnly?>? Changes = null)
{
    public bool IsPaused(DateOnly day) => PausedFrom is { } from && day >= from && (PausedUntil is not { } until || day <= until);
}

/// <param name="Never">The days of the year there's no collection.</param>
/// <param name="Holidays">Those somebody said are public holidays.</param>
public sealed record HomeRule(DayOfWeek Usual, HolidayRule Holiday, IReadOnlyCollection<(int Month, int Day)> Never, IReadOnlySet<DateOnly> Holidays)
{
    public bool IsNever(DateOnly day) => Never.Contains((day.Month, day.Day));
    /// <summary>Whether the rule has anything to say of it.</summary>
    public bool IsOff(DateOnly day) => IsNever(day) || (Holiday != HolidayRule.Usual && Holidays.Contains(day));
}

/// <param name="Planned">The day its schedule has.</param>
public sealed record Collection(Guid Bin, DateOnly Day, DateOnly Planned);

/// <param name="Asks">Nobody has said which day instead, and the home wants to be asked.</param>
/// <param name="ByHand">Somebody said it isn't collected.</param>
public sealed record NoCollection(Guid Bin, DateOnly Planned, bool Asks, bool ByHand);

/// <summary>Which days bins are collected. Only sums: nothing here knows today or reads anything.</summary>
public static class BinRules
{
    /// <summary>The furthest somebody may move one. A holiday never moves one as far.</summary>
    public const int MostMoved = 14;

    /// <summary>Weeks are counted from Monday to Sunday, whichever day this home's calendar starts them on.</summary>
    public static DateOnly WeekOf(DateOnly day) => IWeeks.StartOf(day, DayOfWeek.Monday);

    /// <summary>The days a schedule has, first and last included.</summary>
    public static IEnumerable<DateOnly> Planned(BinTimes times, DayOfWeek usual, DateOnly first, DateOnly last)
    {
        if (times is BinTimes.On on) return on.Days.Where(d => d >= first && d <= last).Distinct().Order();
        return Enumerable.Range(0, Math.Max(0, last.DayNumber - first.DayNumber + 1)).Select(first.AddDays).Where(d => times switch
        {
            BinTimes.Weekly w => w.Days.Contains(d.DayOfWeek),
            BinTimes.Every e => d.DayOfWeek == (e.Day ?? usual) && (e.Weeks == 1 || (e.Known is { } known && (WeekOf(d).DayNumber - WeekOf(known).DayNumber) / 7 % e.Weeks == 0)),
            _ => false,
        });
    }

    /// <summary>What's collected from the first day to the last, by day, and what would have been and isn't.</summary>
    public static (IReadOnlyList<Collection> On, IReadOnlyList<NoCollection> Off) Days(IEnumerable<BinPlan> bins, HomeRule home, DateOnly first, DateOnly last)
    {
        var (on, off) = (new List<Collection>(), new List<NoCollection>());
        foreach (var bin in bins)
        {
            foreach (var planned in Planned(bin.Times, home.Usual, first.AddDays(-MostMoved), last.AddDays(MostMoved)))
            {
                DateOnly? day;
                var byHand = bin.Changes?.TryGetValue(planned, out var said) == true;
                if (byHand) day = bin.Changes![planned];
                else if (!home.IsOff(planned) && home.Holiday != HolidayRule.Week) day = planned;
                else day = home.Holiday switch
                {
                    HolidayRule.Later => Later(planned, home),
                    HolidayRule.Week => RestOfWeek(planned, home),
                    _ => null,
                };
                if (bin.IsPaused(day ?? planned)) continue;
                if (day is not { } its)
                {
                    if (planned >= first && planned <= last) off.Add(new(bin.Id, planned, !byHand && home.Holiday == HolidayRule.Ask, byHand));
                }
                // Moved onto its next one, it's still one collection.
                else if (its >= first && its <= last && !on.Any(c => c.Bin == bin.Id && c.Day == its)) on.Add(new(bin.Id, its, planned));
            }
        }

        // A stable sort: bins stay in the order given.
        return ([.. on.OrderBy(c => c.Day)], [.. off.OrderBy(c => c.Planned)]);
    }

    private static DateOnly Later(DateOnly day, HomeRule home)
    {
        for (var n = 0; n < MostMoved && home.IsOff(day); n++) day = day.AddDays(1);
        return day;
    }

    /// <summary>A day later for each holiday of its week until then, whether or not anything is collected on that one.</summary>
    private static DateOnly RestOfWeek(DateOnly planned, HomeRule home)
    {
        var (week, day) = (WeekOf(planned), planned);
        while (true)
        {
            var moved = planned.AddDays(Enumerable.Range(0, day.DayNumber - week.DayNumber + 1).Count(n => home.IsOff(week.AddDays(n))));
            if (moved == day) return day;
            day = moved;
        }
    }

    /// <summary>Whose turn a day's collection is: a week each, from Monday.</summary>
    public static Guid? Turn(IReadOnlyList<Guid> people, DateOnly since, DateOnly day)
    {
        if (people.Count == 0) return null;
        var week = (WeekOf(day).DayNumber - WeekOf(since).DayNumber) / 7;
        return people[((week % people.Count) + people.Count) % people.Count];
    }

    private static readonly string[] Written = ["d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMM d yyyy", "d/M yyyy"];

    /// <summary>"25 December, 1 January" as days of the year, and what wasn't one.</summary>
    public static (IReadOnlyList<(int Month, int Day)> Days, IReadOnlyList<string> Not) DaysOfYear(string said)
    {
        var (days, not) = (new List<(int, int)>(), new List<string>());
        foreach (var one in said.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // A leap year, so that 29 February is a day.
            if (DateOnly.TryParseExact(one + " 2028", Written, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var day)) days.Add((day.Month, day.Day));
            else not.Add(one);
        }

        return (days, not);
    }
}
