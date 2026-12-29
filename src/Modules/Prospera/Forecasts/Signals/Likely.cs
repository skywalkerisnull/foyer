using Prospera.Forecasting;

namespace Prospera.Server.Forecasts.Signals;

/// <summary>
/// How far the money at hand is likely to be from what the averages say, about eight times in ten: by how far they would have been off on the household's own past days, over all its flows together.
/// It is only of what goes by averages: not of recurring items, rates or prices.
/// </summary>
/// <param name="Halves">Half the range's width at each of <see cref="Ahead"/>. Null when the records are too short to say.</param>
/// <param name="Short">The first days of the records that are too short, when there are longer ones. Empty when all are, or none that matters is.</param>
internal sealed record Likely(IReadOnlyList<long>? Halves, IReadOnlyList<DateOnly> Short)
{
    /// <summary>How many weeks ahead it was tried. What is between goes in a straight line, and what is before by the root of the time.</summary>
    public static readonly IReadOnlyList<int> Ahead = [4, 13, 26, 52];

    /// <summary>With less than a year and a half of records, too few past days had time to be wrong.</summary>
    public const int LeastWeeks = 78;

    /// <summary>With fewer past days than this for a time ahead, it goes by a shorter time that has them.</summary>
    private const int LeastStands = 8;

    /// <summary>
    /// How much wider half the range is than the averages were usually off (their root mean square), in hundredths. It isn't a setting, as this is what was measured: with it, what really came was
    /// within the range eight times in ten (the design, section 5).
    /// </summary>
    private const int Wider = 145;

    /// <summary>One part in so many of the money that moves is little: a budget or an account with less doesn't decide for the household.</summary>
    private const int Little = 10;

    /// <summary>What is within the range that many days after the last day that is known, either way.</summary>
    public long Half(int days)
    {
        if (Halves is null || days <= 0) return 0;
        // Within the first weeks each day strays by itself, and one large payment is most of it, so there it does grow with the root of the time.
        if (days < 7 * Ahead[0]) return (long)Root((Int128)Math.Min(Halves[0], Most) * Math.Min(Halves[0], Most) * days / (7 * Ahead[0]));
        var (from, cents) = (0, 0L);
        for (var i = 0; ; i++)
        {
            var (to, next) = (7 * Ahead[i], Halves[i]);
            // Past the last it goes on as it did: a year's last month ends some days after the 52 weeks.
            if (days <= to || i == Ahead.Count - 1) return cents + Rates.Portion(next - cents, days - from, to - from);
            (from, cents) = (to, next);
        }
    }

