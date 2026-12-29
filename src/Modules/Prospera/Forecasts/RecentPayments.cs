using Prospera.Forecasting;

namespace Prospera.Server.Forecasts;

/// <summary>A payment in the records. Money in is positive.</summary>
internal sealed record Payment(Guid Id, Guid Account, DateOnly On, long Cents, string Text);

/// <summary>What some weeks' payments come to when they are taken to go on.</summary>
/// <param name="Cents">For all the weeks together, with the sign of the payments.</param>
/// <param name="Once">The sizes of those that aren't likely to come again, which aren't in it.</param>
/// <param name="Seldom">The sizes of those that are in it for less than they were, since ones like them came further apart than these weeks show.</param>
/// <param name="Counted">What each payment is in it for, with its sign; without the one-offs.</param>
/// <param name="Unsure">Those that would be one-offs if the records went back far enough to tell. They are in it.</param>
/// <param name="IsByYear">Whether large transfers are in it for as often as they came in the last year, though two came in these weeks.</param>
internal sealed record GoingOn(long Cents, IReadOnlyList<long> Once, IReadOnlyList<Payment> Unsure, IReadOnlyDictionary<Guid, long> Counted, IReadOnlyList<long> Seldom, bool IsByYear = false);

/// <summary>
/// Works out what recent weeks say of the weeks to come. An average would repeat a car bought once for ever, and count last month's yearly
/// bonus four times a year. So a payment of <see cref="LeastToSpreadCents"/> or more counts for as often as ones like it came, and a
/// far bigger one that nothing is like doesn't count.
/// </summary>
internal static class RecentPayments
{
    public const long LeastToSpreadCents = 200_00;

    /// <summary>From what size one can be a one-off by itself, until the home chooses otherwise (<see cref="ProsperaSettings.OneOffSize"/>).</summary>
    public const long UsualOnceCents = 1_000_00;

    /// <summary>How long before the weeks the records must begin for a payment to be called a one-off: a quarter, or a quarterly bill would be one.</summary>
    public const int DaysBefore = 91;

    /// <summary>How long the records of a transfer are too short to tell a monthly one from a one-off.</summary>
    private const int DaysNew = 62;

    /// <summary>The smallest payment that any of these could be like.</summary>
    public const long LeastAlikeCents = LeastToSpreadCents * 2 / 3;

    /// <summary>Payments nearer than this are one, paid in parts. Weekly ones may come a day early.</summary>
    private const int DaysApart = 6;

    private const int RestWeeks = 4;

    /// <summary>How long before a payment those are from that say how much one usually is, and how often one comes.</summary>
    public const int WeeksRegular = 52;

    /// <summary>With fewer days nobody can say how far apart they usually are.</summary>
    private const int LeastRegular = 4;

    /// <summary>The most weeks that one just paid is taken to be for, until the next comes or doesn't.</summary>
    private const int MostAhead = 6;

    /// <summary>What large transfers that come a few times a year go by. With shorter records nobody can say how many a year there are.</summary>
    public const int DaysOfYear = 52 * 7;

    private const int LeastDaysOfYear = 39 * 7;

    /// <summary>How far back they are looked for. It is further than a year, or the day after the oldest was a year ago would have twice as many of them.</summary>
    private const int DaysBack = 65 * 7;

    /// <summary>Two in the weeks that are nearer than this may be a new habit of each month, and those before the weeks that are all nearer than <see cref="DaysSpread"/> were one occasion.</summary>
    private const int DaysOfHabit = 35, DaysSpread = 63;

    /// <summary>How many came earlier in the year, besides the two. With more, 13 weeks tell enough by themselves.</summary>
    private const int LeastEarlier = 2, MostEarlier = 6;

    private static readonly HashSet<string> Months = [.. "JAN FEB MAR APR MAY JUN JUL AUG SEP SEPT OCT NOV DEC JANUARY FEBRUARY MARCH APRIL JUNE JULY AUGUST SEPTEMBER OCTOBER NOVEMBER DECEMBER".Split(' ')];

