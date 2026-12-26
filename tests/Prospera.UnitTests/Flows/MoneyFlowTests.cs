using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Flows;

namespace Prospera.UnitTests.Flows;

public sealed class MoneyFlowTests
{
    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 30);
    private static readonly CategoryEntity Salary = Category("Salary", "Income", CategoryKind.Income), Rent = Category("Rent received", "Income", CategoryKind.Income),
        Food = Category("Groceries", "Food"), Rates = Category("Council rates", "Home"), Interest = Category("Loan interest", "Other");

    private readonly List<FlowingAccount> accounts = [];
    private readonly List<FlowLine> lines = [];

    /// <summary>November 2026 of the design's worked example. Its figures are the design's, not the code's.</summary>
    [Fact]
    public void The_worked_example_comes_out_to_the_cent()
    {
        var (sam, aubrey, joint) = (Add("Sam everyday", 1_620_00), Add("Aubrey everyday", 900_00), Add("Joint everyday", 4_100_00));
        var (loans, bills, pot) = (Add("Loan holding", 50_00, AccountKind.Savings), Add("Bills holding", 2_310_00, AccountKind.Savings), Add("Car pot", 410_00, AccountKind.Savings));
        var (rainy, home, car) = (Add("Rainy day", 9_000_00, AccountKind.Savings), Add("Home loan", -500_000_00, AccountKind.Mortgage), Add("Car loan", -20_000_00, AccountKind.CarLoan));
        Line(sam, 15, 6_003_34, Salary);
        Move(sam, joint, 15, 4_200_00);
        Move(sam, pot, 15, 650_00);
        Line(sam, 20, -1_010_00, Food);
        Line(aubrey, 5, 2_300_00, Salary);
        Line(aubrey, 19, 2_300_00, Salary);
        Move(aubrey, joint, 5, 2_300_00);
        Move(aubrey, joint, 19, 2_300_00);
        Line(joint, 3, 2_239_81, Rent);
        Move(joint, loans, 28, 3_300_00);
        Move(joint, bills, 28, 1_900_00);
        Move(joint, rainy, 20, 600_00);
        Line(joint, 12, -4_890_00, Food);
        Move(loans, home, 28, 3_300_00);
        Line(bills, 24, -2_416_20, Rates);
        Move(pot, car, 20, 600_00);
        lines.Add(new(home, From, -2_050_11, Interest, Charged: true));

        var flow = MoneyFlow.Of(accounts, lines, From, To);

        Assert.Equal((1_620_00, 6_003_34, 5_860_00, 0, 1_763_34, 1), Figures(sam));
        Assert.Equal((4_100_00, 11_039_81, 10_690_00, 0, 4_449_81, 2), Figures(joint));
        Assert.Equal((50_00, 3_300_00, 3_300_00, 0, 50_00, 3), Figures(loans));
        Assert.Equal((2_310_00, 1_900_00, 2_416_20, 0, 1_793_80, 3), Figures(bills));
        Assert.Equal((410_00, 650_00, 600_00, 0, 460_00, 2), Figures(pot));
        // Owed more by the interest and less by the repayment.
        Assert.Equal((-500_000_00, 3_300_00, 0, 2_050_11, -498_750_11, 4), Figures(home));
        var contribution = flow.Movements.Single(m => m.From.AccountId == aubrey && m.To.AccountId == joint);
        Assert.Equal((4_600_00, 2, new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 19)), (contribution.Cents, contribution.Count, contribution.First, contribution.Last));
        Assert.Empty(flow.Loops);

        (long, long, long, long, long, int) Figures(Guid id)
        {
            var a = flow.Accounts.Single(x => x.Account.Id == id);
            return (a.StartedCents, a.InCents, a.OutCents, a.ChargedCents, a.EndedCents, a.Step);
        }
    }

    [Fact]
    public void Back_and_forth_leaves_the_difference_and_round_a_loop_leaves_none_of_it()
    {
        var (a, b, c) = (Add("A", 1_000_00), Add("B", 0), Add("C", 0));
        Move(a, b, 3, 500_00);
        Move(b, a, 9, 200_00);
        Move(b, c, 10, 120_00);
        Move(c, a, 11, 50_00);

        var flow = MoneyFlow.Of(accounts, lines, From, To);

        // $500 less the $200 that came straight back, less the $50 that came back by way of C.
        Assert.Equal([(a, b, 500_00, 250_00), (b, a, 200_00, 0), (b, c, 120_00, 70_00), (c, a, 50_00, 0)], flow.Movements.Select(m => (m.From.AccountId!.Value, m.To.AccountId!.Value, m.Cents, m.OneWayCents)));
        Assert.Equal([200_00, 50_00], flow.Loops.Select(l => l.Cents));
        Assert.Equal([a, b], flow.Loops[0].AccountIds);
        Assert.Equal([a, b, c], flow.Loops[1].AccountIds);
        Assert.Equal([1, 2, 3], flow.Accounts.Select(x => x.Step));
        Assert.Equal([700_00 + 50_00, 180_00, 70_00], flow.Accounts.Select(x => x.EndedCents));
    }

    [Fact]
    public void A_transfer_across_the_end_is_on_its_way_and_starts_the_next_period_from_there()
    {
        var (a, b) = (Add("A", 5_000_00), Add("B", 0));
        lines.Add(new(a, To, -4_200_00, Pair: (b, To.AddDays(2))));

        var now = MoneyFlow.Of(accounts, lines, From, To);
        var next = MoneyFlow.Of(accounts, [new(b, To.AddDays(2), 4_200_00, Pair: (a, To))], To.AddDays(1), To.AddDays(31));

        var (left, arrived) = (Assert.Single(now.Movements), Assert.Single(next.Movements));
        Assert.Equal((new End(FlowEndKind.Account, a, "A"), new End(FlowEndKind.OnItsWay, b, "B"), 4_200_00), (left.From, left.To, left.Cents));
        Assert.Equal((new End(FlowEndKind.OnItsWay, a, "A"), new End(FlowEndKind.Account, b, "B"), 4_200_00), (arrived.From, arrived.To, arrived.Cents));
        Assert.Equal(800_00, Assert.Single(now.Accounts).EndedCents);
    }

    [Fact]
    public void Each_end_is_told_from_what_is_known_of_it()
    {
        var (a, super, card) = (Add("A", 0), Add("Super", 0, AccountKind.Super, valued: true), Add("Card", 0, AccountKind.CreditCard));
        lines.Add(new(a, From, -10_00, MarkedAccountId: super));
        lines.Add(new(a, From, -20_00, MarkedAccountId: card));
        Line(a, 2, -30_00, null);
        Line(a, 2, 40_00, null);
        Line(a, 3, -50_00, Food);
        Line(a, 4, 5_00, Food);

        var ends = MoneyFlow.Of(accounts, lines, From, To).Movements.ToDictionary(m => (m.From.Kind == FlowEndKind.Account ? m.To : m.From, m.From.Kind == FlowEndKind.Account), m => (m.Cents, m.OneWayCents));

        Assert.Equal((10_00, 10_00), ends[(new(FlowEndKind.ValuedAccount, super, "Super"), true)]);
        Assert.Equal((20_00, 20_00), ends[(new(FlowEndKind.MissingSide, card, "Card"), true)]);
        // Money that isn't sorted isn't known to be the same money coming back; a refund is.
        Assert.Equal((30_00, 30_00), ends[(new(FlowEndKind.NotSorted), true)]);
        Assert.Equal((40_00, 40_00), ends[(new(FlowEndKind.NotSorted), false)]);
        Assert.Equal((50_00, 45_00), ends[(new(FlowEndKind.Spending, Name: "Food"), true)]);
        Assert.Equal((5_00, 0), ends[(new(FlowEndKind.Spending, Name: "Food"), false)]);
    }

    /// <summary>
    /// The rule, over a thousand invented households: every balance here is added up from the bank's own rows, apart from the code.
    /// </summary>
    [Fact]
    public void Every_account_balances_whatever_happened()
    {
        var (straddled, looped, missing, opened, closed) = (0, 0, 0, 0, 0);
        for (var seed = 1; seed <= 1_000; seed++)
        {
            var random = new Random(seed);
            var household = Enumerable.Range(0, random.Next(2, 9)).Select(i => (Id: Guid.NewGuid(), Opening: random.NextInt64(-900_000, 900_000),
                Opened: random.Next(5) == 0 ? From.AddDays(random.Next(30)) : From.AddDays(-60), Closed: random.Next(6) == 0 ? From.AddDays(random.Next(30)) : (DateOnly?)null, Valued: i > 1 && random.Next(6) == 0)).ToList();
            var bank = new List<(Guid Account, FlowLine Line)>();
            void Post(FlowLine line) => bank.Add((line.AccountId, line));
            for (var i = random.Next(80); i > 0; i--)
            {
                var (one, other) = (household[random.Next(household.Count)], household[random.Next(household.Count)]);
                var (cents, day) = (random.NextInt64(1, 500_000), From.AddDays(random.Next(-40, 70)));
                if (one.Valued || !IsOpen(one, day)) continue;
                var arrives = day.AddDays(random.Next(-2, 4));
                if (random.Next(3) > 0 && other.Id != one.Id)
                {
                    if (other.Valued) Post(new(one.Id, day, random.Next(4) == 0 ? cents : -cents, MarkedAccountId: other.Id));
                    else if (random.Next(10) == 0) Post(new(one.Id, day, -cents, MarkedAccountId: other.Id));
                    else if (IsOpen(other, arrives))
                    {
                        Post(new(one.Id, day, -cents, Pair: (other.Id, arrives)));
                        Post(new(other.Id, arrives, cents, Pair: (one.Id, day)));
                    }
                }
                else Post(new(one.Id, day, random.Next(3) == 0 ? cents : -cents, random.Next(5) switch { 0 => Salary, 1 => null, 2 => Rates, _ => Food }, Charged: random.Next(8) == 0));
            }

            long BalanceAfter((Guid Id, long Opening, DateOnly, DateOnly?, bool) account, DateOnly day) => account.Opening + bank.Where(b => b.Account == account.Id && b.Line.Date <= day).Sum(b => b.Line.Cents);
            var flow = MoneyFlow.Of(
                [.. household.Select((a, i) => new FlowingAccount(a.Id, $"Account {i}", AccountKind.Savings, a.Valued, a.Opened, a.Closed, BalanceAfter(a, From.AddDays(-1))))],
                [.. bank.Select(b => b.Line).Where(l => l.Date >= From && l.Date <= To)], From, To);

            foreach (var account in flow.Accounts)
            {
                var known = household.Single(a => a.Id == account.Account.Id);
                Assert.Equal((BalanceAfter(known, From.AddDays(-1)), BalanceAfter(known, To)), (account.StartedCents, account.EndedCents));
                Assert.Equal(account.StartedCents + account.InCents, account.OutCents + account.ChargedCents + account.EndedCents);
                // Taking loops off changes what came in and what went out alike.
                long OneWay(Func<Movement, End> end) => flow.Movements.Where(m => end(m) is { Kind: FlowEndKind.Account } e && e.AccountId == known.Id).Sum(m => m.OneWayCents);
                Assert.Equal(account.InCents - account.OutCents, OneWay(m => m.To) - OneWay(m => m.From));
            }

            Assert.Equal(bank.Where(b => b.Line.Date >= From && b.Line.Date <= To).Select(b => b.Account).ToHashSet(), flow.Accounts.Select(a => a.Account.Id).ToHashSet());
            Assert.All(flow.Movements, m => Assert.InRange(m.OneWayCents, 0, m.Cents));
            // With no loop left, every step goes to a later column.
            var steps = flow.Accounts.ToDictionary(a => a.Account.Id, a => a.Step);
            Assert.All(flow.Movements.Where(m => m is { OneWayCents: > 0, From.Kind: FlowEndKind.Account, To.Kind: FlowEndKind.Account }), m => Assert.True(steps[m.From.AccountId!.Value] < steps[m.To.AccountId!.Value]));
            Assert.All(flow.Loops, l => Assert.Equal(l.AccountIds.Count, l.AccountIds.Distinct().Count()));

            straddled += flow.Movements.Count(m => m.To.Kind == FlowEndKind.OnItsWay || m.From.Kind == FlowEndKind.OnItsWay);
            looped += flow.Loops.Count(l => l.AccountIds.Count > 2);
            missing += flow.Movements.Count(m => m.To.Kind == FlowEndKind.MissingSide);
            opened += flow.Accounts.Count(a => a.Account.OpenedOn >= From);
            closed += flow.Accounts.Count(a => a.Account.ClosedOn is not null);
        }

        // The rule was tried on every shape it is about.
        Assert.All([straddled, looped, missing, opened, closed], n => Assert.True(n > 50));

        static bool IsOpen((Guid Id, long Opening, DateOnly Opened, DateOnly? Closed, bool Valued) account, DateOnly day) => day >= account.Opened && !(day > account.Closed);
    }

    [Fact]
    public void A_pay_cycle_runs_from_one_pay_to_the_day_before_the_next()
    {
        DateOnly today = new(2026, 12, 25), first = new(2026, 11, 19), second = new(2026, 12, 3), third = new(2026, 12, 17);

        Assert.Equal(new FlowDates(second, new(2026, 12, 16), false, new(2026, 12, 2), third), FlowDates.PayCycle(new(2026, 12, 10), today, [third, first, second]));
        Assert.Equal(new FlowDates(third, today, true, new(2026, 12, 16), null), FlowDates.PayCycle(today, today, [first, second, third]));
        Assert.Equal(new FlowDates(first, new(2026, 12, 2), false, null, second), FlowDates.PayCycle(first, today, [first, second, third]));
        Assert.Null(FlowDates.PayCycle(new(2026, 11, 18), today, [first, second, third]));
    }

    [Fact]
    public void A_month_leads_only_to_months_there_is_something_to_show_for()
    {
        DateOnly today = new(2026, 12, 25);

        Assert.Equal(new FlowDates(new(2026, 12, 1), new(2026, 12, 31), true, new(2026, 11, 30), null), FlowDates.Month(today, today, new(2026, 1, 1)));
        Assert.Equal(new FlowDates(new(2026, 11, 1), new(2026, 11, 30), false, null, new(2026, 12, 1)), FlowDates.Month(new(2026, 11, 9), today, new(2026, 11, 1)));
    }

    private static CategoryEntity Category(string name, string group, CategoryKind kind = CategoryKind.Spending) => new() { Id = Guid.NewGuid(), Name = name, Group = group, Kind = kind };

    private Guid Add(string name, long before, AccountKind kind = AccountKind.Transaction, bool valued = false)
    {
        accounts.Add(new(Guid.NewGuid(), name, kind, valued, From.AddYears(-1), null, before));
        return accounts[^1].Id;
    }

    private void Line(Guid account, int day, long cents, CategoryEntity? category) => lines.Add(new(account, new(2026, 11, day), cents, category));

    private void Move(Guid from, Guid to, int day, long cents)
    {
        var on = new DateOnly(2026, 11, day);
        lines.Add(new(from, on, -cents, Pair: (to, on)));
        lines.Add(new(to, on, cents, Pair: (from, on)));
    }
}
