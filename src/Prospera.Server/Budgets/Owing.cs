namespace Prospera.Server.Budgets;

/// <summary>What one budget's accounts paid for another, less what was refunded, on a day or from it until the next that matters.</summary>
public sealed record Bought(DateOnly Date, Guid For, Guid PaidBy, long Cents);

/// <summary>A transfer between accounts of two budgets.</summary>
/// <param name="Id">Its transaction that went out, or the only one there is.</param>
/// <param name="Date">The day the money left.</param>
public sealed record Crossing(Guid Id, DateOnly Date, Guid From, Guid To, long Cents)
{
    /// <summary>Its transaction that came in, when it has two.</summary>
    public Guid? InId { get; init; }
    /// <summary>The bank's date where it left, and where it arrived; null where no transaction shows it.</summary>
    public DateOnly? OutOn { get; init; }
    public DateOnly? InOn { get; init; }
}

/// <summary>Something that changed what one budget owes another.</summary>
/// <param name="Cents">How much more <paramref name="Debtor"/> owes; negative for less.</param>
/// <param name="Kind">What it was.</param>
public sealed record OwedEntry(DateOnly Date, Guid Debtor, Guid Creditor, long Cents, OwedKind Kind);

public enum OwedKind { Opening, Bought, PaidBack }

/// <summary>
/// What each budget owes each other one, worked out from the day shared spending started. A transfer pays back what is owed that way just before it,
/// and only the rest is a contribution. Within a day purchases come before transfers, so the order things were imported in changes nothing.
/// </summary>
public sealed class Owing
{
    private readonly List<OwedEntry> entries = [];
    private readonly Dictionary<Guid, long> paidBack = [];
    private readonly List<(Crossing Crossing, long Cents)> repayments = [];

    /// <summary>What nobody owes: while shared spending is off.</summary>
    public static readonly Owing Nothing = new([], [], []);

    /// <param name="opening">What was owed on the first day.</param>
    /// <param name="bought">What each budget's accounts paid for another.</param>
    /// <param name="crossings">The transfers between them.</param>
    public Owing(IEnumerable<OwedEntry> opening, IEnumerable<Bought> bought, IEnumerable<Crossing> crossings)
    {
        entries.AddRange(opening);
        var purchases = new Queue<Bought>(bought.OrderBy(b => b.Date));
        var position = entries.GroupBy(e => (e.Debtor, e.Creditor)).ToDictionary(g => g.Key, g => g.Sum(e => e.Cents));
        // Equal ones on one day are alike, unless they go opposite ways: then the id settles it, the same each time.
        foreach (var crossing in crossings.OrderBy(c => c.Date).ThenBy(c => c.Cents).ThenBy(c => c.From).ThenBy(c => c.Id))
        {
            while (purchases.TryPeek(out var next) && next.Date <= crossing.Date) Add(purchases.Dequeue());
            var paid = Math.Clamp(Between(crossing.From, crossing.To), 0, crossing.Cents);
            if (paid == 0) continue;
            paidBack[crossing.Id] = paid;
            if (crossing.InId is { } other) paidBack[other] = paid;
            repayments.Add((crossing, paid));
            Enter(new(crossing.Date, crossing.From, crossing.To, -paid, OwedKind.PaidBack));
        }

        while (purchases.TryDequeue(out var last)) Add(last);

        void Add(Bought b) => Enter(new(b.Date, b.For, b.PaidBy, b.Cents, OwedKind.Bought));
        void Enter(OwedEntry entry)
        {
            entries.Add(entry);
            position[(entry.Debtor, entry.Creditor)] = position.GetValueOrDefault((entry.Debtor, entry.Creditor)) + entry.Cents;
        }

        long Between(Guid from, Guid to) => position.GetValueOrDefault((from, to)) - position.GetValueOrDefault((to, from));
    }

    public IReadOnlyList<OwedEntry> Entries => entries;

    /// <summary>How much of a transfer between two budgets paid back what was owed, by the id of either of its transactions.</summary>
    public long PaidBack(Guid transactionId) => paidBack.GetValueOrDefault(transactionId);

    /// <summary>The transfers that paid something back, and how much.</summary>
    public IReadOnlyList<(Crossing Crossing, long Cents)> Repayments => repayments;

    /// <summary>What one budget owes another at the end of a day; negative when it is the other way round.</summary>
    public long Owes(Guid debtor, Guid creditor, DateOnly on) => entries.Where(e => e.Date <= on).Sum(e =>
        (e.Debtor, e.Creditor) == (debtor, creditor) ? e.Cents : (e.Debtor, e.Creditor) == (creditor, debtor) ? -e.Cents : 0);
}
