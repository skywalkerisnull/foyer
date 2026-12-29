namespace Prospera.Server.Forecasts.Signals;

/// <summary>What one average is made of: one budget's spending in a category, its money in by category, or what moved one way between two accounts. What recurring items stand for isn't in it.</summary>
/// <param name="Name">What tells it from the others. It is only handed back.</param>
/// <param name="MoneyOut">Which sign its payments have. One can have the other, as a refund does. Transfers are positive, so for them this is false.</param>
/// <param name="Payments">All there are, not only recent ones, in any order.</param>
/// <param name="Weeks">Those that its average is of now. How it would have done before is judged with as many.</param>
/// <param name="Since">When its records begin, whether or not it had a payment then.</param>
/// <param name="IsTransfer">Whether it is between two accounts, and so has no words to go by and only its own payments to be like.</param>
/// <param name="Latest">The last day that both accounts of a transfer have records for. Null is when the household's say it.</param>
internal sealed record PaymentFlow(string Name, bool MoneyOut, IReadOnlyList<Payment> Payments, Weeks Weeks, DateOnly Since, bool IsTransfer = false, DateOnly? Latest = null);

/// <summary>The rule for ordinary weeks that the steps build on. Everything it is given is from before the day it is asked on.</summary>
/// <param name="payments">Those in the weeks that are to count.</param>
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

    private readonly IReadOnlyDictionary<Guid, DateOnly> latest;

    /// <param name="all">What a payment that isn't a transfer can be like.</param>
    /// <param name="latest">The last day each account has anything on.</param>
    public Records(IEnumerable<Payment> all, IReadOnlyDictionary<Guid, DateOnly> latest)
    {
        this.latest = latest;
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

    /// <summary>All that any of these could be like by <see cref="RecentPayments.HasSameWords"/> or <see cref="RecentPayments.IsClose"/>, and some more.</summary>
    public IReadOnlyCollection<Payment> Near(IReadOnlyCollection<Payment> some, DateOnly before)
    {
        var large = some.Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastToSpreadCents).ToList();
        var near = new Dictionary<Guid, Payment>();
        foreach (var said in large.GroupBy(p => (Math.Sign(p.Cents), RecentPayments.Words(p.Text)))) Take(bySaying.GetValueOrDefault(said.Key), said, 2, 3);
        // Only one far bigger than the rest is held against others on its account, and none is that isn't a fifth of them all.
        var total = some.Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Cents));
        foreach (var on in large.Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastOnceCents && (Int128)Math.Abs(p.Cents) * 5 >= total).GroupBy(p => (Math.Sign(p.Cents), p.Account))) Take(byAccount.GetValueOrDefault(on.Key), on, 19, 20);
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

    /// <summary>Whether an account has records up to a day, or to a few days before it. One whose file wasn't imported lately hasn't stopped being paid from.</summary>
    public bool GoTo(DateOnly day, Guid account) => !latest.TryGetValue(account, out var last) || last.AddDays(7) > day;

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

/// <summary>What was known of a flow on a day. It is all that an estimator is given, and it has no way to anything on that day or after.</summary>
internal sealed class Known
{
    private readonly Payment[] all;
    private readonly int count;
    private readonly Records records;
    private readonly DateOnly alikeBefore;
    private readonly Dictionary<Weeks, GoingOn> remembered = [];

    private Known(PaymentFlow flow, Payment[] all, Records records, DateOnly before, DateOnly alikeBefore)
    {
        (Flow, this.all, this.records, Before, this.alikeBefore) = (flow, all, records, before, alikeBefore);
        count = Position(before);
    }

    /// <summary>What it is, without its payments.</summary>
    public PaymentFlow Flow { get; }

    /// <summary>The Monday it is asked on. Nothing it counts is on that day or later.</summary>
    public DateOnly Before { get; }

    /// <summary>For now. What came after the last full week isn't counted, but one that counts can be like it.</summary>
    public static Known Now(PaymentFlow flow, Records records) =>
        new(flow with { Payments = [] }, [.. flow.Payments.Where(p => p.Cents != 0).OrderBy(p => p.On).ThenBy(p => p.Id)], records, flow.Weeks.To.AddDays(1), DateOnly.MaxValue);

    /// <summary>For an earlier day.</summary>
    public Known On(DateOnly day) => day <= Before ? new(Flow, all, records, day, day) : throw new ArgumentOutOfRangeException(nameof(day));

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
        var from = Math.Min(Position(weeks.From), count);
        return new(all, from, Math.Max(from, Math.Min(Position(weeks.To.AddDays(1)), count)) - from);
    }

    /// <summary>All its payments that were known.</summary>
    public ArraySegment<Payment> Ever => new(all, 0, count);

    /// <summary>What the ordinary rule says of all payments of some weeks. Most steps leave out nothing most of the time, and then ask the same.</summary>
    public GoingOn Ordinarily(Weeks weeks, Func<GoingOn> rule) => remembered.TryGetValue(weeks, out var said) ? said : remembered[weeks] = rule();

    public bool HasLike(Payment one) => Flow.IsTransfer
        ? Ever.Any(m => Math.Sign(m.Cents) == Math.Sign(one.Cents) && 3 * Int128.Abs(m.Cents) >= Math.Abs(one.Cents) && Math.Abs(m.Cents) <= 3 * Int128.Abs(one.Cents) && Math.Abs(m.On.DayNumber - one.On.DayNumber) >= UsualSizes.DaysApart)
        : records.HasLike(one, alikeBefore);

    /// <summary>All that some of its payments could be like.</summary>
    public IReadOnlyCollection<Payment> Near(IReadOnlyCollection<Payment> some) => records.Near(some, alikeBefore);

    /// <summary>Whether the accounts that some of its payments are on have records up to a day.</summary>
    public bool GoTo(DateOnly day, ReadOnlySpan<Payment> some)
    {
        if (Flow.IsTransfer) return Flow.Latest is not { } both || both.AddDays(7) > day;
        var seen = Guid.Empty;
        foreach (var one in some)
        {
            if (one.Account != seen && !records.GoTo(day, seen = one.Account)) return false;
        }

        return true;
    }

    private int Position(DateOnly day)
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
