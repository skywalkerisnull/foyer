namespace Prospera.Server.Forecasts.Signals;

/// <summary>What one average is made of: one budget's spending in a category, its money in by category, or what moved one way between two accounts. What recurring items stand for isn't in it.</summary>
/// <param name="Name">What tells it from the others. It is only handed back.</param>
/// <param name="MoneyOut">Which sign its payments have. One can have the other, as a refund does. Transfers are positive, so for them this is false.</param>
/// <param name="Payments">All there are, not only recent ones, in any order. A part of a split payment has the payment's id, and is there once for all that the flow has of it.</param>
/// <param name="Weeks">Those that its average is of now. How it would have done before is judged with as many.</param>
/// <param name="Since">When its records begin, whether or not it had a payment then.</param>
/// <param name="IsTransfer">Whether it is between two accounts, and so has no words to go by and only its own payments to be like.</param>
/// <param name="Group">What it was split from: a budget's money one way. The ordinary rule goes by all of that together, so with nothing found it says what it would without a split. Null is alone.</param>
/// <param name="Began">When each account's own records begin, for telling a month of nothing from one that isn't here. Null when all began with the flow's.</param>
/// <param name="Ended">The last day of the records of the accounts that are missing some since. Null when none is.</param>
/// <param name="AtHand">What its payments do to the money at hand, which is in the everyday, offset and savings accounts less what cards owe: 1 when they are added to it with their sign, -1 when a transfer takes them from it, 0 when a transfer stays within it or never touches it.</param>
internal sealed record PaymentFlow(string Name, bool MoneyOut, IReadOnlyList<Payment> Payments, Weeks Weeks, DateOnly Since, bool IsTransfer = false, string? Group = null,
    IReadOnlyDictionary<Guid, DateOnly>? Began = null, IReadOnlyDictionary<Guid, DateOnly>? Ended = null, int AtHand = 1);

/// <summary>The rule for ordinary weeks that the steps build on. Everything it is given is from before the day it is asked on.</summary>
/// <param name="payments">Those in the weeks that are to count, of all flows of its group.</param>
/// <param name="alike">All that any of them could be like. For a transfer, all its flow's payments that are to count.</param>
internal delegate GoingOn OrdinaryRule(PaymentFlow flow, IReadOnlyCollection<Payment> payments, IReadOnlyCollection<Payment> alike, Weeks weeks);

/// <summary>
/// The household's payments put in order once, since each is looked up for every day that is stood on. Nothing here gives out a payment
/// without being told the day before which it must be.
/// </summary>
internal sealed class Records
{
    private readonly Dictionary<(int Way, string Words), Payment[]> bySaying;
    private readonly Dictionary<(int Way, Guid Account), Payment[]> byAccount;

    /// <param name="all">What a payment that isn't a transfer can be like.</param>
    /// <param name="leastOnce">From what size one can be a one-off, as the rule that asks has it.</param>
    public Records(IEnumerable<Payment> all, long leastOnce = RecentPayments.UsualOnceCents)
    {
        LeastOnce = leastOnce;
        var words = new Dictionary<string, string>();
        var known = all.Where(p => p.Cents != 0).Select(p =>
        {
            if (!words.TryGetValue(p.Text, out var its)) words[p.Text] = its = RecentPayments.Words(p.Text);
            // The words of words are the same words, and shorter to go through again.
            return p with { Text = its };
        }).ToList();
        bySaying = known.GroupBy(p => (Math.Sign(p.Cents), p.Text)).ToDictionary(g => g.Key, BySize);
        byAccount = known.GroupBy(p => (Math.Sign(p.Cents), p.Account)).ToDictionary(g => g.Key, BySize);

        static Payment[] BySize(IEnumerable<Payment> some) => [.. some.OrderBy(p => Math.Abs(p.Cents)).ThenBy(p => p.On).ThenBy(p => p.Id)];
    }

    public long LeastOnce { get; }

