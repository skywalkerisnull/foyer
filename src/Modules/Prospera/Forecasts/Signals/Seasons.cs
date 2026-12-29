using Prospera.Forecasting;

namespace Prospera.Server.Forecasts.Signals;

/// <summary>What months are like in one kind of spending, where every full year of its records says the same.</summary>
/// <param name="Months">What a day of each month has, January first, in ten-thousandths of a day of the year. Over a year's days they come to 10,000.</param>
/// <param name="Years">How many full years say so.</param>
/// <param name="Lately">The same for the days that the average is of: over 10,000 when it is of dear months.</param>
/// <param name="IsPartly">Whether the average has a part of a dear month's days. What is paid once in it, such as a yearly bill, may be in the other part.</param>
/// <param name="LastYearCents">What 52 weeks come to by the last twelve full months, which have each month once.</param>
/// <param name="Past">What the dearest month came to in each year that all of it is known of, oldest first.</param>
/// <param name="UsualCents">What a month usually comes to.</param>
/// <param name="HasTurned">Whether something regular ended or began within the year. The last twelve months are then as if it had been so all along.</param>
internal sealed record Season(IReadOnlyList<int> Months, int Years, int Lately, bool IsPartly, long LastYearCents, IReadOnlyList<PastMonth> Past, long UsualCents, bool HasTurned = false)
{
    /// <summary>With less than this in its days, an average says nothing of the rest of the year: the yearly bill isn't in it.</summary>
    public const int LeastLately = 4_000;

    /// <summary>Whether the recent weeks can't say what a year comes to, so that it goes by the last one.</summary>
    public bool IsByLastYear(GoingOn goes, int weeks) => HasTurned || Lately < LeastLately || IsPartly || goes.Seldom.Count > 0 || goes.Counted.Count < weeks;

    /// <summary>
    /// What 52 weeks come to. The recent weeks say it best, as they know of a new price, once they are divided by what their days have of the year. They can't when a payment in them counts for less than it was,
    /// for that has its part of the year already, nor when they have only some days of a dear month, nor with less than a payment a week, when 13 weeks have three or four of a monthly one.
    /// </summary>
    public long YearCents(GoingOn goes, int weeks) => IsByLastYear(goes, weeks) ? LastYearCents : Rates.Portion(Rates.Portion(goes.Cents, 52, weeks), 10_000, Lately);
}

/// <param name="Cents">Without a sign.</param>
internal sealed record PastMonth(int Year, int Month, long Cents);

/// <summary>
/// Finds which months are dearer or cheaper than the rest of the year. Two Decembers can be dear by chance, so a month only counts when every year has it on the same side, by a quarter or more and
/// by several times what a usual month differs between the years; and then for the least that any year shows. One that stays dear when it is over is a new price, whichever month it began in.
/// </summary>
internal static class Seasons
{
    public const int LeastYears = 2, MostYears = 3;

    /// <summary>How many days are between two payments that come each fortnight, with a holiday between.</summary>
    private const int LeastFortnight = 12, MostFortnight = 16;

    /// <summary>In ten-thousandths of a usual month.</summary>
    private const int LeastShown = 2_500;

