using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Transactions;

namespace Prospera.Server.Flows;

/// <summary>An account as money flows through it.</summary>
/// <param name="Valued">Whether its balance comes from recorded values or from what it holds, so it has no transactions to balance.</param>
/// <param name="BeforeCents">What it held before the period: what it was opened with, and every transaction since.</param>
internal sealed record FlowingAccount(Guid Id, string Name, AccountKind Kind, bool Valued, DateOnly OpenedOn, DateOnly? ClosedOn, long BeforeCents);

/// <summary>A transaction in the period, or a part of a split one.</summary>
/// <param name="Category">What it was earned from or spent on; null when nobody has said.</param>
/// <param name="Pair">Where the other side of a linked transfer is, and its day.</param>
/// <param name="MarkedAccountId">The account at the other end of a transfer that has no other side.</param>
/// <param name="Charged">Whether it is interest a loan charged, or a correction of it.</param>
internal sealed record FlowLine(
    Guid AccountId, DateOnly Date, long Cents, CategoryEntity? Category = null, (Guid AccountId, DateOnly Date)? Pair = null, Guid? MarkedAccountId = null, bool Charged = false);

/// <summary>One end of a movement, for grouping: the same kind, account and name are the same end.</summary>
internal sealed record End(FlowEndKind Kind, Guid? AccountId = null, string Name = "");

/// <summary>Everything that went from one end to another.</summary>
/// <param name="OneWayCents">What is left of it when what came back is taken off.</param>
internal sealed record Movement(End From, End To, long Cents, int Count, DateOnly First, DateOnly Last, Guid? CategoryId, long OneWayCents);

/// <summary>One account's period. <c>Started + In = Out + Charged + Ended</c>, whatever happened.</summary>
internal sealed record AccountFlow(FlowingAccount Account, long StartedCents, long InCents, long OutCents, long ChargedCents, long EndedCents, int Step);

/// <summary>Money that went round these accounts and back to the first.</summary>
internal sealed record Loop(IReadOnlyList<Guid> AccountIds, long Cents);

/// <summary>
/// What moved through the household's accounts in a period. It says only what the records show: each account's balance, what went
/// between two accounts, and what came in and left. It never says which dollar paid for what, because money in an account is mixed.
/// </summary>
internal sealed record MoneyFlow(IReadOnlyList<AccountFlow> Accounts, IReadOnlyList<Movement> Movements, IReadOnlyList<Loop> Loops)
{
    /// <param name="accounts">Every account that a line is in or leads to.</param>
    /// <param name="lines">Every line dated within the period.</param>
    public static MoneyFlow Of(IReadOnlyCollection<FlowingAccount> accounts, IReadOnlyCollection<FlowLine> lines, DateOnly from, DateOnly to)
    {
        var byId = accounts.ToDictionary(a => a.Id);
        // What went straight through an account in the period stayed nowhere. Where only one side is in it, the money was there when it began or ended, so that is on its way.
        lines = [.. lines.Where(l => !(l.Pair is { } same && StraightThrough.Is(l.AccountId, same.AccountId) && same.Date >= from && same.Date <= to))];
        var moved = new Dictionary<(End From, End To), List<FlowLine>>();
        foreach (var line in lines)
        {
            // A transfer with both its sides in the period is one movement, told from the side it left.
            if (line.Cents == 0 || line.Charged || (line.Cents > 0 && line.Pair is { } pair && pair.Date >= from && pair.Date <= to)) continue;
            var (here, there) = (new End(FlowEndKind.Account, line.AccountId, byId[line.AccountId].Name), OtherEnd(line));
            var key = line.Cents < 0 ? (here, there) : (there, here);
            if (!moved.TryGetValue(key, out var those)) moved[key] = those = [];
            those.Add(line);
        }

        var oneWay = moved.ToDictionary(m => m.Key, m => m.Value.Sum(l => Math.Abs(l.Cents)));
        var loops = TakeOffLoops(oneWay);
        var movements = moved.Select(m => new Movement(
                m.Key.From, m.Key.To, m.Value.Sum(l => Math.Abs(l.Cents)), m.Value.Count, m.Value.Min(l => l.Date), m.Value.Max(l => l.Date),
                m.Value.Select(l => l.Category?.Id).Distinct().ToList() is [{ } only] ? only : null, oneWay[m.Key]))
            .OrderByDescending(m => m.Cents).ThenBy(m => m.From.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.To.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.From.Kind).ThenBy(m => m.To.Kind).ToList();

        var steps = Steps(movements);
        var flows = lines.GroupBy(l => l.AccountId).Select(g =>
        {
            var account = byId[g.Key];
            var charged = -g.Where(l => l.Charged).Sum(l => l.Cents);
            var end = new End(FlowEndKind.Account, account.Id, account.Name);
            return new AccountFlow(account, account.BeforeCents, movements.Where(m => m.To == end).Sum(m => m.Cents), movements.Where(m => m.From == end).Sum(m => m.Cents), charged,
                account.BeforeCents + g.Sum(l => l.Cents), steps.GetValueOrDefault(account.Id, 1));
        });
        return new(
            [.. flows.OrderBy(f => f.Step).ThenByDescending(f => f.InCents).ThenBy(f => f.Account.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Account.Id)],
            movements, [.. loops.OrderByDescending(l => l.Cents)]);

        End OtherEnd(FlowLine line)
        {
            if (line.Pair is { } pair)
            {
                var kind = pair.Date >= from && pair.Date <= to ? FlowEndKind.Account : FlowEndKind.OnItsWay;
                return new(kind, pair.AccountId, byId[pair.AccountId].Name);
            }

            if (line.MarkedAccountId is { } marked) return new(byId[marked].Valued ? FlowEndKind.ValuedAccount : FlowEndKind.MissingSide, marked, byId[marked].Name);
            return line.Category switch
            {
                null => new(FlowEndKind.NotSorted),
                var category => OutsideEnd(category),
            };
        }
    }

