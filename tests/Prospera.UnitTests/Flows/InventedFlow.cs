using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Data;
using Prospera.Server.Flows;

namespace Prospera.UnitTests.Flows;

/// <summary>An invented household's month, put through the same arithmetic as a real one's.</summary>
internal sealed class InventedFlow
{
    public static readonly DateOnly From = new(2026, 12, 1), To = new(2026, 12, 28);
    private readonly List<FlowingAccount> accounts = [];
    private readonly List<FlowLine> lines = [];
    private readonly Dictionary<string, CategoryEntity> categories = [];

    public Guid Add(string name, AccountKind kind = AccountKind.Savings, long before = 1_000_00, bool valued = false)
    {
        accounts.Add(new(Guid.NewGuid(), name, kind, valued, From.AddDays(-90), null, before));
        return accounts[^1].Id;
    }

    /// <summary>A linked transfer, or one that is marked as for an account kept by its value.</summary>
    public void Move(string from, string to, long cents, int day)
    {
        var (out_, in_) = (Of(from), Of(to));
        if (!out_.Valued) lines.Add(new(out_.Id, On(day), -cents, Pair: in_.Valued ? null : (in_.Id, On(day)), MarkedAccountId: in_.Valued ? in_.Id : null));
        if (!in_.Valued) lines.Add(new(in_.Id, On(day), cents, Pair: out_.Valued ? null : (out_.Id, On(day)), MarkedAccountId: out_.Valued ? out_.Id : null));
    }

    /// <summary>Money spent when it is below zero, and earned or given back when it is above.</summary>
    public void Line(string account, long cents, string category, int day, bool income = false)
    {
        if (!categories.TryGetValue(category, out var entity)) categories[category] = entity = new() { Id = Guid.NewGuid(), Name = category, Group = category, Kind = income ? CategoryKind.Income : CategoryKind.Spending };
        lines.Add(new(Of(account).Id, On(day), cents, entity));
    }

    public GetFlowResponse Flow(string? follow = null)
    {
        var flow = MoneyFlow.Of(accounts, lines, From, To);
        var dates = new FlowDates(From, To, false, null, null, null);
        var answer = new GetFlowResponse { Period = FlowPeriod.FourWeeks, From = From.ToProto(), To = To.ToProto(), Ongoing = true };
        answer.Accounts.AddRange(flow.Accounts.Select(a => FlowGrpcService.ToMessage(a, dates)));
        answer.Movements.AddRange(flow.Movements.Select(FlowGrpcService.ToMessage));
        answer.Loops.AddRange(flow.Loops.Select(FlowGrpcService.ToMessage));
        if (follow is not null && flow.Accounts.Any(a => a.Account.Name == follow)) answer.Followed = FlowGrpcService.ToMessage(Of(follow).Id, AccountPath.Of(flow, Of(follow).Id, [], From), flow);
        return answer;
    }

    /// <summary>The same as what was planned for the coming days: the first of it seen, one payment not, and the rest still to come.</summary>
    public GetFlowResponse Planned()
    {
        var flow = Flow();
        flow.Planned = new() { From = flow.From, To = flow.To, Loops = { flow.Loops } };
        foreach (var (index, movement) in flow.Movements.Index())
        {
            flow.Planned.Movements.Add(new PlannedMovement
            {
                Movement = movement,
                Dues =
                {
                    new Occurrence
                    {
                        ItemId = Guid.NewGuid().ToString(), Name = $"{movement.From.Name} to {movement.To.Name}", Due = movement.FirstDate, PlannedCents = movement.AmountCents,
                        State = index == 1 ? OccurrenceState.Missed : index % 3 == 0 ? OccurrenceState.Paid : OccurrenceState.Due, PaidOn = index % 3 == 0 ? movement.FirstDate : null,
                    },
                },
            });
        }

        return flow;
    }

    public IReadOnlyList<Account> Accounts => [.. accounts.Select(a => new Account { Id = a.Id.ToString(), Name = a.Name, Kind = a.Kind, Source = a.Valued ? BalanceSource.Values : BalanceSource.Transactions })];

    private FlowingAccount Of(string name) => accounts.Single(a => a.Name == name);
    private static DateOnly On(int day) => new(2026, 12, day);

