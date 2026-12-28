using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Charts;

namespace Prospera.UnitTests.Flows;

public sealed partial class FlowPictureTests
{
    private readonly GetFlowResponse flow = new() { Period = FlowPeriod.Month, From = Day(1), To = Day(30) };
    private readonly Dictionary<string, FlowEnd> accounts = [];

    /// <summary>What the owner described: pay lands, goes to three holding accounts, and on to two loans and four kinds of saving.</summary>
    private void Described()
    {
        foreach (var name in new[] { "Sam everyday", "Aubrey everyday", "Joint everyday", "Rewards card" }) Add(name, AccountKind.Transaction);
        foreach (var name in new[] { "Loan holding", "Bills holding", "Savings holding", "Rainy day", "Holidays", "New car", "Christmas" }) Add(name, AccountKind.Savings);
        Add("Home loan", AccountKind.Mortgage);
        Add("Car loan", AccountKind.CarLoan);
        In("Salary", "Sam everyday", 6_003_34);
        In("Salary", "Aubrey everyday", 6_901_54);
        In("Rent received", "Joint everyday", 2_239_81);
        Move("Sam everyday", "Joint everyday", 4_200_00);
        Move("Aubrey everyday", "Joint everyday", 4_600_00);
        Move("Joint everyday", "Loan holding", 3_900_00);
        Move("Joint everyday", "Bills holding", 1_900_00);
        Move("Joint everyday", "Savings holding", 1_500_00);
        Move("Joint everyday", "Rewards card", 2_800_00);
        Move("Loan holding", "Home loan", 3_300_00);
        Move("Loan holding", "Car loan", 600_00);
        Move("Savings holding", "Rainy day", 600_00);
        Move("Savings holding", "Holidays", 400_00);
        Move("Savings holding", "New car", 300_00);
        Move("Savings holding", "Christmas", 100_00);
        Out("Bills holding", "Home", 2_416_20);
        Out("Sam everyday", "Personal", 1_010_00);
        Out("Aubrey everyday", "Personal", 1_260_00);
        foreach (var (group, cents) in new[] { ("Food", 1_650_00), ("Transport", 420_00), ("Health", 210_00), ("Fun", 330_00), ("Gifts", 90_00) }) Out("Rewards card", group, cents);
        Out("Joint everyday", "Home", 133_99);
    }

    [Fact]
    public void Every_box_is_level_and_every_band_leaving_one_says_its_amount()
    {
        Described();
        var picture = FlowPicture.Of(flow)!;

        Assert.Empty(picture.Notes);
        Assert.True(new HashSet<string>(["Sam everyday", "Aubrey everyday", "Joint everyday", "Rewards card", "Loan holding", "Bills holding", "Savings holding"]).SetEquals(NamesOf(FlowSide.Box)), string.Join(", ", NamesOf(FlowSide.Box)));
        Assert.True(new HashSet<string>(["Rainy day", "Holidays", "New car", "Christmas", "Home loan", "Car loan", "Home", "Personal", "Food", "Transport", "Health", "Fun", "Gifts"]).SetEquals(NamesOf(FlowSide.Ending)), string.Join(", ", NamesOf(FlowSide.Ending)));
        // Its figures by hand: 11,039.81 in, less 10,100.00 to four accounts and 133.99 spent.
        Assert.Equal(["In $11,039.81", "Out $10,233.99", "Left $805.82"], Box("Joint everyday").Amounts);
        Assert.Equal(["In $1,900.00", "Out $2,416.20", "Drew $516.20"], Box("Bills holding").Amounts);
        Assert.Equal("All of it went on", Box("Loan holding").Amounts[2]);
        // In three columns, each after the one before.
        Assert.True(Box("Sam everyday").X < Box("Joint everyday").X && Box("Joint everyday").X < Box("Bills holding").X);

        foreach (var column in picture.Nodes.GroupBy(n => n.X))
        {
            var inOrder = column.OrderBy(n => n.Y).ToList();
            Assert.All(inOrder, n => Assert.InRange(n.Y, -0.01, picture.Height - n.Height + 0.01));
            // Its money is about the middle, so no column hangs in a corner.
            Assert.InRange(picture.Height / 2, inOrder[0].Y, inOrder[^1].Y + inOrder[^1].Height);
            Assert.All(inOrder.Zip(inOrder.Skip(1)), p => Assert.True(p.First.Y + p.First.Height + 10 < p.Second.Y, $"{p.First.Title} runs into {p.Second.Title}"));
        }

        Assert.All(picture.Bands, b => Assert.InRange(b.Thickness, 2, picture.Height));
        Assert.All(picture.Bands.Where(b => b.Kind is BandKind.Between or BandKind.Out), b => Assert.StartsWith("$", b.Label, StringComparison.Ordinal));
        foreach (var labels in picture.Bands.Where(b => b.Label.Length > 0).GroupBy(b => b.LabelX))
        {
            var inOrder = labels.Select(b => b.LabelY).Order().ToList();
            Assert.All(inOrder.Zip(inOrder.Skip(1)), p => Assert.True(p.Second - p.First >= 14, "Two amounts are written over each other."));
        }

        Assert.Contains(picture.Bands, b => b.Title == "Joint everyday to Loan holding: $3,900.00, 1 transfer, 28 Nov");
        Assert.Contains(picture.Bands, b => b is { Kind: BandKind.Balance, Title: "From Bills holding's balance: $516.20, more went out than came in" });

        IEnumerable<string> NamesOf(FlowSide side) => picture.Nodes.Where(n => n.Side == side).Select(n => string.Join(' ', n.Lines));
        FlowNode Box(string name) => picture.Nodes.Single(n => n.Side == FlowSide.Box && string.Join(' ', n.Lines) == name);
    }