    /// <summary>Where money of a category comes from or goes to, outside the household.</summary>
    internal static End OutsideEnd(CategoryEntity category) => category.Kind == CategoryKind.Income ? new(FlowEndKind.Income, Name: category.Name) : new(FlowEndKind.Spending, Name: category.Group);

    /// <summary>
    /// Takes what came back off each movement, until money runs one way only: first between the same two ends, then round three
    /// accounts or more, the shortest loop first. Each loop comes off every step of it alike, so an account's money in and out
    /// fall together. Gives the loops between accounts.
    /// </summary>
    internal static List<Loop> TakeOffLoops(Dictionary<(End From, End To), long> flows)
    {
        // Whatever order they came in, the same loops are found.
        var inOrder = flows.Keys.OrderBy(k => Order(k.From), StringComparer.Ordinal).ThenBy(k => Order(k.To), StringComparer.Ordinal).ToList();
        var loops = new List<Loop>();
        foreach (var there in inOrder)
        {
            // What went from an account to itself went nowhere.
            if (there.From == there.To)
            {
                flows[there] = 0;
                continue;
            }

            var back = (there.To, there.From);
            var cents = Math.Min(flows[there], flows.GetValueOrDefault(back));
            // What isn't sorted, or is on its way, isn't known to be the same money coming back.
            if (cents == 0 || there.From.Kind is FlowEndKind.NotSorted or FlowEndKind.OnItsWay or FlowEndKind.MissingSide || there.To.Kind is FlowEndKind.NotSorted or FlowEndKind.OnItsWay or FlowEndKind.MissingSide) continue;
            // Told from where the most of it left.
            var (first, second) = flows[there] >= flows[back] ? there : back;
            flows[there] -= cents;
            flows[back] -= cents;
            if (IsAccount(first) && IsAccount(second)) loops.Add(new([first.AccountId!.Value, second.AccountId!.Value], cents));
        }

        var between = inOrder.Where(k => IsAccount(k.From) && IsAccount(k.To)).ToLookup(k => k.From, k => k.To);
        while (Shortest() is { } loop)
        {
            var steps = loop.Select((end, i) => (end, loop[(i + 1) % loop.Count])).ToList();
            var cents = steps.Min(s => flows[s]);
            foreach (var step in steps) flows[step] -= cents;
            loops.Add(new([.. loop.Select(e => e.AccountId!.Value)], cents));
        }

        return loops;

        // Breadth first from each account until something leads back to it.
        List<End>? Shortest()
        {
            List<End>? best = null;
            foreach (var start in between.Select(g => g.Key))
            {
                var cameFrom = new Dictionary<End, End>();
                var queue = new Queue<End>([start]);
                while (queue.TryDequeue(out var at) && !cameFrom.ContainsKey(start))
                {
                    foreach (var next in between[at].Where(n => flows[(at, n)] > 0))
                    {
                        if (cameFrom.TryAdd(next, at)) queue.Enqueue(next);
                    }
                }

                if (!cameFrom.TryGetValue(start, out var last)) continue;
                List<End> path = [last];
                while (path[^1] != start) path.Add(cameFrom[path[^1]]);
                path.Reverse();
                if (best is null || path.Count < best.Count) best = path;
            }

            return best;
        }

        static string Order(End end) => $"{end.Name}\n{end.AccountId}\n{end.Kind}";
        static bool IsAccount(End end) => end.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount;
    }

    /// <summary>One more than the furthest account that paid into it, for each account that one did. There are no loops left.</summary>
    private static Dictionary<Guid, int> Steps(IReadOnlyList<Movement> movements)
    {
        var paidBy = movements.Where(m => m is { OneWayCents: > 0, From.Kind: FlowEndKind.Account, To.Kind: FlowEndKind.Account }).ToLookup(m => m.To.AccountId!.Value, m => m.From.AccountId!.Value);
        var steps = new Dictionary<Guid, int>();
        foreach (var account in paidBy.Select(g => g.Key)) StepOf(account);
        return steps;

        int StepOf(Guid account) => steps.TryGetValue(account, out var known) ? known : steps[account] = 1 + paidBy[account].Select(StepOf).DefaultIfEmpty(0).Max();
    }
}
