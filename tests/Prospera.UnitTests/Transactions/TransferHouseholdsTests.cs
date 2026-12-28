using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Transactions;

/// <summary>
/// Invented households whose truth is known: friends, rent, refunds and pay of the same sums as their transfers, on the same days. A person confirms the first few of each
/// route, truthfully. Whatever is linked after that must never hide spending or income.
/// </summary>
public sealed class TransferHouseholdsTests
{
    private static readonly string[] Names = ["PAY", "JOINT", "SAVINGS", "HOLIDAY", "SAM", "CARD", "LOAN"];
    private static readonly DateOnly Start = new(2026, 1, 1);

    /// <summary>How a bank writes it: the account's name, a masked number, the end of a number, or that with a reference that is new each time; or only a reference.</summary>
    public enum Style { Names, Masked, Ends, EndsWithReference, OnlyReference }

    private sealed record Row(Guid Id, int Account, DateOnly Date, long Cents, string Text, int Other)
    {
        public Guid Mate { get; init; }
        public bool IsSorted { get; set; }
        public bool IsTransfer => Other >= 0;
    }

    [Theory]
    [CombinatorialStyles]
    public void Nothing_that_was_spent_or_earned_is_hidden(Style style, int confirmed, int behind, bool ragged, bool onlyPaid, int apart)
    {
        var (made, truth, wrong) = (0, 0, new List<string>());
        for (var seed = 0; seed < 150; seed++)
        {
            var random = new Random(7400 + seed);
            var accounts = Names.Select(_ => Guid.NewGuid()).ToArray();
            var rows = Household(random, style, behind, ragged);
            var byId = rows.ToDictionary(r => r.Id);
            var words = new TransferWords(rows.GroupBy(r => (accounts[r.Account], r.Cents > 0, r.Text)).Select(g => (g.Key.Item1, g.Key.Item2, g.Key.Text, g.Count())));
            string Words(Row r) => words.Of(accounts[r.Account], r.Cents > 0, r.Text);

            var (routes, said) = (new TransferRoutes(), new HashSet<Guid>());
            foreach (var one in rows.Where(r => r.Cents < 0 && r.IsTransfer && byId.ContainsKey(r.Mate)).GroupBy(r => (r.Account, r.Other)).SelectMany(g => g.OrderBy(r => r.Date).Take(confirmed)))
            {
                var mate = byId[one.Mate];
                said.UnionWith([one.Id, mate.Id]);
                routes.Confirmed(accounts[one.Account], false, Words(one), accounts[mate.Account], 1, one.Date);
                // A mark on what was paid, whose other side Prospera then found, teaches one side.
                if (onlyPaid) routes.Linked(accounts[mate.Account], true, Words(mate), accounts[one.Account]);
                else routes.Confirmed(accounts[mate.Account], true, Words(mate), accounts[one.Account], 1, mate.Date);
            }

            foreach (var row in rows.Where(r => r.IsSorted)) routes.Against(accounts[row.Account], row.Cents > 0, Words(row), 1);
            var sides = rows.Where(r => !said.Contains(r.Id)).Select(r => new TransferSide(r.Id, accounts[r.Account], r.Date, r.Cents, Words(r), r.IsSorted)).ToList();
            // As Prospera does by itself: the usual days, and in a home that chose others the tighter and the wider say the same.
            var ways = new[] { Usual.Transfers.DaysApart, apart }.Distinct().Select(days => RouteMatcher.Pair(sides, routes, days)).ToList();
            var (pairs, open) = (ways.Select(w => w.Pairs).Aggregate((a, b) => [.. a.Where(p => b.Any(o => (o.OutId, o.InId) == (p.OutId, p.InId)))]), ways.SelectMany(w => w.Open).ToHashSet());
            made += pairs.Count;
            truth += rows.Count(r => r.Cents < 0 && r.IsTransfer && byId.ContainsKey(r.Mate) && !said.Contains(r.Id));
            foreach (var (outId, inId, reason) in pairs)
            {
                var (paid, got) = (byId[outId], byId[inId]);
                if (!paid.IsTransfer || !got.IsTransfer || paid.Other != got.Account || got.Other != paid.Account) wrong.Add($"{seed}: {paid.Text} {paid.Cents} + {got.Text}, {reason}");
            }

            var recorded = Enumerable.Range(0, Names.Length).ToDictionary(i => accounts[i], i => rows.Where(r => r.Account == i).Select(r => r.Date).ToList() is { Count: > 0 } days
                ? ((DateOnly First, DateOnly Last)?)(days.Min(), days.Max()) : null);
            foreach (var side in RouteMatcher.OneSided(sides, routes, new HashSet<Guid>([.. open, .. pairs.SelectMany(p => new[] { p.OutId, p.InId })]), recorded, 3))
            {
                var row = byId[side.Id];
                if (!row.IsTransfer || accounts[row.Other] != side.OtherAccountId) wrong.Add($"{seed}: {row.Text} {row.Cents} marked, {side.Reason}");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {made}:\n{string.Join('\n', wrong.Take(8))}");
        // It has to be of some use as well, where the bank says where the money went.
        if (style == Style.OnlyReference) return;
        Assert.True(made * 10 >= truth * 6, $"only {made} of {truth} were linked");
    }

    private static List<Row> Household(Random random, Style style, int behind, bool ragged)
    {
        var rows = new List<Row>();
        long[] sums = [2_000, 5_000, 10_000, 20_000, 30_000, 50_000, 65_000, 100_000];
        long Sum() => sums[random.Next(sums.Length)];
        const int days = 270;
        for (var d = 0; d < days; d++)
        {
            var day = Start.AddDays(d);
            if (d % 14 == 0)
            {
                Other(0, day, 250_000, "SALARY ACME PTY LTD", 0.9);
                Move(0, 1, day, 50_000);
                Move(1, 6, day.AddDays(1), 50_000);
            }

            if (d % 7 == 2) Move(0, 2, day, 20_000);
            if (d % 14 == 4) Move(4, 1, day, 65_000);
            // Rent, of the same sum on the same day as Sam's share.
            if (d % 14 == 4) Other(1, day, -65_000, To(8_001), 0.5);
            if (d % 30 == 9) Move(0, 3, day, Sum());
            if (random.NextDouble() < 0.10) Move(random.Next(2) * 4, 2, day, Sum());
            if (random.NextDouble() < 0.12) Other(random.Next(2), day, -Sum(), style == Style.Names ? Friend() + " PAID" : To(8_000 + random.Next(5)), 0.4);
            if (random.NextDouble() < 0.06) Other(random.Next(3), day, Sum(), style == Style.Names ? "FROM " + Friend() : From(8_000 + random.Next(5)), 0.4);
            if (random.NextDouble() < 0.04) Other(random.Next(6), day, Sum(), "REFUND SHOP", 0);
            if (random.NextDouble() < 0.40) Other(5, day, -random.Next(500, 20_000), "SHOP", 0.5);
        }

        rows.RemoveAll(r => r.Date > Start.AddDays(days - 1) || (behind > 0 && r.Account is 2 or 3 && r.Date > Start.AddDays(days - 1 - behind)));
        if (ragged)
        {
            // Each file ends on a day of its own, and one account's begins late.
            var (ends, late) = (Names.Select(_ => Start.AddDays(days - 1 - random.Next(12))).ToArray(), random.Next(1, 4));
            rows.RemoveAll(r => r.Date > ends[r.Account] || (r.Account == late && r.Date < Start.AddDays(60)));
        }

        return rows;

        string Friend() => new[] { "MIA", "NOAH", "TRADIE" }[random.Next(3)];
        string Reference() => style == Style.EndsWithReference ? $" REF {random.Next(1_000, 10_000)}" : "";
        string Plain() => $"INTERNET TRANSFER {random.Next(100_000, 1_000_000)}";
        string To(int number) => style == Style.OnlyReference ? Plain() : (style == Style.Masked ? $"TRANSFER TO XX{number} APP" : $"TRANSFER TO {number}") + Reference();
        string From(int number) => style == Style.OnlyReference ? Plain() : (style == Style.Masked ? $"TRANSFER FROM XX{number} APP" : $"TRANSFER FROM {number}") + Reference();
        int Number(int account) => 1_111 * (account + 1);

        void Other(int account, DateOnly day, long cents, string text, double sorted) =>
            rows.Add(new(Guid.CreateVersion7(), account, day, cents, text, -1) { IsSorted = random.NextDouble() < sorted });

        void Move(int from, int to, DateOnly day, long cents)
        {
            var (paid, got) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            rows.Add(new(paid, from, day, -cents, style == Style.Names ? $"TO {Names[to]}" : To(Number(to)), to) { Mate = got });
            rows.Add(new(got, to, day.AddDays(random.Next(2)), cents, style == Style.Names ? $"FROM {Names[from]}" : From(Number(from)), from) { Mate = paid });
        }
    }

    [AttributeUsage(AttributeTargets.Method)]
    private sealed class CombinatorialStylesAttribute : Xunit.v3.DataAttribute
    {
        public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(System.Reflection.MethodInfo testMethod, Xunit.Sdk.DisposalTracker disposalTracker) =>
            new([.. from style in Enum.GetValues<Style>() from confirmed in new[] { 1, 3 } from behind in new[] { 0, 30 } from ragged in new[] { false, true } from onlyPaid in new[] { false, true } from apart in new[] { 3, 2, 6 }
                 select new TheoryDataRow(style, confirmed, behind, ragged, onlyPaid, apart)]);

        public override bool SupportsDiscoveryEnumeration() => true;
    }
}
