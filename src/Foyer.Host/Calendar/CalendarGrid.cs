namespace Foyer.Host.Calendar;

/// <summary>Something on the calendar, by the clock of whoever is looking.</summary>
/// <param name="Starts">Null for what lasts all day or has no time.</param>
/// <param name="Lasts">How long it really is: when the clocks change, not what the times on it say.</param>
public sealed record Placed(int Id, DateOnly First, DateOnly Last, DateTime? Starts = null, DateTime? Ends = null, TimeSpan Lasts = default)
{
    /// <summary>It has no time to say: it lasts all day, or from one midnight to another.</summary>
    public bool IsAllDay => Starts is not { } from || (Ends is { } to && to > from && from.TimeOfDay == TimeSpan.Zero && to.TimeOfDay == TimeSpan.Zero);
    /// <summary>It goes with what's on all day, over the hours of a week.</summary>
    public bool IsWhole => IsAllDay || Lasts >= TimeSpan.FromDays(1);
}

/// <summary>One of them across a week: a line in its day, or a bar over several.</summary>
/// <param name="Column">Of the week's seven, from 0.</param>
/// <param name="Before">It began in an earlier week.</param>
/// <param name="After">It goes on into the next.</param>
public sealed record Bar(int Id, int Column, int Span, int Lane, bool Before, bool After);

/// <summary>A week of a month.</summary>
/// <param name="Counts">How many are on, each day.</param>
/// <param name="More">How many of those there's no room for.</param>
public sealed record WeekRow(DateOnly First, IReadOnlyList<Bar> Bars, IReadOnlyList<int> Counts, IReadOnlyList<int> More);

/// <summary>One of them in a day's hours, beside those at the same time.</summary>
/// <param name="From">In minutes from midnight, as the clock on the wall says.</param>
/// <param name="Lane">Which place across, of <paramref name="Lanes"/>.</param>
public sealed record Block(int Id, int Column, int From, int To, int Lane, int Lanes);

/// <summary>Where things go on a month and a week. Only sums: nothing here knows what anything is.</summary>
internal static class CalendarGrid
{
    public const int Midnight = 24 * 60;
    /// <summary>What's shorter is drawn this long, in minutes, so it can be read and pressed.</summary>
    public const int Least = 45;
    /// <summary>The hours a week shows when nothing is on outside them.</summary>
    public const int Morning = 7, Evening = 21;

    /// <summary>The first days of the weeks a month is in: four to six.</summary>
    public static IReadOnlyList<DateOnly> Weeks(DateOnly month, DayOfWeek starts)
    {
        var (first, next) = (new DateOnly(month.Year, month.Month, 1), new DateOnly(month.Year, month.Month, 1).AddMonths(1));
        var weeks = new List<DateOnly>();
        for (var week = IWeeks.StartOf(first, starts); week < next; week = week.AddDays(7)) weeks.Add(week);
        return weeks;
    }

    /// <summary>A week's lines and bars. The bars come first, the longest on top, so they stay straight; then each day's own, in the order given.</summary>
    /// <param name="most">How many there's room for on a day.</param>
    public static WeekRow Week(IEnumerable<Placed> all, DateOnly first, int most = int.MaxValue)
    {
        var last = first.AddDays(6);
        var lanes = new List<bool[]>();
        var bars = new List<Bar>();
        var (counts, more) = (new int[7], new int[7]);
        foreach (var one in all.Where(p => p.First <= last && p.Last >= first).OrderBy(p => p.Last == p.First).ThenBy(p => p.Last == p.First ? 0 : p.First.DayNumber).ThenBy(p => p.First.DayNumber - p.Last.DayNumber))
        {
            var from = Math.Max(0, one.First.DayNumber - first.DayNumber);
            var to = Math.Min(6, one.Last.DayNumber - first.DayNumber);
            var lane = lanes.FindIndex(taken => !taken.AsSpan(from, to - from + 1).Contains(true));
            if (lane < 0)
            {
                lane = lanes.Count;
                lanes.Add(new bool[7]);
            }

            lanes[lane].AsSpan(from, to - from + 1).Fill(true);
            for (var day = from; day <= to; day++)
            {
                counts[day]++;
                if (lane >= most) more[day]++;
            }

            if (lane < most) bars.Add(new(one.Id, from, to - from + 1, lane, one.First < first, one.Last > last));
        }

        return new(first, bars, counts, more);
    }

    /// <summary>What has a time, in each of seven days' hours. One that goes over midnight is in both.</summary>
    public static IReadOnlyList<Block> Blocks(IEnumerable<Placed> all, DateOnly first)
    {
        var timed = all.Where(p => !p.IsWhole).ToList();
        var blocks = new List<Block>();
        for (var column = 0; column < 7; column++)
        {
            var day = first.AddDays(column);
            var group = new List<(int Id, int From, int To, int Lane)>();
            var ends = 0;
            foreach (var (id, from, to) in timed.Where(p => p.First <= day && p.Last >= day).Select(p => On(p, day)).OrderBy(p => p.From).ThenByDescending(p => p.To))
            {
                if (from >= ends) Close();
                // The first place across that's free by then.
                var lane = 0;
                while (group.Any(g => g.Lane == lane && g.To > from)) lane++;
                group.Add((id, from, to, lane));
                ends = Math.Max(ends, to);
            }

            Close();

            void Close()
            {
                if (group.Count == 0) return;
                var lanes = group.Max(g => g.Lane) + 1;
                blocks.AddRange(group.Select(g => new Block(g.Id, column, g.From, g.To, g.Lane, lanes)));
                group.Clear();
            }
        }

        return blocks;
    }

    private static (int Id, int From, int To) On(Placed one, DateOnly day)
    {
        var from = one.First == day ? Minutes(one.Starts!.Value) : 0;
        var to = one.Last > day ? Midnight : one.Ends is not { } ends ? from : DateOnly.FromDateTime(ends) > day ? Midnight : Minutes(ends);
        // The clocks went back while it was on: it ends by the clock at or before it began.
        if (one.First == day && one.Last == day && to <= from) to = from + (int)one.Lasts.TotalMinutes;
        to = Math.Min(Midnight, Math.Max(to, from + Least));
        return (one.Id, Math.Min(from, to - Least), to);
    }

    /// <summary>The hours to draw: the day's, and out to whatever is on or is now, so nothing is ever left out unsaid.</summary>
    public static (int From, int To) Hours(IReadOnlyCollection<Block> blocks, int? now, bool whole)
    {
        if (whole) return (0, 24);
        var from = Math.Min(blocks.Count > 0 ? blocks.Min(b => b.From) : Midnight, now ?? Midnight) / 60;
        var to = (Math.Max(blocks.Count > 0 ? blocks.Max(b => b.To) : 0, now ?? 0) + 59) / 60;
        return (Math.Min(Morning, from), Math.Max(Evening, to));
    }

    public static int Minutes(DateTime at) => (int)at.TimeOfDay.TotalMinutes;
}