    /// <summary>In a common year. What 29 February has makes no difference that anyone could see.</summary>
    private static readonly int[] Days = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];

    /// <summary>What was known on a day of a flow's months. Null when no month stands out, or nobody can say.</summary>
    /// <param name="readFrom">The first day that payments were read from. A year that began before it would seem to have months of nothing.</param>
    /// <param name="isOn">Whether what is unusual for the flow is left out of its average, and so here.</param>
    /// <param name="again">Payments that a person said will happen again: none of them is a one-off.</param>
    public static Season? Of(Known known, DateOnly readFrom, Caution caution, bool isOn = true, IReadOnlySet<Guid>? again = null)
    {
        if (!known.Flow.MoneyOut || known.Flow.IsTransfer || known.Usual is not { } weeks) return null;
        var end = known.Before;
        if (end.AddYears(-LeastYears) is var least && (least < readFrom || least < known.Flow.Since)) return null;
        var since = Began(known);
        if (since < readFrom) since = readFrom;
        var count = Enumerable.Range(1, MostYears).TakeWhile(back => end.AddYears(-back) >= since).Count();
        if (count < LeastYears) return null;
        var start = end.AddYears(-count);
        var days = ByDay(known, new(start, end.AddDays(-1)), isOn ? caution : null, again);
        var years = new List<long[]>();
        for (var back = 1; back <= count; back++)
        {
            if (Year(days, start, end.AddYears(-back), end.AddYears(1 - back)) is not { } year) return null;
            years.Add(year);
        }

        var full = FullMonths(days, start);
        if (Shown(years, full) is not { } shown) return null;
        var lately = 0L;
        for (var on = weeks.From; on <= weeks.To; on = on.AddDays(1)) lately += shown.Months[on.Month - 1];
        var last = full.TakeLast(12).ToList();
        var most = shown.Months.Index().MaxBy(m => m.Item).Index + 1;
        var found = new Season(shown.Months, count, (int)(lately / (7 * weeks.Count)), IsPartly(weeks, shown.Way), Rates.Portion(-last.Sum(m => m.Cents), 364, last.Sum(m => m.Days)),
            [.. full.Where(m => m.First.Month == most).Select(m => new PastMonth(m.First.Year, most, m.Cents))], UsualSizes.Middle([.. last.Select(m => m.Cents).Order()]));
        // Days that aren't in the records would seem to be ones when nothing was spent any more.
        var isShort = known.Flow.Ended is { Count: > 0 } ended && Main(known).Any(a => ended.TryGetValue(a, out var on) && on < end.AddDays(-1));
        return !isShort && Turned(days, start, end, shown.Way) is { } turned ? From(found, turned, last, shown.Way) : found;
    }

    private static bool IsPartly(Weeks weeks, int[] way) => (way[weeks.From.Month - 1] > 0 && weeks.From.Day > 1) || (way[weeks.To.Month - 1] > 0 && weeks.To.AddDays(1).Day > 1);

    /// <summary>From what level usual days went to what other one, a day in ten-thousandths of a cent, and between which days: none before the first is of the new one, and none from the second on of the old.</summary>
    private sealed record Turn(Int128 Before, Int128 Now, DateOnly From, DateOnly To);

    /// <summary>With fewer of its days that aren't dear, a month back says nothing of the level.</summary>
    private const int LeastUsual = 14;

    /// <summary>How many months back there are on the older side at least.</summary>
    private const int LeastBefore = 2;

    /// <summary>How many times better than chance two levels tell the months apart than one does (their F), and twice that with only one month of the new. Measured (the design, section 4).</summary>
    private const double LeastSure = 20;

    /// <summary>
    /// Whether what is spent on usual days went to another level within the last year and stayed there: childcare that ended, lessons that began. It goes by whole months back from the day, so that what is paid
    /// monthly is in each once, and one of them may have some of both. The best place to part them decides, when it is far better than none.
    /// </summary>
    private static Turn? Turned(long[] spent, DateOnly start, DateOnly end, int[] way)
    {
        var (months, earlier) = (Back(0), Back(12));

        Turn? best = null;
        var most = 0d;
        for (var newer = 1; newer + LeastBefore <= months.Count; newer++)
        {
            foreach (var between in new[] { 0, 1 })
            {
                var (now, before) = (months[..newer], months[(newer + between)..]);
                if (before.Count < LeastBefore) continue;
                var apart = Strays([.. now, .. before]);
                var within = Strays(now) + Strays(before);
                var sure = (apart - within) * (now.Count + before.Count - 2) / Math.Max(within, 1e-6 * apart);
                // One large payment in the last month alone says nothing yet of the next.
                if (newer == 1) sure = now[0].Level > before.Average(m => m.Level) && 2 * now[0].Largest > now[0].Cents ? 0 : sure / 2;
                if (!(sure > most) || WasSo(now, before)) continue;
                most = sure;
                best = new(LevelOf(before), LevelOf(now), before[0].To, now[^1].From);
            }
        }

        if (best is null || most < LeastSure) return null;
        var (high, low) = (Int128.Max(best.Before, best.Now), Int128.Min(best.Before, best.Now));
        return (high - low) * 10_000 >= high * LeastShown ? best : null;

        List<(DateOnly From, DateOnly To, int Days, long Cents, long Largest, double Level)> Back(int more)
        {
            var some = new List<(DateOnly, DateOnly, int, long, long, double)>();
            for (var back = 1 + more; back <= 12 + more; back++)
            {
                var (from, to, count, cents, largest) = (end.AddMonths(-back), end.AddMonths(1 - back), 0, 0L, 0L);
                for (var on = from; on < to; on = on.AddDays(1))
                {
                    if (way[on.Month - 1] > 0) continue;
                    var its = spent[on.DayNumber - start.DayNumber];
                    (count, cents, largest) = (count + 1, cents + its, Math.Max(largest, its));
                }

                if (count >= LeastUsual) some.Add((from, to, count, cents, largest, (double)cents / count));
            }

            return some;
        }

        // Whether the same months were nearer the newer level a year before too: then it is the time of year, and goes back.
        bool WasSo(List<(DateOnly From, DateOnly, int, long, long, double Level)> now, List<(DateOnly, DateOnly, int, long, long, double Level)> before)
        {
            var then = earlier.Where(m => now.Any(n => n.From.AddYears(-1) == m.From)).ToList();
            if (then.Count == 0) return false;
            var level = then.Average(m => m.Level);
            return Math.Abs(level - now.Average(m => m.Level)) < Math.Abs(level - before.Average(m => m.Level));
        }

        static double Strays(List<(DateOnly, DateOnly, int, long, long, double Level)> some)
        {
            var mean = some.Average(m => m.Level);
            return some.Sum(m => (m.Level - mean) * (m.Level - mean));
        }

        static Int128 LevelOf(List<(DateOnly, DateOnly, int Days, long Cents, long, double)> some) => Int128.Max(0, some.Aggregate((Int128)0, (sum, m) => sum + m.Cents) * 10_000 / some.Sum(m => m.Days));
    }

    /// <summary>The year with the new level all through it. A dear month has what it had over the level of its time. A cheap one is as the others: it may only have been before something began.</summary>
    private static Season From(Season found, Turn turn, List<(DateOnly First, int Days, long Cents)> last, int[] way)
    {
        var levels = new Int128[12];
        foreach (var (first, days, cents) in last)
        {
            var month = first.Month - 1;
            var then = first >= turn.To ? turn.Now : first.AddMonths(1) <= turn.From ? turn.Before : (turn.Before + turn.Now) / 2;
            levels[month] = way[month] <= 0 ? turn.Now : turn.Now + Int128.Max(0, ((Int128)cents * 10_000 / days) - then);
        }

        var year = levels.Index().Aggregate((Int128)0, (sum, l) => sum + (l.Item * Days[l.Index]));
        if (year <= 0) return found;
        return found with
        {
            HasTurned = true, Months = [.. levels.Select(l => (int)(l * 365 * 10_000 / year))], LastYearCents = -(long)(year * 364 / 365 / 10_000), UsualCents = (long)(turn.Now * 365 / 12 / 10_000),
        };
    }

    /// <summary>What some days come to by what 52 weeks do: each day has its month's part.</summary>
    public static long Of(IReadOnlyList<int> months, long yearCents, Weeks days)
    {
        var parts = 0L;
        for (var on = days.From; on <= days.To;)
        {
            var last = new DateOnly(on.Year, on.Month, DateTime.DaysInMonth(on.Year, on.Month));
            if (last > days.To) last = days.To;
            parts += (long)months[on.Month - 1] * (last.DayNumber - on.DayNumber + 1);
            on = last.AddDays(1);
        }

        return Rates.Portion(yearCents, parts, 364 * 10_000L);
    }

    /// <summary>
    /// When the records of all the accounts that it is paid from had begun. What was paid from one before that isn't here, and would read as months of nothing. One with less than a tenth of the last
    /// year's money makes no such difference.
    /// </summary>
    private static DateOnly Began(Known known)
    {
        var since = known.Flow.Since;
        if (known.Flow.Began is not { } began) return since;
        foreach (var account in Main(known))
        {
            if (began.TryGetValue(account, out var first) && first > since) since = first;
        }

        return since;
    }

    /// <summary>The accounts that a tenth or more of the last year's money was paid from.</summary>
    private static List<Guid> Main(Known known)
    {
        var by = new Dictionary<Guid, Int128>();
        foreach (var one in known.In(new(known.Before.AddYears(-1), known.Before.AddDays(-1)))) by[one.Account] = by.GetValueOrDefault(one.Account) + Math.Abs(one.Cents);
        var all = by.Values.Aggregate((Int128)0, (sum, cents) => sum + cents);
        return [.. by.Where(a => a.Value * 10 >= all).Select(a => a.Key)];
    }

    /// <summary>
    /// What was spent on each day, without what its average leaves out. A payment that comes each fortnight is spread over the days until the next, since a month with three of them isn't dearer than one with two,
    /// and the same month can have three for years.
    /// </summary>
    /// <param name="caution">For what is unusual. Null is nothing.</param>
    private static long[] ByDay(Known known, Weeks all, Caution? caution, IReadOnlySet<Guid>? again)
    {
        // What is unusual goes by the sizes of the last year, whichever year it was in, so it is only asked once.
        var without = caution is { } most ? UsualSizes.Unusual(known, all, most).Select(p => p.Id).ToHashSet() : [];
        var payments = known.In(all);
        var total = payments.Where(p => p.Cents < 0).Aggregate((Int128)0, (sum, p) => sum - p.Cents);
        var count = (all.To.DayNumber - all.From.DayNumber + 1) / 7;
        without.UnionWith(payments.Where(p => p.Cents < 0 && RecentPayments.IsBig(-p.Cents, total, count, known.LeastOnce) && !known.HasLike(p)).Select(p => p.Id));
        if (again is not null) without.ExceptWith(again);
        var days = new long[all.To.DayNumber - all.From.DayNumber + 1];
        var large = new Dictionary<string, List<Payment>>();
        foreach (var one in payments)
        {
            if (without.Contains(one.Id)) continue;
            days[one.On.DayNumber - all.From.DayNumber] -= one.Cents;
            if (-one.Cents < RecentPayments.LeastToSpreadCents) continue;
            var words = RecentPayments.Words(one.Text);
            if (!large.TryGetValue(words, out var its)) large[words] = its = [];
            its.Add(one);
        }

        foreach (var its in large.Values)
        {
            for (var i = 0; i + 1 < its.Count; i++)
            {
                var (from, apart) = (its[i].On.DayNumber - all.From.DayNumber, its[i + 1].On.DayNumber - its[i].On.DayNumber);
                if (apart is < LeastFortnight or > MostFortnight || !RecentPayments.IsClose(its[i], its[i + 1])) continue;
                var (cents, each) = (-its[i].Cents, -its[i].Cents / apart);
                days[from] -= cents - each - (cents % apart);
                for (var day = 1; day < apart; day++) days[from + day] += each;
            }
        }

        return days;
    }

    /// <summary>What a day of each month had of a day of the year. Null when nothing was spent on the whole.</summary>
    private static long[]? Year(long[] spent, DateOnly start, DateOnly from, DateOnly until)
    {
        var (cents, all, days) = (new Int128[12], (Int128)0, until.DayNumber - from.DayNumber);
        for (var on = from; on < until; on = on.AddDays(1))
        {
            var its = spent[on.DayNumber - start.DayNumber];
            cents[on.Month - 1] += its;
            all += its;
        }

        if (all <= 0) return null;
        // The year begins and ends on the same day of a month, so each month is there with all its days.
        return [.. cents.Select((c, m) => (long)(c * days * 10_000 / (all * (m == 1 ? days - 337 : Days[m]))))];
    }

    private static List<(DateOnly First, int Days, long Cents)> FullMonths(long[] spent, DateOnly start)
    {
        var months = new List<(DateOnly, int, long)>();
        var first = start.Day == 1 ? start : new DateOnly(start.Year, start.Month, 1).AddMonths(1);
        for (; first.AddMonths(1).DayNumber - start.DayNumber <= spent.Length; first = first.AddMonths(1))
        {
            var days = DateTime.DaysInMonth(first.Year, first.Month);
            months.Add((first, days, spent.AsSpan(first.DayNumber - start.DayNumber, days).ToArray().Sum()));
        }

        return months;
    }

    private static (int[] Months, int[] Way)? Shown(List<long[]> years, List<(DateOnly First, int Days, long Cents)> full)
    {
        var apart = Enumerable.Range(0, 12).Select(m => years.Max(y => y[m]) - years.Min(y => y[m])).Order().ToArray();
        // Two years are alike by chance more often than three. Both numbers were measured (the design, section 4).
        var most = Math.Max(LeastShown, (years.Count == LeastYears ? 4 : 3) * UsualSizes.Middle(apart));
        var off = Enumerable.Range(0, 12).Select(m =>
        {
            var (low, high) = (years.Min(y => y[m]) - 10_000, years.Max(y => y[m]) - 10_000);
            return low > most ? low : high < -most ? high : 0;
        }).ToArray();
        var stay = Enumerable.Range(0, 12).Where(m => off[m] != 0 && !IsOver(m)).ToList();
        foreach (var month in stay) off[month] = 0;
        if (off.All(o => o == 0)) return null;
        // The others have what those leave of the year.
        var (left, others) = (365 * 10_000L, 0);
        for (var m = 0; m < 12; m++) (left, others) = off[m] == 0 ? (left, others + Days[m]) : (left - (Math.Max(0, 10_000 + off[m]) * Days[m]), others);
        var rest = others == 0 ? 0 : Math.Max(0, left / others);
        var months = off.Select(o => o == 0 ? rest : Math.Max(0, 10_000 + o)).ToArray();
        var all = months.Select((part, m) => part * Days[m]).Sum();
        return all == 0 ? null : ([.. months.Select(part => (int)Rates.Portion(part, 365 * 10_000L, all))], [.. off.Select(Math.Sign)]);

        // Whether spending went up and back down by about as much, or the other way round, each time that it is known what came before and after the month and those beside it that are the same way.
        bool IsOver(int month)
        {
            var way = Math.Sign(off[month]);
            for (var i = 0; i < full.Count; i++)
            {
                if (full[i].First.Month != month + 1) continue;
                var (from, to) = (i, i);
                while (from >= 0 && IsSame(from)) from--;
                while (to < full.Count && IsSame(to)) to++;
                if (from < 0 || to == full.Count) continue;
                var its = full[(from + 1)..to];
                var (before, during, after) = (Daily(full[from].Cents, full[from].Days), Daily(its.Sum(m => m.Cents), its.Sum(m => m.Days)), Daily(full[to].Cents, full[to].Days));
                var (into, back) = (way * (during - before), way * (during - after));
                if (2 * Int128.Min(into, back) < Int128.Max(into, back)) return false;
            }

            return true;

            bool IsSame(int i) => Math.Sign(off[full[i].First.Month - 1]) == way;
        }

        static Int128 Daily(long cents, int days) => (Int128)cents * 10_000 / days;
    }
}