    /// <summary>$1,080.00 went to My savings and $1,000.00 came back; $400.00 went from Everyday to Holding, on to Rainy day and back.</summary>
    public static InventedFlow Small()
    {
        var home = new InventedFlow();
        home.Add("Everyday", AccountKind.Transaction, 612_40);
        home.Add("Joint account", AccountKind.Transaction, 940_00);
        home.Add("Holding", before: 150_00);
        home.Add("My savings", before: 3_200_00);
        home.Add("Rainy day", before: 2_500_00);
        home.Add("Rewards card", AccountKind.CreditCard, -310_00);
        home.Add("Car loan", AccountKind.CarLoan, -14_200_00);
        home.Line("Everyday", 4_650_00, "Salary", 3, income: true);
        home.Move("Everyday", "Joint account", 1_450_00, 4);
        home.Move("Everyday", "Joint account", 1_450_00, 18);
        home.Move("Everyday", "My savings", 540_00, 1);
        home.Move("Everyday", "My savings", 540_00, 15);
        home.Move("My savings", "Everyday", 500_00, 9);
        home.Move("My savings", "Everyday", 500_00, 22);
        home.Move("Everyday", "Holding", 900_00, 4);
        home.Move("Holding", "Car loan", 500_00, 10);
        home.Move("Holding", "Rainy day", 400_00, 5);
        home.Move("Rainy day", "Everyday", 400_00, 19);
        home.Line("Everyday", -420_00, "Personal", 12);
        home.Line("Joint account", -1_480_00, "Home", 6);
        home.Move("Joint account", "Rewards card", 1_150_00, 20);
        home.Line("Rewards card", -780_00, "Food", 8);
        home.Line("Rewards card", 20_00, "Food", 11);
        home.Line("Rewards card", -240_00, "Transport", 13);
        home.Line("Rewards card", -150_00, "Fun", 21);
        return home;
    }

    /// <summary>Two people with an account together. Their money ends in savings, in a loan that had a fee, on a card and in two pots, some of it after it came back.</summary>
    public static InventedFlow Shared()
    {
        var home = new InventedFlow();
        foreach (var (name, kind, before) in new[]
        {
            ("Alex everyday", AccountKind.Transaction, 1_400_00L), ("Joint everyday", AccountKind.Transaction, 2_100_00L), ("Bills holding", AccountKind.Savings, 300_00L), ("Car fund", AccountKind.Savings, 900_00L),
            ("Alex savings", AccountKind.Savings, 6_000_00L), ("Emergency fund", AccountKind.Savings, 9_000_00L), ("Spare pot", AccountKind.Savings, 50_00L), ("Home loan", AccountKind.Mortgage, -385_000_00L), ("Rewards card", AccountKind.CreditCard, -640_00L),
        }) home.Add(name, kind, before);
        home.Line("Alex everyday", 7_400_00, "Salary", 2, income: true);
        home.Line("Joint everyday", 3_900_00, "Sam’s pay", 3, income: true);
        home.Move("Alex everyday", "Joint everyday", 2_600_00, 4);
        home.Move("Joint everyday", "Alex everyday", 150_00, 17);
        home.Move("Alex everyday", "Alex savings", 1_100_00, 4);
        home.Move("Alex savings", "Alex everyday", 400_00, 19);
        home.Move("Alex everyday", "Car fund", 650_00, 5);
        home.Move("Alex everyday", "Bills holding", 900_00, 5);
        home.Move("Bills holding", "Emergency fund", 850_00, 6);
        home.Move("Joint everyday", "Home loan", 2_750_00, 7);
        home.Line("Home loan", -8_00, "Bank fees", 28);
        home.Move("Joint everyday", "Rewards card", 1_980_00, 20);
        home.Move("Joint everyday", "Spare pot", 200_00, 8);
        home.Move("Spare pot", "Joint everyday", 200_00, 21);
        home.Line("Alex everyday", -720_00, "Personal", 12);
        home.Line("Joint everyday", -610_00, "Utilities", 14);
        home.Line("Rewards card", -1_120_00, "Food", 15);
        home.Line("Rewards card", -380_00, "Transport", 16);
        home.Line("Rewards card", -290_00, "Fun", 22);
        return home;
    }