    /// <summary>All that any of these could be like by <see cref="RecentPayments.HasSameWords"/> or <see cref="RecentPayments.IsClose"/>, and some more.</summary>
    /// <param name="some">Those in <paramref name="weeks"/> weeks, on which the rule's limit for a far bigger one depends.</param>
    public IReadOnlyCollection<Payment> Near(IReadOnlyCollection<Payment> some, int weeks, DateOnly before)
    {
        var large = some.Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastToSpreadCents).ToList();
        var near = new Dictionary<Guid, Payment>();
        foreach (var said in large.GroupBy(p => (Math.Sign(p.Cents), RecentPayments.Words(p.Text)))) Take(bySaying.GetValueOrDefault(said.Key), said, 2, 3);
        // One that would count for less may be several smaller ones at once: RecentPayments.IsSeveralAtOnce.
        foreach (var said in large.GroupBy(p => (Math.Sign(p.Cents), RecentPayments.Words(p.Text))))
        {
            var from = said.Min(p => p.On).AddDays(-7 * RecentPayments.WeeksRegular);
            foreach (var one in bySaying.GetValueOrDefault(said.Key, []))
            {
                if (one.On >= from && one.On < before) near.TryAdd(one.Id, one);
            }
        }

        // Only one far bigger than the rest is held against others on its account: RecentPayments.IsBig, over those the same way. Refunds aren't among the rest.
        var total = some.GroupBy(p => Math.Sign(p.Cents)).ToDictionary(g => g.Key, g => g.Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Cents)));
        foreach (var on in large.Where(p => RecentPayments.IsBig(Math.Abs(p.Cents), total[Math.Sign(p.Cents)], weeks, LeastOnce)).GroupBy(p => (Math.Sign(p.Cents), p.Account))) Take(byAccount.GetValueOrDefault(on.Key), on, 19, 20);
        return near.Values;

        void Take(Payment[]? from, IEnumerable<Payment> like, int part, int whole)
        {
            if (from is null) return;
            var sizes = like.Select(p => Math.Abs(p.Cents)).ToList();
            var (least, most) = (sizes.Min(), sizes.Max());
            for (var i = First(from, least, part, whole); i < from.Length && (Int128)Math.Abs(from[i].Cents) * part <= (Int128)most * whole; i++)
            {
                if (from[i].On < before) near.TryAdd(from[i].Id, from[i]);
            }
        }
    }

    /// <summary>Whether one like it came on another day, by the words or by the account.</summary>
    public bool HasLike(Payment one, DateOnly before)
    {
        return Any(bySaying.GetValueOrDefault((Math.Sign(one.Cents), RecentPayments.Words(one.Text))), 2, 3) || Any(byAccount.GetValueOrDefault((Math.Sign(one.Cents), one.Account)), 19, 20);

        bool Any(Payment[]? from, int part, int whole)
        {
            if (from is null) return false;
            var size = Math.Abs(one.Cents);
            for (var i = First(from, size, part, whole); i < from.Length && (Int128)Math.Abs(from[i].Cents) * part <= (Int128)size * whole; i++)
            {
                if (from[i].On < before && Math.Abs(from[i].On.DayNumber - one.On.DayNumber) >= UsualSizes.DaysApart) return true;
            }

            return false;
        }
    }

    /// <summary>The first that isn't smaller than a part of it.</summary>
    private static int First(Payment[] from, long size, int part, int whole)
    {
        var (low, high) = (0, from.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if ((Int128)Math.Abs(from[middle].Cents) * whole >= (Int128)size * part) high = middle;
            else low = middle + 1;
        }

        return low;
    }
}

/// <summary>What the flows of a group come to together, with the parts of a split payment as one, and what the ordinary rule said of it.</summary>
internal sealed class Whole
{
    private readonly Payment[] all;
    private readonly Dictionary<(DateOnly Before, Weeks Weeks), GoingOn> said = [];

    public Whole(IEnumerable<PaymentFlow> flows)
    {
        all = [.. flows.SelectMany(f => f.Payments).GroupBy(p => p.Id).Select(g => g.Count() == 1 ? g.First() : g.First() with { Cents = g.Sum(p => p.Cents) }).Where(p => p.Cents != 0).OrderBy(p => p.On).ThenBy(p => p.Id)];
        Cents = all.ToDictionary(p => p.Id, p => p.Cents);
    }

    public IReadOnlyDictionary<Guid, long> Cents { get; }

    public ArraySegment<Payment> In(Weeks weeks, DateOnly before)
    {
        var from = Known.Position(all, weeks.From);
        var to = weeks.To < before ? weeks.To.AddDays(1) : before;
        return new(all, from, Math.Max(0, Known.Position(all, to) - from));
    }

    public GoingOn Remember(DateOnly before, Weeks weeks, Func<GoingOn> rule) => said.TryGetValue((before, weeks), out var known) ? known : said[(before, weeks)] = rule();
}

