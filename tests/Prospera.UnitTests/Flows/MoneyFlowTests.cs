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

    /// <summary>A rebate that came before its bill: the category is below nothing, and nothing drawn from it is.</summary>
    [Fact]
    public void More_back_than_was_spent_is_money_that_came_in_from_there()
    {
        var joint = Add("Joint everyday", 100_00);
        Line(joint, 5, 80_00, Food);
        Line(joint, 9, -30_00, Food);

        var flow = MoneyFlow.Of(accounts, lines, From, To);

        Assert.Equal((100_00, 80_00, 30_00, 150_00), flow.Accounts.Select(a => (a.StartedCents, a.InCents, a.OutCents, a.EndedCents)).Single());
        Assert.Equal([(FlowEndKind.Spending, FlowEndKind.Account, 80_00L), (FlowEndKind.Account, FlowEndKind.Spending, 30_00L)], flow.Movements.Select(m => (m.From.Kind, m.To.Kind, m.Cents)));
        Assert.All(flow.Movements, m => Assert.True(m.OneWayCents >= 0));
    }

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

    /// <summary>The joint account pays a card and a holding account, and is followed through both. Every amount is as it was, never a share.</summary>
    [Fact]
    public void One_account_is_followed_through_the_card_it_paid_to_what_the_card_bought()
    {
        var (sam, joint, card, holding, home, other) = (Add("Sam everyday", 0), Add("Joint everyday", 0), Add("Sam card", 0, AccountKind.CreditCard), Add("Loan holding", 0, AccountKind.Savings), Add("Home loan", -1_000_00, AccountKind.Mortgage), Add("Other", 0));
        Line(sam, 1, 5_000_00, Salary);
        Move(sam, joint, 2, 3_000_00);
        Move(sam, card, 3, 100_00);
        Move(sam, other, 3, 50_00);
        Line(joint, 4, -200_00, Rates);
        Move(joint, holding, 5, 900_00);
        Move(holding, home, 6, 700_00);
        Line(card, 7, -350_00, Food);
        Move(joint, card, 20, 400_00);

        var flow = MoneyFlow.Of(accounts, lines, From, To);
        var path = AccountPath.Of(flow, joint, [Paid(card, joint, 400_00), Paid(card, sam, 100_00)], From);

        Assert.True(path.AccountIds.SetEquals([joint, card, holding, home]));
        Assert.Equal(
        [
            "Sam everyday > Joint everyday 300000", "Joint everyday > Loan holding 90000", "Loan holding > Home loan 70000", "Joint everyday > Sam card 40000", "Sam card > Food 35000",
            "Joint everyday > Home 20000", "Sam card > Sam card 10000",
        ], path.Movements.Select(Told));
        Assert.Equal(FlowEndKind.OtherAccount, path.Movements[0].From.Kind);
        Assert.Equal(FlowEndKind.OtherMoney, path.Movements[^1].From.Kind);
        var paid = Assert.Single(path.Cards);
        Assert.Equal((card, 400_00L, 0L, false), (paid.CardId, paid.PaidCents, paid.MatchedCents, paid.Exact));
        foreach (var on in flow.Accounts.Where(a => path.AccountIds.Contains(a.Account.Id))) Assert.Equal(on.EndedCents - on.StartedCents, Change(path, on.Account.Id));
    }

    [Fact]
    public void A_payment_said_to_be_for_purchases_leads_to_those_and_to_nothing_else_the_card_bought()
    {
        var (joint, card) = (Add("Joint everyday", 1_000_00), Add("Sam card", -500_00, AccountKind.CreditCard));
        Line(card, 7, -999_00, Rates);
        Line(card, 8, -30_00, Food);
        Move(joint, card, 9, 100_00);
        // Bought the month before, some of it, and 5.00 given back. 15.00 of the payment isn't said.
        List<FlowLine> bought = [new(card, From.AddDays(-4), -60_00, Food), new(card, From.AddDays(7), -30_00, Food), new(card, From.AddDays(8), 5_00, Rates)];

        var path = AccountPath.Of(MoneyFlow.Of(accounts, lines, From, To), joint, [Paid(card, joint, 100_00, [.. bought])], From);

        Assert.Equal(["Joint everyday > Sam card 10000", "Sam card > Food 9000", "Sam card > Sam card 1500", "Home > Sam card 500"], path.Movements.Select(Told));
        Assert.Equal(FlowEndKind.NotMatched, path.Movements[2].To.Kind);
        Assert.Equal(0, Change(path, card));
        var paid = Assert.Single(path.Cards);
        Assert.Equal((100_00L, 85_00L, true, 60_00L), (paid.PaidCents, paid.MatchedCents, paid.Exact, paid.BeforeCents));
        Assert.Equal((From.AddDays(-4), From.AddDays(7)), (paid.For[0].First, paid.For[0].Last));

        // One payment that nobody matched, and it is the card's own purchases again.
        Move(joint, card, 12, 50_00);
        path = AccountPath.Of(MoneyFlow.Of(accounts, lines, From, To), joint, [Paid(card, joint, 100_00, [.. bought]), Paid(card, joint, 50_00)], From);
        Assert.Equal(["Sam card > Home 99900", "Joint everyday > Sam card 15000", "Sam card > Food 3000"], path.Movements.Select(Told));
        Assert.Equal((150_00L, 85_00L, false), (path.Cards[0].PaidCents, path.Cards[0].MatchedCents, path.Cards[0].Exact));
    }

    /// <summary>What is known never comes to more than what was paid: then something isn't as it was, and the card's own purchases are shown.</summary>
    [Fact]
    public void A_payment_for_less_than_its_purchases_leads_to_none_in_particular()
    {
        var (joint, card) = (Add("Joint everyday", 1_000_00), Add("Sam card", 0, AccountKind.CreditCard));
        Line(card, 7, -100_00, Food);
        Move(joint, card, 9, 60_00);

        var path = AccountPath.Of(MoneyFlow.Of(accounts, lines, From, To), joint, [Paid(card, joint, 60_00, new FlowLine(card, From.AddDays(6), -100_00, Food))], From);

        Assert.Equal(["Sam card > Food 10000", "Joint everyday > Sam card 6000"], path.Movements.Select(Told));
        Assert.Equal((60_00L, 0L, false), (path.Cards[0].PaidCents, path.Cards[0].MatchedCents, path.Cards[0].Exact));
    }

    [Fact]
    public void Only_payments_with_something_left_are_counted_as_not_said()
    {
        var (joint, card) = (Add("Joint everyday", 1_000_00), Add("Sam card", 0, AccountKind.CreditCard));
        Move(joint, card, 9, 60_00);
        Move(joint, card, 12, 50_00);

        var path = AccountPath.Of(MoneyFlow.Of(accounts, lines, From, To), joint,
            [Paid(card, joint, 60_00, new FlowLine(card, From, -60_00, Food)), Paid(card, joint, 50_00, new FlowLine(card, From, -45_00, Rates))], From);

        var left = path.Movements.Single(m => m.To.Kind == FlowEndKind.NotMatched);
        Assert.Equal((5_00L, 1), (left.Cents, left.Count));
    }

    [Fact]
    public void A_refund_on_the_way_is_no_money_from_elsewhere()
    {
        var (joint, card) = (Add("Joint everyday", 1_000_00), Add("Sam card", 0, AccountKind.CreditCard));
        Line(card, 7, -100_00, Food);
        Line(card, 8, 30_00, Rates);
        Move(joint, card, 9, 70_00);

        var flow = MoneyFlow.Of(accounts, lines, From, To);
        var path = AccountPath.Of(flow, joint, [Paid(card, joint, 70_00)], From);

        Assert.Equal(["Sam card > Food 10000", "Joint everyday > Sam card 7000", "Home > Sam card 3000"], path.Movements.Select(Told));
        Assert.Equal(flow.Accounts.Where(a => a.Account.Id == card).Select(a => a.EndedCents - a.StartedCents), [Change(path, card)]);
    }

    [Fact]
    public void Money_that_went_round_does_not_lead_back_to_the_account_followed()
    {
        var (a, b, c) = (Add("A", 1_000_00), Add("B", 0), Add("C", 0));
        Move(a, b, 3, 500_00);
        Move(b, c, 10, 120_00);
        Move(c, a, 11, 50_00);

        var path = AccountPath.Of(MoneyFlow.Of(accounts, lines, From, To), b, [], From);

        Assert.True(path.AccountIds.SetEquals([b, c]));
        Assert.Equal(["A > B 50000", "B > C 12000", "C > A 5000"], path.Movements.Select(Told));
        // What came back is told, and isn't in the picture.
        Assert.Equal([450_00L, 70_00L, 0L], path.Movements.Select(m => m.OneWayCents));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(5, 11)]
    [InlineData(6, 5)] // Out before in.
    public void What_went_straight_through_an_account_is_in_no_movement(int came, int left)
    {
        var joint = Add("Joint everyday", 100_00);
        Line(joint, 3, -20_00, Food);
        Through(joint, new(2026, 11, came), new(2026, 11, left), 13_50);

        var flow = MoneyFlow.Of(accounts, lines, From, To);

        Assert.Equal(["Joint everyday > Food -20_00"], flow.Movements.Select(m => $"{m.From.Name} > {m.To.Name} {-m.Cents / 100}_00"));
        Assert.Equal((100_00L, 0L, 20_00L, 80_00L), flow.Accounts.Select(a => (a.StartedCents, a.InCents, a.OutCents, a.EndedCents)).Single());
    }

    [Fact]
    public void One_that_left_after_the_period_is_on_its_way_and_the_account_still_balances()
    {
        var joint = Add("Joint everyday", 100_00);
        Through(joint, To, To.AddDays(1), 13_50);

        var flow = MoneyFlow.Of(accounts, [.. lines.Where(l => l.Date <= To)], From, To);

        Assert.Equal(113_50, Assert.Single(flow.Accounts).EndedCents);
        Assert.Equal(FlowEndKind.OnItsWay, Assert.Single(flow.Movements).From.Kind);
    }

    private void Through(Guid account, DateOnly came, DateOnly left, long cents)
    {
        lines.Add(new(account, came, cents, Pair: (account, left)));
        lines.Add(new(account, left, -cents, Pair: (account, came)));
    }

    private static CardPaid Paid(Guid card, Guid from, long cents, params FlowLine[] purchases) => new(card, from, From.AddDays(8), cents, purchases);

    private static string Told(Movement m) => $"{m.From.Name} > {m.To.Name} {m.Cents}";

    private static long Change(AccountPath path, Guid id) =>
        path.Movements.Where(m => m.To is { Kind: FlowEndKind.Account } && m.To.AccountId == id).Sum(m => m.Cents) - path.Movements.Where(m => m.From is { Kind: FlowEndKind.Account } && m.From.AccountId == id).Sum(m => m.Cents);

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

        Assert.Equal(new FlowDates(new(2026, 12, 1), new(2026, 12, 31), true, new(2026, 11, 30), null, new(2026, 11, 1)), FlowDates.Month(today, today, new(2026, 1, 1)));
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