    /// <summary>Twelve accounts, two pays, two circles, and four accounts that money went to and came back from.</summary>
    public static InventedFlow Busy()
    {
        var home = new InventedFlow();
        foreach (var (name, kind, before) in new[]
        {
            ("Alex everyday", AccountKind.Transaction, 1_620_00L), ("Sam everyday", AccountKind.Transaction, 890_00L), ("Joint everyday", AccountKind.Transaction, 4_100_00L), ("Rewards card", AccountKind.CreditCard, -1_900_00L),
            ("Bills holding", AccountKind.Savings, 2_310_00L), ("Loan holding", AccountKind.Savings, 50_00L), ("Rainy day", AccountKind.Savings, 8_000_00L), ("Holidays", AccountKind.Savings, 1_200_00L), ("Car pot", AccountKind.Savings, 410_00L),
            ("Alex savings", AccountKind.Savings, 5_500_00L), ("Home loan", AccountKind.Mortgage, -412_000_00L), ("Car loan", AccountKind.CarLoan, -14_200_00L),
        }) home.Add(name, kind, before);
        home.Line("Alex everyday", 6_003_34, "Salary", 3, income: true);
        home.Line("Sam everyday", 4_901_54, "Salary", 5, income: true);
        home.Line("Joint everyday", 2_239_81, "Rent received", 2, income: true);
        home.Move("Alex everyday", "Joint everyday", 4_200_00, 4);
        home.Move("Sam everyday", "Joint everyday", 3_600_00, 6);
        home.Move("Joint everyday", "Sam everyday", 350_00, 16);
        home.Move("Alex everyday", "Alex savings", 2_500_00, 4);
        home.Move("Alex savings", "Alex everyday", 2_350_00, 14);
        home.Move("Alex everyday", "Car pot", 650_00, 15);
        home.Move("Car pot", "Car loan", 600_00, 20);
        home.Move("Joint everyday", "Loan holding", 3_300_00, 7);
        home.Move("Loan holding", "Home loan", 3_300_00, 8);
        home.Move("Joint everyday", "Bills holding", 1_900_00, 7);
        home.Move("Bills holding", "Rainy day", 300_00, 9);
        home.Move("Rainy day", "Joint everyday", 800_00, 17);
        home.Move("Joint everyday", "Rainy day", 600_00, 8);
        home.Move("Joint everyday", "Holidays", 450_00, 8);
        home.Move("Holidays", "Joint everyday", 450_00, 23);
        home.Move("Joint everyday", "Rewards card", 2_800_00, 21);
        home.Move("Rewards card", "Joint everyday", 120_00, 24);
        home.Line("Bills holding", -1_416_20, "Home", 12);
        home.Line("Alex everyday", -710_00, "Personal", 13);
        home.Line("Sam everyday", -960_00, "Personal", 13);
        home.Line("Rewards card", -1_650_00, "Food", 14);
        home.Line("Rewards card", 45_50, "Food", 15);
        foreach (var (group, cents) in new[] { ("Transport", 420_00L), ("Health", 210_00L), ("Fun", 330_00L), ("Gifts", 90_00L) }) home.Line("Rewards card", -cents, group, 18);
        return home;
    }

    /// <summary>Anything at all: up to sixteen accounts, money any way between them, from a cent to millions.</summary>
    public static InventedFlow Any(int seed, out string follow)
    {
        var random = new Random(seed);
        var home = new InventedFlow();
        var names = Enumerable.Range(1, random.Next(2, 17)).Select(i => $"Account {i} {new[] { "", "for the household", "Supercalifragilisticexpialidocious", "that pays for the boat and its mooring" }[random.Next(4)]}".Trim()).ToList();
        foreach (var name in names) home.Add(name, random.Next(5) == 0 ? AccountKind.Mortgage : random.Next(5) == 0 ? AccountKind.CreditCard : AccountKind.Savings, valued: name != names[0] && random.Next(9) == 0);
        var most = random.Next(1, 8);
        foreach (var one in names)
        {
            foreach (var other in names) if (one != other && random.Next(names.Count) < 2) home.Move(one, other, Cents(), random.Next(1, 29));
            if (home.Of(one).Valued) continue;
            if (one == names[0] || random.Next(4) == 0) home.Line(one, Cents(), $"Income {random.Next(8)}", random.Next(1, 29), income: true);
            for (var group = 0; group < 9; group++)
            {
                if (random.Next(5) == 0) home.Line(one, -Cents(), $"Group {group}", random.Next(1, 29));
                if (random.Next(20) == 0) home.Line(one, Cents(), $"Group {group}", random.Next(1, 29));
            }
        }

        // One from an account to itself, which goes nowhere.
        if (seed % 10 == 0) home.lines.Add(new(home.Of(names[0]).Id, On(3), -50_00, Pair: (home.Of(names[0]).Id, On(3))));
        follow = names[random.Next(names.Count)];
        return home;

        long Cents() => (long)Math.Pow(10, random.NextDouble() * most) + 1;
    }
}
