using Prospera.Contracts.V1;
using Prospera.Server.Accounts;

namespace Prospera.Server.Web;

/// <summary>One account on the way the money went.</summary>
/// <param name="Depth">How many accounts the money had been through before it.</param>
/// <param name="From">The accounts that paid into it, the most first.</param>
/// <param name="InCents">What reached it, without what went round and came back.</param>
/// <param name="PassedOnCents">What it sent to other accounts, the same way.</param>
/// <param name="SpentCents">What was spent from it.</param>
/// <param name="NotSortedCents">What left it that nobody has sorted.</param>
public sealed record FlowRouteLine(FlowAccount Account, int Depth, IReadOnlyList<string> From, long InCents, long PassedOnCents, long SpentCents, long NotSortedCents)
{
    /// <summary>What left it for another account and came back, or came to it and went back: one or the other.</summary>
    public long CameBackCents { get; init; }

    public long OutCents => PassedOnCents + SpentCents + NotSortedCents;

    /// <summary>Whether money only came to it: a loan that was repaid, or savings that were left alone.</summary>
    public bool OnlyReceived => OutCents == 0 && InCents > 0;
}

/// <summary>The whole way the money went, in short: each account after every one that paid into it, and right after the last of them.</summary>
public static class FlowRoute
{
    public static IReadOnlyList<FlowRouteLine> Of(GetFlowResponse flow)
    {
        var moved = flow.Movements.Where(m => m.OneWayCents > 0).ToList();
        var between = moved.Where(m => m.From.Kind == FlowEndKind.Account && m.To.Kind == FlowEndKind.Account).ToList();
        var paidBy = between.ToLookup(m => m.To.AccountId);
        var pays = between.ToLookup(m => m.From.AccountId);
        var accounts = flow.Accounts.ToDictionary(a => a.AccountId);
        var lines = new List<FlowRouteLine>();
        var depths = new Dictionary<string, int>();
        foreach (var account in flow.Accounts) Visit(account);
        return lines;

        // One way only, money has no loops: every account is reached once those that paid into it are.
        void Visit(FlowAccount account)
        {
            var from = paidBy[account.AccountId].OrderByDescending(m => m.OneWayCents).ToList();
            if (depths.ContainsKey(account.AccountId) || from.Any(m => !depths.ContainsKey(m.From.AccountId))) return;
            depths[account.AccountId] = from.Select(m => depths[m.From.AccountId] + 1).DefaultIfEmpty(0).Max();
            var outOf = moved.Where(m => m.From.Kind == FlowEndKind.Account && m.From.AccountId == account.AccountId).ToLookup(m => m.To.Kind, m => m.OneWayCents);
            lines.Add(new(account, depths[account.AccountId], [.. from.Select(m => m.From.Name)],
                moved.Where(m => m.To.Kind == FlowEndKind.Account && m.To.AccountId == account.AccountId).Sum(m => m.OneWayCents),
                outOf.Where(g => g.Key is not (FlowEndKind.Spending or FlowEndKind.Income or FlowEndKind.NotSorted or FlowEndKind.NotMatched)).Sum(g => g.Sum()),
                outOf[FlowEndKind.Spending].Sum() + outOf[FlowEndKind.Income].Sum(), outOf[FlowEndKind.NotSorted].Sum() + outOf[FlowEndKind.NotMatched].Sum())
                { CameBackCents = flow.Movements.Where(m => m.From.Kind == FlowEndKind.Account && m.From.AccountId == account.AccountId && IsKept(m.To) && m.To.AccountId != account.AccountId).Sum(m => m.AmountCents - m.OneWayCents) });
            foreach (var next in pays[account.AccountId].OrderByDescending(m => m.OneWayCents)) Visit(accounts[next.To.AccountId]);
        }
    }

    private static bool IsKept(FlowEnd end) => end.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount;

    /// <summary>What an account that only received money did with it.</summary>
    public static string Received(FlowAccount account) => account.Kind.IsLoan() ? "repaid" : account.Kind.IsDebt() ? "paid to it" : "left there";

    /// <summary>What the money that left it did, such as <c>passed on $4,600.00, spent $845.35</c>.</summary>
    public static string Words(FlowRouteLine line)
    {
        var parts = new[] { ("passed on", line.PassedOnCents), ("spent", line.SpentCents), ("not sorted", line.NotSortedCents) }.Where(p => p.Item2 > 0).ToList();
        return parts.Count == 1 ? parts[0].Item1 : string.Join(", ", parts.Select(p => $"{p.Item1} {MoneyText.Format(p.Item2)}"));
    }
}
