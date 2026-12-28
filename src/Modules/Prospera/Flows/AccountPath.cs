using Prospera.Contracts.V1;

namespace Prospera.Server.Flows;

/// <summary>A payment from an account to a card in the period, with what somebody (or Prospera, when only one set fitted) said it was for.</summary>
/// <param name="Purchases">The lines of what it was for, on whatever day they were bought; a refund is above zero. Empty when nobody has said.</param>
internal sealed record CardPaid(Guid CardId, Guid FromId, DateOnly On, long Cents, IReadOnlyList<FlowLine> Purchases)
{
    public long KnownCents => -Purchases.Sum(l => l.Cents);
    /// <summary>Whether what it was for is known. It can't have been for more than it was: then something about them changed since.</summary>
    public bool IsMatched => KnownCents > 0 && KnownCents <= Cents;
}

/// <summary>What is known of the payments that reached a card on the way.</summary>
/// <param name="PaidCents">What the accounts followed paid to it.</param>
/// <param name="MatchedCents">How much of that has its purchases said.</param>
/// <param name="Exact">Whether that is every payment, so what is shown leaving the card is what they were for and not what it bought in the period.</param>
/// <param name="For">What the matched payments were for, the most first.</param>
/// <param name="BeforeCents">How much of that was bought before the period.</param>
internal sealed record CardPayments(Guid CardId, long PaidCents, long MatchedCents, bool Exact, IReadOnlyList<Movement> For, long BeforeCents);

/// <summary>
/// The money flow as one account sees it: what came into it, and what left it, followed on through each account it reached. An account on the way
/// is shown whole, with what else came into it, because its money is mixed: only a card's payments with purchases that were said to be theirs lead
/// to something in particular. Nothing is shared out or scaled.
/// </summary>
/// <param name="AccountIds">The account, and every one its money reached.</param>
internal sealed record AccountPath(IReadOnlySet<Guid> AccountIds, IReadOnlyList<Movement> Movements, IReadOnlyList<CardPayments> Cards)
{
    public static AccountPath Of(MoneyFlow flow, Guid account, IReadOnlyList<CardPaid> payments, DateOnly from)
    {
        // One way only, so nothing leads back.
        var leads = flow.Movements.Where(m => m is { OneWayCents: > 0, From.Kind: FlowEndKind.Account, To.Kind: FlowEndKind.Account }).ToLookup(m => m.From.AccountId!.Value, m => m.To.AccountId!.Value);
        var reached = new HashSet<Guid> { account };
        var queue = new Queue<Guid>([account]);
        while (queue.TryDequeue(out var at))
        {
            foreach (var next in leads[at])
            {
                if (reached.Add(next)) queue.Enqueue(next);
            }
        }

        var cards = flow.Accounts.Where(a => a.Account.Kind == AccountKind.CreditCard && a.Account.Id != account && reached.Contains(a.Account.Id)).Select(a => CardOf(a.Account)).ToList();
        var exact = cards.Where(c => c.Exact).ToDictionary(c => c.CardId);
        // What only an exact card's own purchases led to isn't on the way.
        var movements = new List<Movement>();
        foreach (var movement in flow.Movements)
        {
            var (leaves, arrives) = (Here(movement.From), Here(movement.To));
            if (leaves is { } card && exact.ContainsKey(card)) continue;
            if (leaves is not null) movements.Add(movement);
            // Each account that paid this one, and only what it paid.
            // What a purchase gave back came from nowhere else.
            else if (movement.From.Kind == FlowEndKind.Spending && arrives is { } refunded && !exact.ContainsKey(refunded)) movements.Add(movement);
            else if (arrives == account) movements.Add(movement.From.Kind == FlowEndKind.Account ? movement with { From = movement.From with { Kind = FlowEndKind.OtherAccount } } : movement);
        }

        foreach (var on in reached.Where(id => id != account && !exact.ContainsKey(id)))
        {
            var others = flow.Movements.Where(m => Here(m.To) == on && Here(m.From) is null && m.From.Kind != FlowEndKind.Spending).ToList();
            if (others.Count == 0) continue;
            var to = others[0].To;
            movements.Add(new(new(FlowEndKind.OtherMoney, on, to.Name), to, others.Sum(m => m.Cents), others.Sum(m => m.Count), others.Min(m => m.First), others.Max(m => m.Last), null, others.Sum(m => m.OneWayCents)));
        }

        foreach (var card in exact.Values)
        {
            movements.AddRange(card.For);
            if (card.PaidCents == card.MatchedCents) continue;
            var end = Payments(card.CardId)[0].To;
            var over = payments.Where(p => p.CardId == card.CardId && reached.Contains(p.FromId) && p.KnownCents < p.Cents).ToList();
            movements.Add(new(end, new(FlowEndKind.NotMatched, card.CardId, end.Name), card.PaidCents - card.MatchedCents, over.Count, over.Min(p => p.On), over.Max(p => p.On), null, card.PaidCents - card.MatchedCents));
        }

        return new(reached, [.. movements.OrderByDescending(m => m.Cents).ThenBy(m => m.From.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.To.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.To.Kind)], cards);

        Guid? Here(End end) => end is { Kind: FlowEndKind.Account, AccountId: { } id } && reached.Contains(id) ? id : null;

        List<Movement> Payments(Guid card) => [.. flow.Movements.Where(m => Here(m.To) == card && Here(m.From) is not null)];

        CardPayments CardOf(FlowingAccount card)
        {
            var paid = Payments(card.Id);
            var theirs = payments.Where(p => p.CardId == card.Id && reached.Contains(p.FromId)).ToList();
            var matched = theirs.Where(p => p.IsMatched).ToList();
            var lines = matched.SelectMany(p => p.Purchases).ToList();
            // What went back to the account that paid, or on from the card to another account, isn't in what a payment was for.
            var isWhole = matched.Count > 0 && matched.Count == theirs.Count && theirs.Sum(p => p.Cents) == paid.Sum(m => m.Cents) && paid.All(m => m.Cents == m.OneWayCents) && !leads[card.Id].Any();
            return new(card.Id, paid.Sum(m => m.Cents), matched.Sum(p => p.KnownCents), isWhole, ForOf(card, lines), -lines.Where(l => l.Date < from).Sum(l => l.Cents));
        }
    }

    /// <summary>What the lines were for, by group, with refunds off: a group that gave back more than it took is where money came from.</summary>
    private static List<Movement> ForOf(FlowingAccount card, IReadOnlyList<FlowLine> lines)
    {
        var here = new End(FlowEndKind.Account, card.Id, card.Name);
        return [.. lines.GroupBy(l => l.Category is null ? new End(FlowEndKind.NotSorted) : MoneyFlow.OutsideEnd(l.Category)).Select(g =>
            {
                var (cents, category) = (-g.Sum(l => l.Cents), g.Select(l => l.Category?.Id).Distinct().ToList() is [{ } only] ? only : (Guid?)null);
                var (leaves, arrives) = cents < 0 ? (g.Key, here) : (here, g.Key);
                return new Movement(leaves, arrives, Math.Abs(cents), g.Count(), g.Min(l => l.Date), g.Max(l => l.Date), category, Math.Abs(cents));
            }).Where(m => m.Cents > 0).OrderByDescending(m => m.Cents).ThenBy(m => m.To.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