    /// <summary>
    /// Stands on past Mondays, four weeks apart, and holds what the way that is used said of the weeks after each against what came. A wrong average stays wrong, so what it is off grows with the time
    /// and not with its root: each time ahead goes by its own misses.
    /// </summary>
    /// <param name="flows">All that is averaged. What an answer said was a one-off is in none of them.</param>
    /// <param name="planned">Spending that goes by envelopes, which are the same in every month.</param>
    /// <param name="ask">What the way that is used said on a day of a flow, and what was known of its months. The second says whether it is of envelopes.</param>
    /// <returns>Null when there is nothing to go by.</returns>
    public static Likely? Of(IReadOnlyList<Known> flows, IReadOnlyList<Known> planned, Func<Known, bool, (Estimate? Said, Season? Season)> ask)
    {
        // Two accounts that only lately had money moved between them don't make the household's records shorter.
        var all = flows.Select(f => (Flow: f, IsPlanned: false)).Concat(planned.Select(f => (Flow: f, IsPlanned: true))).ToList();
        var own = all.Select(f => f.Flow).Where(f => !f.Flow.IsTransfer).ToList();
        if (own.Count == 0) return null;
        // The shortest records decide, as a person whose own only began lately would make too few misses. Those of a child's new account don't.
        var moved = own.ConvertAll(f => (f.Flow.Since, f.Before, Weekly: f.In(f.Flow.Weeks).Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Cents)) / Math.Max(1, f.Flow.Weeks.Count)));
        var since = First(moved.OrderByDescending(m => m.Since).Select(m => (m.Since, m.Weekly)));
        var end = First(moved.OrderBy(m => m.Before).Select(m => (m.Before, m.Weekly)));
        var latest = end.AddDays(-7 * LeastWeeks);
        if (since > latest)
            return new(null, moved.Any(m => m.Since <= latest) ? [.. moved.Select(m => m.Since).Where(s => s > latest && s <= since).Distinct().Order()] : []);

        // Not further back than Hindsight stands, as no more is read.
        var (first, oldest) = (since.AddDays(7 * Hindsight.WeeksToLearn), end.AddDays(-7 * (Hindsight.WeeksRead - UsualSizes.WeeksOfSizes)));
        if (oldest > first) first = oldest;
        var missed = Ahead.Select(_ => new List<Int128>()).ToArray();
        var last = end.AddDays(-7 * Ahead[0]);
        for (var on = last.AddDays(-(last.DayNumber % (7 * Hindsight.WeeksApart))); on >= first; on = on.AddDays(-7 * Hindsight.WeeksApart))
        {
            var then = all.Where(f => f.Flow.Flow.AtHand != 0 && f.Flow.Flow.Since <= on.AddDays(-7 * Hindsight.WeeksToLearn)).Select(f => (f.Flow, Then: ask(f.Flow.On(on), f.IsPlanned))).ToList();
            foreach (var (at, weeks) in Ahead.Index())
            {
                var ahead = new Weeks(on, on.AddDays((7 * weeks) - 1));
                if (ahead.To < end) missed[at].Add(then.Where(f => ahead.To < f.Flow.Before).Aggregate((Int128)0, (sum, f) => sum + (f.Flow.Flow.AtHand * (f.Flow.In(ahead).Aggregate((Int128)0, (came, p) => came + p.Cents) - Said(f.Then.Said, f.Then.Season, ahead)))));
            }
        }

        var (halves, from) = (new List<long>(), 0);
        for (var at = 0; at < Ahead.Count; at++)
        {
            if (missed[at].Count >= LeastStands) from = at;
            var half = Rates.Portion(Rates.Portion(Usually(missed[from]), Wider, 100), Ahead[at], Ahead[from]);
            // Nobody knows more about a later day than about one before it.
            halves.Add(at == 0 ? half : Math.Max(half, halves[^1]));
        }

        return new(halves, []);

        static long Said(Estimate? said, Season? season, Weeks ahead) =>
            said is null ? 0 : season is null ? said.For(ahead.Count) : Seasons.Of(season.Months, season.YearCents(said.Goes, said.Over.Count), ahead);
    }

    /// <summary>
    /// What went through each account in its own last weeks: in the weeks that the averages are of an old one has less the older it is. One that the others seem to have taken over from counts too: that is a guess,
    /// and when it is wrong its spending is missing.
    /// </summary>
    /// <param name="some">The payments of each budget, those further back too, with the weeks its averages are of.</param>
    /// <param name="isOpen">Whether an account is open. What went through one that is closed is in the payments still, but its owner has said that it isn't used any more, so there is nothing to ask of it.</param>
    /// <param name="ends">The last day there are records for, of the accounts whose records are old.</param>
    /// <param name="through">The last day that an old account's balance is known for.</param>
    /// <returns>Those with anything, the oldest first.</returns>
    public static IReadOnlyList<AccountShare> Shares(IEnumerable<(Weeks Weeks, IEnumerable<Payment> Payments)> some, Func<Guid, bool> isOpen, IReadOnlyDictionary<Guid, DateOnly> ends, Func<Guid, DateOnly> through, DateOnly start) =>
        [.. some.SelectMany(b => b.Payments.Select(p => (b.Weeks, Payment: p))).Where(p => isOpen(p.Payment.Account)).GroupBy(p => p.Payment.Account).Select(a =>
        {
            var (isOld, to) = (ends.TryGetValue(a.Key, out var end), a.Max(p => p.Weeks.To));
            if (isOld && end < to) to = end;
            var on = isOld ? through(a.Key) : start.AddDays(-1);
            return new AccountShare(a.Key, on, a.Where(p => p.Payment.On <= to && p.Payment.On > to.AddDays(-MissingDays.Most)).Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Payment.Cents)),
                isOld && a.Any(p => MissingDays.Full(p.Weeks, end) < MissingDays.LeastWeeks), start.DayNumber - 1 - on.DayNumber > MissingDays.Most);
        }).Where(a => a.Cents > 0).OrderBy(a => a.On).ThenBy(a => a.Account)];

    /// <summary>The last day that the records of the household's money go to: of several accounts the oldest file decides, unless little goes through it.</summary>
    /// <returns>With the accounts up to there that have too few full weeks to fill in the rest by, those that most went through first, when more than a little did. Null when no account is in use.</returns>
    public static (DateOnly On, IReadOnlyList<Guid> Thin)? Through(IReadOnlyList<AccountShare> shares)
    {
        var accounts = shares.Where(a => !a.IsUnused).ToList();
        if (accounts.Count == 0) return null;
        var on = First(accounts.Select(a => (a.On, a.Cents)));
        // A balance can be known up to yesterday though the payments end long before, and then a fresh account has the same day.
        var thin = accounts.Where(a => a.On <= on && a.IsThin).ToList();
        return (on, IsMore(thin, accounts) ? MostFirst(thin) : []);
    }

    /// <summary>
    /// The accounts that the range takes to be out of use, those that most went through first, when more than a little did. Nobody but the household knows whether they are, and it holds only if so. After a
    /// year without a payment there is no doubt left.
    /// </summary>
    /// <param name="replaced">Those that the others seem to have taken over from.</param>
    /// <param name="latest">The day of an account's latest payment; null when it has none.</param>
    public static IReadOnlyList<Guid> OutOfUse(IReadOnlyList<AccountShare> shares, IReadOnlySet<Guid> replaced, Func<Guid, DateOnly?> latest, DateOnly start)
    {
        var known = shares.Where(a => !IsOut(a) || latest(a.Account) >= start.AddYears(-1)).ToList();
        var its = known.Where(IsOut).ToList();
        return IsMore(its, known) ? MostFirst(its) : [];

        bool IsOut(AccountShare a) => a.IsUnused || replaced.Contains(a.Account);
    }

    /// <summary>Whether more than a little of what went through all went through some.</summary>
    private static bool IsMore(IEnumerable<AccountShare> some, IEnumerable<AccountShare> all) => Sum(some) * Little > Sum(all);

    private static Int128 Sum(IEnumerable<AccountShare> some) => some.Aggregate((Int128)0, (sum, a) => sum + a.Cents);

    /// <summary>The accounts, those that most went through first.</summary>
    public static IReadOnlyList<Guid> MostFirst(IEnumerable<AccountShare> some) => [.. some.OrderByDescending(a => a.Cents).ThenBy(a => a.Account).Select(a => a.Account)];

    /// <summary>The first of some days, in the order they are in, that more than a little of the money has been counted by.</summary>
    /// <param name="some">What moves by each: at least one.</param>
    public static DateOnly First(IEnumerable<(DateOnly On, Int128 Cents)> some)
    {
        var all = some.ToList();
        var (sum, whole) = ((Int128)0, all.Aggregate((Int128)0, (total, one) => total + one.Cents));
        foreach (var (on, cents) in all)
        {
            sum += cents;
            if (whole == 0 || sum * Little > whole) return on;
        }

        return all[^1].On;
    }

    /// <summary>The root mean square, in whole cents.</summary>
    private static long Usually(List<Int128> missed)
    {
        var mean = missed.Aggregate((Int128)0, (sum, m) => sum + (Int128.Min(Int128.Abs(m), Most) * Int128.Min(Int128.Abs(m), Most))) / missed.Count;
        return (long)Root(mean);
    }

    /// <summary>Far more than any account here can hold, and its squares still fit.</summary>
    private const long Most = 1_000_000_000_000_000_000;

    /// <summary>The square root, down to a whole one.</summary>
    /// <param name="square">No more than the square of <see cref="Most"/>.</param>
    private static Int128 Root(Int128 square)
    {
        Int128 root = Most;
        // Newton's way comes down to it from above.
        while (root * root > square) root = (root + (square / root)) / 2;
        return root;
    }
}

/// <summary>What went through an account in its own last 13 weeks, either way.</summary>
/// <param name="On">The last day that its balance is known for.</param>
/// <param name="IsThin">Whether it has too few full weeks in the averages to fill in the rest by.</param>
/// <param name="IsUnused">Whether it had nothing for so long that it is taken to be used no more.</param>
internal sealed record AccountShare(Guid Account, DateOnly On, Int128 Cents, bool IsThin, bool IsUnused);