    /// <param name="payments">Those in the weeks that one average is made of. One can have the other sign, as a refund does: it only counts.</param>
    /// <param name="records">What the household has paid or been paid besides transfers and what recurring items stand for, of <see cref="LeastAlikeCents"/> or more.</param>
    /// <param name="moneyOut">Which sign the payments have.</param>
    /// <param name="since">When their records begin.</param>
    /// <param name="leastOnce">From what size one can be a one-off.</param>
    public static GoingOn Of(IReadOnlyCollection<Payment> payments, IReadOnlyCollection<Payment> records, Weeks weeks, bool moneyOut, DateOnly since, long leastOnce = UsualOnceCents)
    {
        var way = payments.Where(p => p.Cents < 0 == moneyOut).ToList();
        var total = way.Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Cents));
        var isLong = since <= weeks.From.AddDays(-DaysBefore);
        var (cents, once, unsure, seldom) = (0L, new List<long>(), new List<Payment>(), new List<long>());
        var counted = new Dictionary<Guid, long>();
        var bySaying = new Sayings(records);
        foreach (var one in payments)
        {
            var size = Math.Abs(one.Cents);
            if (one.Cents < 0 != moneyOut || size < LeastToSpreadCents)
            {
                cents += counted[one.Id] = one.Cents;
                continue;
            }

            var isBig = IsBig(size, total, weeks.Count, leastOnce);
            var dates = Apart([.. bySaying.DatesLike(one), one.On]);
            // Only what would count for less is asked about.
            if (((isBig && dates.Count == 1) || IsSeldom(dates, weeks)) && IsSeveralAtOnce(one, bySaying.Of(one), weeks.To.AddDays(1), false, dates.Count > 1))
            {
                cents += counted[one.Id] = one.Cents;
                continue;
            }

            if (isBig && dates.Count == 1 && !records.Any(r => r.Id != one.Id && IsClose(one, r) && Math.Abs(r.On.DayNumber - one.On.DayNumber) >= DaysApart))
            {
                if (isLong)
                {
                    once.Add(size);
                    continue;
                }

                unsure.Add(one);
            }

            cents += counted[one.Id] = Spread(one.Cents, dates, weeks);
            if (IsSeldom(dates, weeks)) seldom.Add(size);
        }

        return new(cents, once, unsure, counted, seldom);
    }

    /// <summary>
    /// The records by their words, and then by day with the sizes in order. A household has tens of thousands, so the days that ones like a payment came on
    /// are looked up and not found by going through all of them for each.
    /// </summary>
    private sealed class Sayings(IEnumerable<Payment> records)
    {
        private readonly Dictionary<(int Way, string Words), List<(DateOnly On, long[] Sizes)>> days = records.GroupBy(r => (Math.Sign(r.Cents), Words(r.Text)))
            .ToDictionary(g => g.Key, g => g.GroupBy(r => r.On).Select(d => (d.Key, d.Select(r => Math.Abs(r.Cents)).Order().ToArray())).ToList());

        private readonly ILookup<(int Way, string Words), Payment> all = records.ToLookup(r => (Math.Sign(r.Cents), Words(r.Text)));

        /// <summary>Those with its words, whatever more than the least they come to.</summary>
        public IEnumerable<Payment> Of(Payment one) => all[(Math.Sign(one.Cents), Words(one.Text))].Where(r => Math.Abs(r.Cents) >= LeastAlikeCents);

        /// <summary>By the rule of <see cref="HasSameWords"/>.</summary>
        public IEnumerable<DateOnly> DatesLike(Payment one)
        {
            var size = Math.Abs(one.Cents);
            return days.GetValueOrDefault((Math.Sign(one.Cents), Words(one.Text)), []).Where(d => HasAbout(d.Sizes)).Select(d => d.On);

            // The smallest that isn't too small is about as much, or none is.
            bool HasAbout(long[] sizes)
            {
                var (low, high) = (0, sizes.Length);
                while (low < high)
                {
                    var middle = (low + high) / 2;
                    if (3 * (Int128)sizes[middle] >= 2 * (Int128)size) high = middle;
                    else low = middle + 1;
                }

                return low < sizes.Length && IsAbout(size, sizes[low]);
            }
        }
    }

    /// <summary>
    /// What a payment comes to over the weeks, by how often ones like it came. A yearly one that fell in 13 weeks counts for a quarter of
    /// itself. Seven fortnightly ones in 13 weeks count as the six and a half that there are on average.
    /// </summary>
    private static long Spread(long cents, List<DateOnly> dates, Weeks weeks)
    {
        var days = weeks.Count * 7;
        var within = Within(dates, weeks);
        if (within.Count == 0 || dates.Count == 1) return cents;
        var span = dates[^1].DayNumber - dates[0].DayNumber;
        var (own, times) = (within[^1].DayNumber - within[0].DayNumber, within.Count - 1);
        // Over the time between all of them.
        if (IsSeldom(dates, weeks)) return Rates.Portion(cents, (long)days * (dates.Count - 1), (long)span * within.Count);
        if (within.Count < 4) return cents;
        // One that began or ended in these weeks is left as it is.
        return IsRegular(within) && Math.Abs(days * times - own * within.Count) <= own ? Rates.Portion(cents, (long)days * times, (long)own * within.Count) : cents;
    }

    /// <summary>
    /// What moved one way between two accounts, as far as it goes on. Savings that a large sum was once taken from would otherwise lose it again every
    /// quarter. One far bigger than the rest that nothing was like isn't repeated: it is left out on both accounts, so the
    /// household has no less for it, and it is said. One that others were like but seldom counts for as often as they came, at what they come to on average.
    /// Of large ones that come a few times a year two can fall in these weeks by chance, and those count for as often as they came in the year.
    /// </summary>
    /// <param name="moves">All there ever were. A transfer has no words to go by, so those from a third to three times as much are alike.</param>
    /// <param name="since">When both accounts have records from. For the first two months a monthly transfer has come once, so one counts, and that is said.</param>
    /// <param name="leastOnce">From what size one can be a one-off, or one of a few large ones a year.</param>
    public static GoingOn Moved(IReadOnlyCollection<Payment> moves, Weeks weeks, DateOnly since, long leastOnce = UsualOnceCents)
    {
        var within = moves.Where(m => m.On >= weeks.From && m.On <= weeks.To).ToList();
        var total = within.Aggregate((Int128)0, (sum, m) => sum + m.Cents);
        var isNew = since > weeks.To.AddDays(1 - DaysNew);
        var (cents, once, unsure, seldom) = (0L, new List<long>(), new List<Payment>(), new List<long>());
        var counted = new Dictionary<Guid, long>();
        var byYear = ByYear(moves, within, total, weeks, since, leastOnce);
        foreach (var one in within)
        {
            var counts = one.Cents;
            if (byYear.TryGetValue(one.Id, out var its))
            {
                counts = its;
                seldom.Add(one.Cents);
            }
            else if (IsBig(one.Cents, total, weeks.Count, leastOnce) && !IsSeveralAtOnce(one, moves, weeks.To.AddDays(1), true))
            {
                var alike = moves.Where(m => 3 * (Int128)m.Cents >= one.Cents && m.Cents <= 3 * (Int128)one.Cents).ToList();
                var dates = Apart([.. alike.Select(m => m.On)]);
                if (dates.Count == 1)
                {
                    if (!isNew)
                    {
                        once.Add(one.Cents);
                        continue;
                    }

                    unsure.Add(one);
                }

                // Two in these weeks are what goes on now, whatever came long before.
                else if (Within(dates, weeks).Count == 1 && IsSeldom(dates, weeks))
                {
                    // All that came on those days over the time between them, shared among the ones in these weeks.
                    var each = (long)(alike.Aggregate((Int128)0, (sum, m) => sum + m.Cents) / dates.Count);
                    var here = within.Count(m => alike.Contains(m));
                    counts = Rates.Portion(each, (long)weeks.Count * 7 * (dates.Count - 1), (long)(dates[^1].DayNumber - dates[0].DayNumber) * here);
                    seldom.Add(one.Cents);
                }
            }

            cents += counted[one.Id] = counts;
        }

        return new(cents, once, unsure, counted, seldom, byYear.Count > 0);
    }

    /// <summary>
    /// What a payment that no rule counts comes to over the weeks when a person said that it will happen again: as often as ones like it came, by the rules above. One that nothing is like came
    /// once in the time there are records of, but in a year at most: it would be a rare thing that people expect again and that comes less often.
    /// </summary>
    /// <param name="alike">What it can be like: for a transfer all that moved that way, otherwise the records.</param>
    public static long Again(Payment one, IReadOnlyCollection<Payment> alike, Weeks weeks, DateOnly since, bool isTransfer)
    {
        var like = isTransfer ? [.. alike.Where(m => 3 * (Int128)m.Cents >= one.Cents && m.Cents <= 3 * (Int128)one.Cents).Select(m => m.On)] : new Sayings(alike).DatesLike(one).ToList();
        var dates = Apart([.. like, one.On]);
        var days = weeks.Count * 7;
        return dates.Count > 1 ? Spread(one.Cents, dates, weeks) : Rates.Portion(one.Cents, days, Math.Clamp(weeks.To.DayNumber - since.DayNumber + 1, days, DaysOfYear));
    }

    /// <summary>
    /// What each of the large transfers in the weeks counts for when two came in them of a few in the year. The gaps tell them from a habit that just began, whatever the count: two in the
    /// weeks that are further apart than a month, and others in the year before them that weren't all of one occasion.
    /// </summary>
    private static Dictionary<Guid, long> ByYear(IReadOnlyCollection<Payment> moves, List<Payment> within, Int128 total, Weeks weeks, DateOnly since, long leastOnce)
    {
        var counts = new Dictionary<Guid, long>();
        var recorded = weeks.To.DayNumber - since.DayNumber + 1;
        if (recorded < LeastDaysOfYear) return counts;
        var from = weeks.To.AddDays(1 - DaysBack);
        foreach (var big in within.Where(m => IsBig(m.Cents, total, weeks.Count, leastOnce)).OrderByDescending(m => m.Cents).ThenBy(m => m.Id))
        {
            if (counts.ContainsKey(big.Id)) continue;
            // As below, those from a third to three times as much are alike.
            var alike = moves.Where(m => m.On >= from && m.On <= weeks.To && 3 * (Int128)m.Cents >= big.Cents && m.Cents <= 3 * (Int128)big.Cents && !counts.ContainsKey(m.Id)).ToList();
            var dates = Apart([.. alike.Select(m => m.On)]);
            var earlier = dates.Count - 2;
            if (earlier is < LeastEarlier or > MostEarlier || dates[^2] < weeks.From || dates[^3] >= weeks.From) continue;
            if (dates[^1].DayNumber - dates[^2].DayNumber < DaysOfHabit || dates[^3].DayNumber - dates[0].DayNumber < DaysSpread) continue;
            var here = alike.Where(m => m.On >= weeks.From).ToList();
            // Over a year. An oldest one from before that counts for less each day, and so does the time since it, so that nothing jumps when it is a year ago or when it is no longer looked for.
            var (more, fades) = (Math.Max(0, weeks.To.DayNumber - dates[0].DayNumber + 1 - DaysOfYear), DaysBack - DaysOfYear);
            var oldest = alike.Where(m => m.On < dates[0].AddDays(DaysApart)).Sum(m => m.Cents);
            var year = alike.Sum(m => m.Cents) - Rates.Portion(oldest, more, fades);
            var days = Math.Min(recorded, DaysOfYear) + (more * (fades - more) / fades);
            var its = IsBegun(big, dates) ? Rates.Portion(alike.Sum(m => m.Cents) / dates.Count, weeks.Count * 7L * (dates.Count - 1), dates[^1].DayNumber - dates[0].DayNumber)
                : Rates.Portion(year, weeks.Count * 7, days);
            foreach (var one in here) counts[one.Id] = Rates.Portion(its, one.Cents, here.Sum(m => m.Cents));
        }

        return counts;

        // Whether they are a habit that began within the year, which a whole year would thin out: the first is less than nine months ago, and for more than twice as long as they were ever apart nothing came before it.
        bool IsBegun(Payment big, List<DateOnly> dates)
        {
            if (weeks.To.DayNumber - dates[0].DayNumber >= LeastDaysOfYear) return false;
            var before = moves.Where(m => m.On < from && 3 * (Int128)m.Cents >= big.Cents && m.Cents <= 3 * (Int128)big.Cents).Select(m => m.On).Append(since).Max();
            return dates[0].DayNumber - before.DayNumber > 2 * dates.Zip(dates.Skip(1), (a, b) => b.DayNumber - a.DayNumber).Max();
        }
    }

    /// <summary>
    /// Whether it is several of a regular payment in one, as pay for a leave and rent paid ahead or late are: about as many times what one usually is as the time to the last one or the next is
    /// what it usually is. While nothing came after it nobody can say yet, so then one of spending or pay counts if it is a few whole times the usual one, as pay for a leave is. Spending and pay
    /// must have the same words, or a car in the week before a holiday would be a fortnight's groceries.
    /// </summary>
    /// <param name="all">What it can be one of. It may be there too.</param>
    /// <param name="before">The day it is asked on, which is after it.</param>
    /// <param name="isExact">Whether it must be about a whole number of the usual ones: the large shop that comes twice a year is no two shops.</param>
    internal static bool IsSeveralAtOnce(Payment one, IEnumerable<Payment> all, DateOnly before, bool isTransfer, bool isExact = false)
    {
        var (words, from, size) = (isTransfer ? "" : Words(one.Text), one.On.AddDays(-7 * WeeksRegular), Math.Abs(one.Cents));
        List<Payment> others = [.. all.Where(p => p.Id != one.Id && p.On >= from && Math.Sign(p.Cents) == Math.Sign(one.Cents) && (isTransfer || Words(p.Text) == words))];
        int[] days = [.. others.Select(p => p.On.DayNumber).Distinct().Order()];
        if (days.Length < LeastRegular) return false;
        var usual = Signals.UsualSizes.Middle([.. others.Select(p => Math.Abs(p.Cents)).Order()]);
        if (IsAbout(size, usual)) return false;
        var apart = Signals.UsualSizes.Middle([.. days.Zip(days.Skip(1), (a, b) => (long)b - a).Order()]);
        var (day, at) = (one.On.DayNumber, Array.FindIndex(days, d => d > one.On.DayNumber));
        var last = days.LastOrDefault(d => d < day, day);
        var next = at < 0 ? before.DayNumber : days[at];
        var times = (((Int128)size * 2) + usual) / ((Int128)usual * 2);
        var beside = Int128.Abs((times * usual) - size) * 20;
        if (isExact && beside > usual) return false;
        return IsLong(day - last) || IsLong(next - day) || (at < 0 && !isTransfer && beside <= size && times <= MostAhead && (next - day) * (Int128)usual < (Int128)size * apart);

        // Three quarters of the time is enough, as a payment comes a few days early or late.
        bool IsLong(int gap) => 4 * (Int128)gap * usual >= 3 * (Int128)size * apart;
    }

    /// <summary>Whether it is of the size chosen or more, and more than all the rest comes to in four weeks.</summary>
    internal static bool IsBig(long size, Int128 total, int weeks, long leastOnce) => size >= leastOnce && (Int128)size * weeks > (total - size) * RestWeeks;

    private static List<DateOnly> Within(List<DateOnly> dates, Weeks weeks) => [.. dates.Where(d => d >= weeks.From && d <= weeks.To)];

    /// <summary>Whether they come further apart than the weeks are long. Those that are regular in the weeks say by themselves how often it comes now, whatever came long before.</summary>
    private static bool IsSeldom(List<DateOnly> dates, Weeks weeks) => dates.Count > 1 && Within(dates, weeks) is { Count: > 0 } within && !IsRegular(within)
        && dates[^1].DayNumber - dates[0].DayNumber > weeks.Count * 7 * (dates.Count - 1);

    private static bool IsRegular(List<DateOnly> within)
    {
        if (within.Count < 3) return false;
        var (own, times) = (within[^1].DayNumber - within[0].DayNumber, within.Count - 1);
        return within.Zip(within.Skip(1)).All(p => Math.Abs((p.Second.DayNumber - p.First.DayNumber) * times - own) <= 3 * times);
    }

    /// <summary>The days that payments came on, in order, with those paid in parts as one.</summary>
    private static List<DateOnly> Apart(List<DateOnly> days)
    {
        var apart = new List<DateOnly>();
        foreach (var day in days.Distinct().Order())
        {
            if (apart.Count == 0 || day.DayNumber - apart[^1].DayNumber >= DaysApart) apart.Add(day);
        }

        return apart;
    }

    /// <summary>The same words the same way, for from two thirds to one and a half times as much: a bonus isn't like the pay it is worded as.</summary>
    internal static bool HasSameWords(Payment one, Payment other) =>
        Math.Sign(one.Cents) == Math.Sign(other.Cents) && IsAbout(Math.Abs(one.Cents), Math.Abs(other.Cents)) && Words(one.Text) == Words(other.Text);

    /// <summary>About as much the same way on the same account, whatever the words. It only keeps one from being called a one-off.</summary>
    internal static bool IsClose(Payment one, Payment other) =>
        one.Account == other.Account && Math.Sign(one.Cents) == Math.Sign(other.Cents) && 20 * Int128.Abs((Int128)one.Cents - other.Cents) <= Math.Abs(one.Cents);

    /// <summary>A description without what changes each time: months, and dates, card numbers and references, which all have digits.</summary>
    internal static string Words(string text) => string.Join(' ', text.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => !w.Any(char.IsDigit) && !Months.Contains(w.Trim('.', ',', '-', '/', '(', ')'))));

    /// <summary>
    /// What is in an average already for the dates that a recurring item was due on and nothing recognised paid. Its payment may be there under other
    /// words, so it comes off: only when one of about its size came around that date, and never more than that one. An item that is new, or was
    /// stopped for a while, has dates that nothing paid, and what someone else pays in meanwhile isn't it.
    /// </summary>
    /// <param name="due">Its dates in the weeks.</param>
    /// <param name="paid">When it was paid, a little either side of the weeks too.</param>
    /// <param name="cents">What it pays, without a sign.</param>
    /// <param name="match">How early and late a payment may be.</param>
    /// <param name="others">What moved the same way on its account that nothing recurring stands for: when, how much, and what of that the average has. Without signs.</param>
    public static long Unrecognised(IEnumerable<DateOnly> due, IEnumerable<DateOnly> paid, long cents, IEnumerable<(DateOnly On, long Cents, long Counted)> others, Recurring.PaymentMatch match)
    {
        var (left, may) = (paid.Order().ToList(), others.Where(o => IsAbout(cents, o.Cents)).OrderBy(o => o.On).ToList());
        var off = 0L;
        foreach (var date in due.Order())
        {
            if (left.FindIndex(p => IsFor(p, date)) is >= 0 and var at)
            {
                left.RemoveAt(at);
            }
            else if (may.Where(o => IsFor(o.On, date)).OrderBy(o => Math.Abs(o.Cents - cents)).Select(o => ((DateOnly, long, long)?)o).FirstOrDefault() is { } its)
            {
                may.Remove(its);
                off += Math.Min(cents, its.Item3);
            }
        }

        return off;

        bool IsFor(DateOnly on, DateOnly date) => on >= date.AddDays(-match.DaysBefore) && on <= date.AddDays(match.DaysAfter);
    }

    /// <summary>From two thirds to one and a half times as much.</summary>
    private static bool IsAbout(long cents, long other) => 3 * (Int128)other >= 2 * (Int128)cents && 2 * (Int128)other <= 3 * (Int128)cents;

    /// <summary>
    /// What moved between two accounts besides what recurring transfers stand for: what went each way, less what in
    /// that is likely to be theirs under other words. Positive when more went forward.
    /// </summary>
    public static long NetMoved(long forward, long back, long theirsForward, long theirsBack) => Math.Max(0, forward - theirsForward) - Math.Max(0, back - theirsBack);
}