    [Fact]
    public void What_went_both_ways_is_drawn_as_the_difference_and_says_so()
    {
        Add("A", AccountKind.Transaction);
        Add("B", AccountKind.Savings);
        In("Salary", "A", 1_000_00);
        Move("A", "B", 500_00, oneWay: 300_00);
        Move("B", "A", 200_00, oneWay: 0);

        var picture = FlowPicture.Of(flow)!;

        Assert.Contains(picture.Bands, b => b.Label == "$300.00" && b.Title == "A to B: $300.00, $500.00 there and $200.00 back, 1 transfer, 28 Nov");
        Assert.Equal(1, picture.Bands.Count(b => b.Kind == BandKind.Between));
    }

    [Fact]
    public void The_smallest_of_too_many_accounts_are_one_that_is_level_too()
    {
        Add("Hub", AccountKind.Transaction);
        In("Salary", "Hub", 100_000_00);
        for (var i = 1; i <= 15; i++)
        {
            Add($"Pot {i:00}", AccountKind.Savings);
            Move("Hub", $"Pot {i:00}", i * 100_00);
            Out($"Pot {i:00}", "Bills", i * 90_00);
        }

        // From one of the small to a large one and from that to another small one: together they are a loop that no account is in.
        Move("Pot 01", "Pot 15", 40_00);
        Move("Pot 15", "Pot 02", 30_00);

        var picture = FlowPicture.Of(flow)!;

        Assert.Equal(FlowPicture.MostBoxes, picture.Nodes.Count(n => n.Side == FlowSide.Box));
        var rest = picture.Nodes.Single(n => n.Title.StartsWith("5 other accounts", StringComparison.Ordinal));
        // 100 + 200 + 300 + 400 + 500 in from the hub, and 90% of it out and 10 more to the largest pot, once the loop is off.
        Assert.Equal(["In $1,500.00", "Out $1,360.00", "Left $140.00"], rest.Amounts);
        Assert.Contains("5 accounts", Assert.Single(picture.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public void The_route_puts_each_account_after_all_that_paid_into_it_and_says_what_it_passed_on()
    {
        Described();

        var route = FlowRoute.Of(flow);

        Assert.Equal(
            ["0 Sam everyday", "0 Aubrey everyday", "1 Joint everyday", "2 Loan holding", "3 Home loan", "3 Car loan", "2 Rewards card", "2 Bills holding", "2 Savings holding",
                "3 Rainy day", "3 Holidays", "3 New car", "3 Christmas"],
            route.Select(l => $"{l.Depth} {l.Account.Name}"));
        var joint = route.Single(l => l.Account.Name == "Joint everyday");
        // By hand: 3,900 + 1,900 + 1,500 + 2,800 went on to accounts.
        Assert.Equal((11_039_81, 10_100_00, 133_99, 0), (joint.InCents, joint.PassedOnCents, joint.SpentCents, joint.NotSortedCents));
        Assert.Equal("passed on $10,100.00, spent $133.99", FlowRoute.Words(joint));
        Assert.Equal(["Aubrey everyday", "Sam everyday"], joint.From);
        Assert.Equal("passed on", FlowRoute.Words(route.Single(l => l.Account.Name == "Loan holding")));
        Assert.Equal("spent", FlowRoute.Words(route.Single(l => l.Account.Name == "Rewards card")));
        Assert.Equal(["Home loan", "Car loan", "Rainy day", "Holidays", "New car", "Christmas"], route.Where(l => l.OnlyReceived).Select(l => l.Account.Name));
        Assert.Equal("repaid", FlowRoute.Received(route.Single(l => l.Account.Name == "Car loan").Account));
    }

    [Fact]
    public void Nothing_moved_draws_nothing() => Assert.Null(FlowPicture.Of(flow));

    [Fact]
    public async Task The_drawing_passes_the_content_security_policy_and_escapes_names()
    {
        Add("<script>alert(1)</script> \" onload=\"x", AccountKind.Transaction);
        In("Salary", "<script>alert(1)</script> \" onload=\"x", 1_000_00);
        Out("<script>alert(1)</script> \" onload=\"x", "Food", 400_00);

        var html = await Rendering.RenderRawAsync<FlowChart>(new() { ["Picture"] = FlowPicture.Of(flow) });

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
        Assert.DoesNotMatch(Handler(), html);
        Assert.Contains("<title>Salary to &lt;script&gt;", html, StringComparison.Ordinal);
        // Its links are for a mouse; the figures below have the same for a keyboard.
        Assert.Equal(html.Split("<a ").Length, html.Split("tabindex=\"-1\"").Length);
    }

    [Theory]
    [InlineData("Joint everyday", "Joint everyday")]
    [InlineData("Joint everyday account", "Joint everyday|account")]
    [InlineData("Averyveryverylongname", "Averyveryverylong|name")]
    [InlineData("The account that pays for the boat and its mooring", "The account that|pays for the boa…")]
    public void A_long_name_takes_two_lines_at_most(string name, string lines) => Assert.Equal(lines.Split('|'), FlowPicture.Wrap(name, 17));

    [GeneratedRegex("<[^>]*\\son\\w+=")]
    private static partial Regex Handler();

    private static Google.Type.Date Day(int day) => new() { Year = 2026, Month = 11, Day = day };

    /// <summary>What one account is about: who paid it on the left as money that came in, and a card's matched purchases, which no list of the period's would show.</summary>
    [Fact]
    public void One_account_followed_starts_at_it_and_a_card_with_its_purchases_known_leads_to_its_own_line()
    {
        foreach (var name in new[] { "Sam everyday", "Joint everyday" }) Add(name, AccountKind.Transaction);
        Add("Sam card", AccountKind.CreditCard);
        Move(new() { Kind = FlowEndKind.OtherAccount, AccountId = accounts["Sam everyday"].AccountId, Name = "Sam everyday" }, accounts["Joint everyday"], 3_000_00);
        Move("Joint everyday", "Sam card", 100_00);
        Out("Sam card", "Food", 85_00);
        Move(accounts["Sam card"], new() { Kind = FlowEndKind.NotMatched, AccountId = accounts["Sam card"].AccountId, Name = "Sam card" }, 15_00);
        flow.Followed = new() { AccountId = accounts["Joint everyday"].AccountId, AccountIds = { accounts["Joint everyday"].AccountId, accounts["Sam card"].AccountId }, Movements = { flow.Movements } };
        flow.Followed.Cards.Add(new CardOnTheWay { AccountId = accounts["Sam card"].AccountId, PaidCents = 100_00, MatchedCents = 85_00, Exact = true, PaidFor = { flow.Movements[2] } });

        var around = FlowText.Around(flow);
        var picture = FlowPicture.Of(around)!;

        Assert.Equal(["Joint everyday", "Sam card"], around.Accounts.Select(a => a.Name));
        Assert.Equal("Sam everyday", Assert.Single(picture.Nodes, n => n.Side == FlowSide.Source).Lines[0]);
        Assert.Equal(["In $100.00", "Out $100.00", "All of it went on"], picture.Nodes.Single(n => n.Side == FlowSide.Box && n.Lines[0] == "Sam card").Amounts);
        Assert.Equal(FlowPicture.CardLink(accounts["Sam card"].AccountId), picture.Bands.Single(b => b.Title.StartsWith("Sam card to Food", StringComparison.Ordinal)).Href);
        Assert.Contains(picture.Bands, b => b.Title.StartsWith("Sam card to Not said what for: $15.00, 1 card payment", StringComparison.Ordinal));
        Assert.Equal(["Joint everyday", "Sam card"], FlowRoute.Of(around).Select(l => l.Account.Name));
        Assert.StartsWith("The $85.00 paid to it was for Food $85.00.", FlowText.OnTheWay(flow, accounts["Sam card"].AccountId, "Joint everyday").First(), StringComparison.Ordinal);
        Assert.Empty(FlowText.OnTheWay(flow, accounts["Joint everyday"].AccountId, "Joint everyday"));
    }

    /// <summary>$100.00 went to savings, which spent $1,000.00 that was mostly its own.</summary>
    [Fact]
    public void More_that_left_an_account_on_the_way_than_came_in_is_said()
    {
        Followed(("Savings", 100_00, 1_000_00));
        Assert.Equal(["$900.00 more left it than came in, so not all that left it was from Joint everyday."], FlowText.OnTheWay(flow, accounts["Savings"].AccountId, "Joint everyday"));
        flow.Accounts[1].OutCents = 100_00;
        Assert.Empty(FlowText.OnTheWay(flow, accounts["Savings"].AccountId, "Joint everyday"));
    }

    [Fact]
    public void An_account_that_as_much_came_back_from_is_said_not_to_be_followed()
    {
        Followed(("Savings", 100_00, 0));
        Assert.Equal(" Where that went to another of your accounts, it is followed on from there.", FlowText.WentOn(flow));
        Add("Holiday", AccountKind.Savings);
        flow.Followed.Movements.Add(new FlowMovement { From = accounts["Joint everyday"], To = accounts["Holiday"], AmountCents = 50_00, OneWayCents = 0, Count = 1, FirstDate = Day(28), LastDate = Day(28) });
        Assert.Equal(" Where that went to another of your accounts, it is followed on from there, but not into Holiday, because as much came back.", FlowText.WentOn(flow));
        flow.Followed.AccountIds.RemoveAt(1);
        flow.Followed.Movements.RemoveAt(0);
        Assert.Equal(" It isn't followed into Holiday, because as much came back.", FlowText.WentOn(flow));
    }

    /// <summary>The joint account, followed to one other.</summary>
    private void Followed((string Name, long In, long Out) to)
    {
        Add("Joint everyday", AccountKind.Transaction);
        Add(to.Name, AccountKind.Savings);
        (flow.Accounts[1].InCents, flow.Accounts[1].OutCents) = (to.In, to.Out);
        Move("Joint everyday", to.Name, to.In);
        flow.Followed = new() { AccountId = accounts["Joint everyday"].AccountId, AccountIds = { accounts["Joint everyday"].AccountId, accounts[to.Name].AccountId }, Movements = { flow.Movements } };
    }

    private void Add(string name, AccountKind kind)
    {
        accounts[name] = new() { Kind = FlowEndKind.Account, AccountId = Guid.NewGuid().ToString(), Name = name };
        flow.Accounts.Add(new FlowAccount { AccountId = accounts[name].AccountId, Name = name, Kind = kind });
    }

    private void Move(string from, string to, long cents, long? oneWay = null) => Move(accounts[from], accounts[to], cents, oneWay);
    private void In(string category, string to, long cents) => Move(new() { Kind = FlowEndKind.Income, Name = category }, accounts[to], cents);
    private void Out(string from, string group, long cents) => Move(accounts[from], new() { Kind = FlowEndKind.Spending, Name = group }, cents);

    private void Move(FlowEnd from, FlowEnd to, long cents, long? oneWay = null) =>
        flow.Movements.Add(new FlowMovement { From = from, To = to, AmountCents = cents, OneWayCents = oneWay ?? cents, Count = 1, FirstDate = Day(28), LastDate = Day(28) });
}