/// <summary>What was known of a flow on a day. It is all that an estimator is given, and it has no way to anything on that day or after.</summary>
internal sealed class Known
{
    private readonly Payment[] all;
    private readonly int count;
    private readonly Records records;
    private readonly DateOnly alikeBefore;
    private readonly Whole whole;
    private readonly bool isNow;

    private Known(PaymentFlow flow, Payment[] all, Whole whole, Records records, DateOnly before, bool isNow)
    {
        (Flow, this.all, this.whole, this.records, Before, this.isNow, alikeBefore) = (flow, all, whole, records, before, isNow, isNow ? DateOnly.MaxValue : before);
        count = Position(all, before);
    }

    /// <summary>What it is, without its payments.</summary>
    public PaymentFlow Flow { get; }

    /// <summary>The Monday it is asked on. Nothing it counts is on that day or later.</summary>
    public DateOnly Before { get; }

    /// <summary>For now. What came after the last full week isn't counted, but one that counts can be like it.</summary>
    public static Known Now(PaymentFlow flow, Records records) => Now(flow, new([flow]), records);

    public static Known Now(PaymentFlow flow, Whole whole, Records records) =>
        new(flow with { Payments = [] }, [.. flow.Payments.Where(p => p.Cents != 0).OrderBy(p => p.On).ThenBy(p => p.Id)], whole, records, flow.Weeks.To.AddDays(1), true);

    /// <summary>For an earlier day.</summary>
    public Known On(DateOnly day) => day <= Before ? new(Flow, all, whole, records, day, false) : throw new ArgumentOutOfRangeException(nameof(day));

    /// <summary>The weeks that its average is of on the day: for now those it was given, and as many for an earlier day.</summary>
    public Weeks? Usual => isNow ? Flow.Weeks : Last(Flow.Weeks.Count);

    /// <summary>The last weeks before the day, as many as there are records for at most. Null when there isn't a full one.</summary>
    public Weeks? Last(int most)
    {
        // The Monday that the records begin on, or the first after.
        var began = Flow.Since.AddDays((8 - (int)Flow.Since.DayOfWeek) % 7);
        var from = Before.AddDays(-7 * most);
        if (from < began) from = began;
        return from < Before ? new(from, Before.AddDays(-1)) : null;
    }

    /// <summary>Its payments in some weeks, oldest first.</summary>
    public ArraySegment<Payment> In(Weeks weeks)
    {
        var from = Math.Min(Position(all, weeks.From), count);
        return new(all, from, Math.Max(from, Math.Min(Position(all, weeks.To.AddDays(1)), count)) - from);
    }

    /// <summary>All its payments that were known. For now those since the last full week too, which say that one in the weeks wasn't the only one.</summary>
    public ArraySegment<Payment> Ever => new(all, 0, isNow ? all.Length : count);

    /// <summary>Its group's payments in some weeks, whole.</summary>
    public ArraySegment<Payment> Group(Weeks weeks) => whole.In(weeks, Before);

    /// <summary>What all of a payment came to that this flow may have a part of.</summary>
    public long WholeOf(Payment part) => whole.Cents.GetValueOrDefault(part.Id);

    /// <summary>What the ordinary rule says of all payments of its group in some weeks. Every flow of the group asks the same, and so do most steps.</summary>
    public GoingOn Ordinarily(Weeks weeks, Func<GoingOn> rule) => whole.Remember(alikeBefore, weeks, rule);

    public bool HasLike(Payment one) => Flow.IsTransfer
        ? Ever.Any(m => Math.Sign(m.Cents) == Math.Sign(one.Cents) && 3 * Int128.Abs(m.Cents) >= Math.Abs(one.Cents) && Math.Abs(m.Cents) <= 3 * Int128.Abs(one.Cents) && Math.Abs(m.On.DayNumber - one.On.DayNumber) >= UsualSizes.DaysApart)
        : records.HasLike(one, alikeBefore);

    /// <summary>From what size a payment can be a one-off by the ordinary rule.</summary>
    public long LeastOnce => records.LeastOnce;

    /// <summary>All that some of its payments could be like.</summary>
    public IReadOnlyCollection<Payment> Near(IReadOnlyCollection<Payment> some, Weeks weeks) => records.Near(some, weeks.Count, alikeBefore);

    /// <summary>Where the first is that isn't before a day.</summary>
    internal static int Position(Payment[] all, DateOnly day)
    {
        var (low, high) = (0, all.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (all[middle].On >= day) high = middle;
            else low = middle + 1;
        }

        return low;
    }
}
