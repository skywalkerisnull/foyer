using System.Globalization;
using System.Text.RegularExpressions;
using Foyer;
using Microsoft.AspNetCore.Http;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Flows;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;

namespace Prospera.UnitTests.Flows;

/// <summary>The money flow with what came back drawn beside what went.</summary>
public sealed partial class FlowBothWaysTests
{
    [Fact]
    public void What_went_and_what_came_back_each_have_a_lane_and_a_circle_is_closed()
    {
        var flow = InventedFlow.Small().Flow();
        var picture = FlowPicture.Of(flow, both: true)!;

        Assert.Equal(["Rainy day to Everyday", "My savings to Everyday"], picture.Bands.Where(b => b.IsBack).Select(b => b.Name).OrderByDescending(n => n, StringComparer.Ordinal));
        var (there, back) = (Band("Everyday to My savings"), Band("My savings to Everyday"));
        Assert.Equal("$1,080.00, and $1,000.00 came back, 2 transfers, 1 Dec to 15 Dec", there.Told);
        Assert.Equal("$1,000.00 back, 2 transfers, 9 Dec to 22 Dec", back.Told);
        Assert.Equal(("$1,080.00", "$1,000.00 back"), (there.Label, back.Label));
        Assert.Equal(1_080.0 / 1_000, there.Thickness / back.Thickness, 3);
        Assert.Equal("$400.00 back, 1 transfer, 19 Dec. $400.00 went round Everyday → Holding → Rainy day → Everyday", Band("Rainy day to Everyday").Told);
        // One arrowhead where it arrives, on the right; those of what comes back point left, all the way along.
        Assert.InRange(Assert.Single(there.Arrows).Angle, -45, 45);
        Assert.True(Band("Rainy day to Everyday").Arrows.Count > 5);
        Assert.All(back.Arrows, a => Assert.True(Math.Abs(a.Angle) > 135));
        // As the table has it. A refund is in both figures and in no band.
        Assert.Equal(["In $6,050.00", "Out $5,300.00", "Left $750.00"], Box("Everyday").Amounts);
        Assert.Equal(["$1,080.00 there", "$1,000.00 back", "$80.00 left there"], End("My savings").Amounts);
        Assert.Equal(["$400.00 there", "$400.00 back"], End("Rainy day").Amounts);
        Assert.Equal(["In $1,170.00", "Out $1,170.00", "All of it went on", "$20.00 of both was refunds, drawn as less spent"], Box("Rewards card").Told);
        Assert.Equal("$760.00, $780.00 there and $20.00 back, 1 transaction, 8 Dec", Band("Rewards card to Food").Told);

        // Net, none of it is there.
        var net = FlowPicture.Of(flow)!;
        Assert.DoesNotContain(net.Bands, b => b.IsBack || b.Arrows.Count > 0);
        Assert.DoesNotContain(net.Nodes, n => n.Name == "Rainy day");

        FlowBand Band(string name) => picture.Bands.Single(b => b.Name == name);
        FlowNode Box(string name) => picture.Nodes.Single(n => n.Side == FlowSide.Box && n.Name == name);
        FlowNode End(string name) => picture.Nodes.Single(n => n.Side == FlowSide.Ending && n.Name == name);
    }

    /// <summary>Left to right, wherever money ended is at the far right, and an account it only went through is on the way.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_account_that_money_ended_in_is_at_the_far_right(bool both)
    {
        var home = InventedFlow.Shared();
        var picture = FlowPicture.Of(home.Flow(), both: both)!;
        double At(string name) => picture.Nodes.Single(n => n.Name == name && n.Side != FlowSide.Source).X;
        var (edge, accounts) = (picture.Nodes.Max(n => n.X), picture.Nodes.Where(n => n.Side == FlowSide.Box).Max(n => n.X));

        // Nothing came back from the one, some from the other, and all of it from the last.
        Assert.All(both ? ["Car fund", "Alex savings", "Emergency fund", "Spare pot"] : (string[])["Car fund", "Alex savings", "Emergency fund"], name => Assert.Equal(edge, At(name)));
        // A small fee was paid from the loan, and the card's purchases are further on: the last of the accounts.
        Assert.All(["Home loan", "Rewards card"], name => Assert.Equal(accounts, At(name)));
        // It only passed money on, to an account at the edge, and stays one after who paid it.
        Assert.True(At("Alex everyday") < At("Bills holding") && At("Bills holding") < accounts);
        // These paid each other: one is after the other, and neither is an end.
        Assert.True(At("Alex everyday") < At("Joint everyday") && At("Joint everyday") < accounts);
        if (both) Balances(home.Flow(), picture);
        CanBeRead(picture, narrow: false);
    }

    /// <summary>At an end nothing would say that it came from the balance.</summary>
    [Fact]
    public void An_account_that_more_went_back_from_than_came_in_keeps_its_box()
    {
        var home = InventedFlow.Small();
        home.Move("Joint account", "My savings", 200_00, 6);
        home.Move("My savings", "Everyday", 900_00, 7);
        var picture = FlowPicture.Of(home.Flow(), both: true)!;

        Assert.Equal("Drew $620.00", picture.Nodes.Single(n => n.Name == "My savings").Amounts[^1]);
        Balances(home.Flow(), picture);
    }

    /// <summary>What goes back is said by the box it leaves, and the way back that passes other rows is at the edge.</summary>
    [Fact]
    public void On_a_phone_the_way_back_is_at_the_outer_edge()
    {
        var picture = FlowPicture.Narrow(InventedFlow.Small().Flow(), both: true)!;

        Assert.Equal(FlowPicture.NarrowWidth, picture.Width);
        var back = picture.Bands.Single(b => b.Name == "Rainy day to Everyday");
        var everyday = picture.Nodes.Single(n => n.Name == "Everyday");
        foreach (var row in picture.Nodes.GroupBy(n => n.Y).Where(r => r.Key > everyday.Y && r.Key < picture.Nodes.Single(n => n.Name == "Rainy day").Y))
        {
            var passes = Places(back.Path).Where(p => p.Y >= row.Key && p.Y <= row.Key + row.First().Height).Select(p => p.X).ToList();
            Assert.True(row.All(n => passes.All(x => x > n.X + n.Width)) || row.All(n => passes.All(x => x < n.X)), "It passes between two boxes.");
        }

        Assert.Equal(["In $900.00", "Out $900.00"], picture.Nodes.Single(n => n.Name == "Holding").Amounts);
        Assert.Equal(["In $1,080.00", "$1,000.00 back"], picture.Nodes.Single(n => n.Name == "My savings").Amounts);
    }

    /// <summary>
    /// The rule, over invented households of every shape: all of it or one account's, wide and narrow. What each box says is its account's own
    /// row, what is there less what is back is the net picture's, and nothing is written over anything else.
    /// </summary>
    [Fact]
    public void Whatever_moved_every_account_balances_and_every_amount_can_be_read()
    {
        var (backs, circles, gathered, followedBack, said) = (0, 0, 0, 0, 0);
        var fourInARow = 0;
        var netInARow = new int[20];
        for (var seed = 1; seed <= 200; seed++)
        {
            var home = InventedFlow.Any(seed, out var follow);
            foreach (var flow in new[] { home.Flow(), FlowText.Around(home.Flow(follow)) })
            {
                // Net is from left to right wherever there are 44rem, and up to three in a row fit a card of 58 whole.
                if (FlowPicture.Of(flow) is { } net)
                {
                    Assert.True(net is { ShownFrom: 44, Least: { } least } && least * 16 / net.Width * 12 >= 11, $"With seed {seed}, net is {net.Width:0} wide.");
                    var inNet = net.Nodes.Where(n => n.Side == FlowSide.Box).ToList();
                    if (inNet.Select(n => n.X).Distinct().Count() <= 3) Assert.True(net.Least == 58, $"With seed {seed}, net is {net.Width:0} wide.");
                    netInARow[inNet.Select(n => n.X).Distinct().Count()]++;
                }

                foreach (var narrow in new[] { false, true })
                {
                    try
                    {
                        if ((narrow ? FlowPicture.Narrow(flow, both: true) : FlowPicture.Of(flow, both: true)) is not { } picture) continue;
                        Balances(flow, picture);
                        CanBeRead(picture, narrow);
                        // Up to four accounts one after another fit a page 1280 across, unless one had $100,000.00 or more through it.
                        if (!narrow && picture.Nodes.Where(n => n.Side == FlowSide.Box).Select(n => n.X).Distinct().Count() is var inARow and <= 4 && picture.Nodes.All(n => n.Told.All(t => Cents(t.Contains('$', StringComparison.Ordinal) ? t : "$0.00") < 100_000_00)))
                        {
                            Assert.True(picture.ShownFrom is not null, $"It is {picture.Width:0} wide, with {inARow} in a row.");
                            if (inARow == 4) fourInARow++;
                        }

                        backs += picture.Bands.Count(b => b.IsBack);
                        circles += picture.Bands.Count(b => b.Told.Contains("went round", StringComparison.Ordinal));
                        gathered += picture.Bands.Count(b => b.IsBack && b.Told.Contains(" any of the ", StringComparison.Ordinal));
                        if (flow.Followed is not null) followedBack += picture.Bands.Count(b => b.IsBack);
                        if (narrow) said += picture.Nodes.Count(n => n.Side == FlowSide.Box && n.Amounts.Count == 3);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException($"With seed {seed}, {(flow.Followed is null ? "all" : "one account")}, {(narrow ? "narrow" : "wide")}: {e.Message}", e);
                    }
                }
            }
        }

        // The rule was tried on every shape it is about.
        Assert.True(netInARow[3] > 10 && netInARow[4] > 5, string.Join(", ", netInARow));
        Assert.True(fourInARow > 10, $"{fourInARow}");
        Assert.All([backs, circles, gathered, followedBack, said], n => Assert.True(n > 50, $"{backs}, {circles}, {gathered}, {followedBack}, {said}"));
    }

    private static void Balances(GetFlowResponse flow, FlowPicture picture)
    {
        foreach (var box in picture.Nodes.Where(n => n.Side == FlowSide.Box))
        {
            var moved = (In: Cents(box.Told[0]), Out: Cents(box.Told[1]));
            // Itself in the table, but for one from an account to itself, which has gone nowhere.
            if (flow.Accounts.SingleOrDefault(a => a.Name == box.Name) is { } account)
            {
                var toItself = flow.Movements.Where(m => m.From.Equals(m.To) && m.To.AccountId == account.AccountId).Sum(m => m.AmountCents);
                Assert.Equal((account.InCents - toItself, account.OutCents - toItself), moved);
            }

            // Its bands are what it says, but for refunds, which are in both.
            var refunds = box.Told.SingleOrDefault(t => t.Contains("refunds", StringComparison.Ordinal)) is { } told ? Cents(told.Split(' ')[0]) : 0;
            var bands = picture.Bands.Where(b => b.Kind != BandKind.Balance).ToList();
            Assert.Equal(moved.In - refunds, bands.Where(b => b.Name.EndsWith(" to " + box.Name, StringComparison.Ordinal)).Sum(Cents0));
            Assert.Equal(moved.Out - refunds, bands.Where(b => b.Name.StartsWith(box.Name + " to ", StringComparison.Ordinal)).Sum(Cents0));
            Assert.Equal(Math.Abs(moved.In - moved.Out), picture.Bands.Where(b => b.Kind == BandKind.Balance && (b.Name == $"Left in {box.Name}" || b.Name == $"From {box.Name}'s balance")).Sum(Cents0));
        }

        if (picture.Notes.Count > 0 || picture.Nodes.Any(n => n.Name.Contains(" other ", StringComparison.Ordinal))) return;
        // Each pair: there less back is what the net picture has, with the circles they are in.
        foreach (var pair in flow.Movements.Where(m => Kept(m.From) && Kept(m.To) && m.From.AccountId != m.To.AccountId).Select(m => string.CompareOrdinal(m.From.Name, m.To.Name) < 0 ? (One: m.From.Name, Other: m.To.Name) : (One: m.To.Name, Other: m.From.Name)).Distinct())
        {
            long Drawn(string from, string to) => picture.Bands.Where(b => b.Name == $"{from} to {to}").Sum(Cents0);
            long Net(string from, string to) => flow.Movements.Where(m => m.From.Name == from && m.To.Name == to && Kept(m.From) && Kept(m.To)).Sum(m => m.OneWayCents);
            long Moved(string from, string to) => flow.Movements.Where(m => m.From.Name == from && m.To.Name == to && Kept(m.From) && Kept(m.To)).Sum(m => m.AmountCents);
            Assert.Equal((Moved(pair.One, pair.Other), Moved(pair.Other, pair.One)), (Drawn(pair.One, pair.Other), Drawn(pair.Other, pair.One)));
            if (flow.Followed is not null) continue;
            var circles = flow.Loops.Where(l => l.AccountIds.Count > 2).Sum(l => l.AmountCents * l.AccountIds.Zip(l.AccountIds.Skip(1).Append(l.AccountIds[0])).Sum(s => (NameOf(s.First), NameOf(s.Second)) == pair ? 1 : (NameOf(s.Second), NameOf(s.First)) == pair ? -1 : 0));
            Assert.Equal(Net(pair.One, pair.Other) - Net(pair.Other, pair.One) + circles, Drawn(pair.One, pair.Other) - Drawn(pair.Other, pair.One));
        }

        string NameOf(string id) => flow.Movements.SelectMany(m => new[] { m.From, m.To }).First(e => e.AccountId == id).Name;
        static bool Kept(FlowEnd end) => end.Kind is FlowEndKind.Account or FlowEndKind.OtherAccount or FlowEndKind.ValuedAccount;
        static long Cents0(FlowBand band) => Cents(band.Told);
    }

    private static void CanBeRead(FlowPicture picture, bool narrow)
    {
        // However much went round, it is no taller than what twelve accounts and their endings take.
        Assert.InRange(picture.Height, 1, narrow ? 2_400 : 2_000);
        if (narrow)
        {
            Assert.Equal(FlowPicture.NarrowWidth, picture.Width);
            // At 360 across it is shown 297 wide, and its letters are 13 high.
            Assert.True(297 / picture.Width * 13 >= 12);
        }
        else
        {
            // The least of its letters is 12 high. With ways back it is only shown where it isn't drawn smaller, and one that no page has room for never is.
            // With none it is shown wherever there are 44rem, as it always was, and its letters are 11 high at least.
            if (!picture.Bands.Any(b => b.IsBack))
            {
                Assert.Equal(44, picture.ShownFrom);
                Assert.True(Math.Max(44, picture.Least!.Value) * 16 / picture.Width * 12 >= 11, $"Its letters are {picture.Least * 16 / picture.Width * 12:0.0} high.");
            }
            else if (picture.ShownFrom is { } from) Assert.True(from * 16 / picture.Width * 12 >= 12, $"Its letters are {from * 16 / picture.Width * 12:0.0} high.");
            else Assert.True(picture.Width > FlowPicture.Widest);
            foreach (var box in picture.Nodes.Where(n => n.Side == FlowSide.Box)) Assert.All(box.Amounts.Where(a => a.Contains('$', StringComparison.Ordinal)), a => Assert.True(9 + (a.Length * 7) <= box.Width + 9, $"{a} is wider than {box.Name}."));
        }

        Assert.All(picture.Bands, b => Assert.InRange(b.Thickness, 2, 331));
        Assert.All(picture.Bands.Where(b => b.IsBack), b => Assert.NotEmpty(b.Arrows));
        foreach (var node in picture.Nodes)
        {
            Assert.True(node.X >= -0.1 && node.Y >= -0.1 && node.X + node.Width <= picture.Width + 0.1 && node.Y + node.Height <= picture.Height + 0.1, $"{node.Title} is outside the picture.");
            Assert.All(picture.Nodes.Where(n => n != node), other => Assert.False(node.X < other.X + other.Width - 0.1 && other.X < node.X + node.Width - 0.1 && node.Y < other.Y + other.Height - 0.1 && other.Y < node.Y + node.Height - 0.1, $"{node.Title} is over {other.Title}."));
        }

        foreach (var band in picture.Bands.Where(b => b.Kind != BandKind.Balance))
        {
            var half = band.IsFilled ? 0 : band.Thickness / 2;
            Assert.All(Places(band.Path), p => Assert.True(p.X >= -0.1 && p.Y >= -0.1 && p.X <= picture.Width + 0.1 && p.Y <= picture.Height + 0.1, $"{band.Title} goes outside the picture."));
            Assert.All(picture.Nodes.Where(n => !band.Name.StartsWith(n.Name + " to ", StringComparison.Ordinal) && !band.Name.EndsWith(" to " + n.Name, StringComparison.Ordinal)), node =>
                Assert.DoesNotContain(Places(band.Path), p => narrow ? p.X + half > node.X + 0.1 && p.X - half < node.X + node.Width - 0.1 && p.Y > node.Y && p.Y < node.Y + node.Height : p.Y + half > node.Y + 0.1 && p.Y - half < node.Y + node.Height - 0.1 && p.X > node.X && p.X < node.X + node.Width));
        }

        // An amount is 12 high, and none of its letters is wider than this. It is a picture's own measure, so it holds at every width of the page.
        var labels = picture.Bands.Where(b => b.Label.Length > 0).Select(b =>
        {
            var wide = b.Label.Length * 6.5;
            return (b.Title, Left: b.LabelX - (b.LabelAnchor == "end" ? wide : 0), Wide: wide, b.LabelY);
        }).ToList();
        for (var i = 0; i < labels.Count; i++)
        {
            var one = labels[i];
            Assert.True(one.Left >= 0 && one.Left + one.Wide <= picture.Width, $"The amount of {one.Title} is cut off.");
            foreach (var other in labels.Skip(i + 1)) Assert.False(Math.Abs(one.LabelY - other.LabelY) < 13 && one.Left < other.Left + other.Wide && other.Left < one.Left + one.Wide, $"The amounts of {one.Title} and {other.Title} are over each other.");
            foreach (var node in picture.Nodes) Assert.False(one.Left < node.X + node.Width && node.X < one.Left + one.Wide && one.LabelY + 5 > node.Y && one.LabelY - 5 < node.Y + node.Height, $"The amount of {one.Title} is over {node.Name}.");
        }
    }

    /// <summary>What went round a thousand times over is drawn as thick as the largest column allows, and the pay is still there.</summary>
    [Fact]
    public void A_very_large_circular_sum_is_drawn_no_taller()
    {
        var home = InventedFlow.Small();
        var usual = FlowPicture.Of(home.Flow(), both: true)!.Height;
        home.Move("Everyday", "My savings", 5_000_000_00, 2);
        home.Move("My savings", "Everyday", 5_000_000_00, 3);

        var flow = home.Flow();
        Assert.InRange(FlowPicture.Of(flow, both: true)!.Height, 330, usual + 220);
        var narrow = FlowPicture.Narrow(flow, both: true)!;
        CanBeRead(narrow, narrow: true);
        Assert.Contains(narrow.Nodes, n => n.Name == "Salary");
    }

    [Fact]
    public void Accounts_drawn_as_one_have_all_that_went_to_any_of_them_and_all_that_came_from_any()
    {
        var home = new InventedFlow();
        home.Add("Hub", AccountKind.Transaction);
        home.Line("Hub", 100_000_00, "Salary", 1, income: true);
        for (var i = 1; i <= 15; i++)
        {
            home.Add($"Pot {i:00}");
            home.Move("Hub", $"Pot {i:00}", i * 100_00, 2);
            home.Move($"Pot {i:00}", "Hub", i * 40_00, 3);
        }

        home.Move("Pot 01", "Pot 02", 7_00, 4);
        var picture = FlowPicture.Of(home.Flow(), both: true)!;

        // By hand: pots 1 to 5 got $1,500.00 and sent back $600.00.
        var rest = picture.Nodes.Single(n => n.Name == "5 other accounts");
        Assert.Equal(["In $1,500.00", "Out $600.00", "Left $900.00", "Without $7.00 that moved among them"], rest.Told);
        Assert.Equal("$1,500.00, and $600.00 came back, 5 transfers, 2 Dec. All that went to any of the 5 other accounts", picture.Bands.Single(b => b.Name == "Hub to 5 other accounts").Told);
        Assert.Equal("$600.00 back, 5 transfers, 3 Dec. All that any of the 5 other accounts sent there", picture.Bands.Single(b => b.Name == "5 other accounts to Hub").Told);
        Assert.Equal("The 5 accounts with the least moving through them are drawn as one, without what moved among them. Each has its own figures below.", Assert.Single(picture.Notes));
    }

    /// <summary>An account that isn't on the way has only what passed between it and those that are, so it is no box with a balance.</summary>
    [Fact]
    public void One_account_followed_has_its_own_ways_back()
    {
        var around = FlowText.Around(InventedFlow.Small().Flow("Everyday"));
        var picture = FlowPicture.Of(around, both: true)!;

        Assert.Equal(["Everyday", "Holding", "Joint account", "Rewards card"], picture.Nodes.Where(n => n.Side == FlowSide.Box).Select(n => n.Name).Order(StringComparer.Ordinal));
        var rainy = picture.Nodes.Single(n => n.Name == "Rainy day");
        Assert.Equal((FlowSide.Ending, "$400.00 there", "$400.00 back"), (rainy.Side, rainy.Amounts[0], rainy.Amounts[1]));
        // It is an end too, but one on the way, whose balance is known.
        var savings = picture.Nodes.Single(n => n.Name == "My savings");
        Assert.Equal((FlowSide.Ending, "$80.00 left there"), (savings.Side, savings.Amounts[^1]));
        Assert.DoesNotContain(rainy.Amounts, a => a.Contains("left", StringComparison.Ordinal));
        Assert.Contains(picture.Bands, b => b is { IsBack: true, Name: "Rainy day to Everyday" });

        // Who paid it, and got some back.
        picture = FlowPicture.Of(FlowText.Around(InventedFlow.Small().Flow("My savings")), both: true)!;
        var everyday = picture.Nodes.Single(n => n.Name == "Everyday");
        Assert.Equal((FlowSide.Source, "$1,080.00", "$1,000.00 went back"), (everyday.Side, everyday.Amounts[0], everyday.Amounts[1]));
        Assert.Equal("My savings to Everyday", picture.Bands.Single(b => b.IsBack).Name);
    }

    [Fact]
    public void A_box_that_sends_back_to_two_says_how_much_to_each()
    {
        var home = InventedFlow.Small();
        home.Move("My savings", "Joint account", 50_00, 25);
        home.Move("Joint account", "My savings", 70_00, 24);

        Assert.Equal(["In $1,150.00", "$1,000.00 back", "$50.00 back"], Savings());
        home.Move("Rewards card", "My savings", 90_00, 24);
        home.Move("My savings", "Rewards card", 30_00, 25);
        Assert.Equal(["In $1,240.00", "$1,080.00 back"], Savings());

        IReadOnlyList<string> Savings() => FlowPicture.Narrow(home.Flow(), both: true)!.Nodes.Single(n => n.Name == "My savings").Amounts;
    }

    [Fact]
    public void What_goes_from_an_account_to_itself_goes_nowhere()
    {
        var home = new InventedFlow();
        var id = home.Add("Everyday");
        home.Line("Everyday", 100_00, "Salary", 1, income: true);
        home.Move("Everyday", "Everyday", 30_00, 2);
        var flow = home.Flow();

        Assert.Empty(flow.Loops);
        Assert.DoesNotContain(flow.Movements, m => m.From.AccountId == $"{id}" && m.OneWayCents != 0);
        Assert.All(new[] { false, true }, both => Assert.Equal(["Salary to Everyday"], FlowPicture.Of(flow, both: both)!.Bands.Where(b => b.Kind != BandKind.Balance).Select(b => b.Name)));

        home = new();
        home.Add("Everyday");
        home.Move("Everyday", "Everyday", 30_00, 2);
        Assert.Null(FlowPicture.Of(home.Flow(), both: true));
        Assert.Null(FlowPicture.Narrow(home.Flow(), both: true));
    }

    /// <summary>It is a person's or a screen's, never the home's, and net until somebody chooses.</summary>
    [Fact, Setting("prospera.flow_ways")]
    public void The_switch_is_remembered_on_the_screen_and_then_as_the_persons_own()
    {
        var context = new DefaultHttpContext();
        Assert.False(FlowDrawn.IsBoth(new Chosen(), context));
        var theirs = new Chosen().With(ProsperaSettings.FlowWays, "both");
        Assert.True(FlowDrawn.IsBoth(theirs, context));

        FlowDrawn.Save(context, "nonsense");
        FlowDrawn.Save(context, null);
        Assert.Equal("", context.Response.Headers.SetCookie.ToString());
        FlowDrawn.Save(context, "net");
        var kept = context.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("prospera.flow-ways=net;", kept, StringComparison.Ordinal);
        context.Request.Headers.Cookie = kept.Split(';')[0];
        Assert.False(FlowDrawn.IsBoth(theirs, context));

        Assert.Equal((SettingLevel.Person, SettingLevel.Device), (ProsperaSettings.FlowWays.Highest, ProsperaSettings.FlowWays.Lowest));
        Assert.Throws<InvalidOperationException>(() => Usual.Home.Get(ProsperaSettings.FlowWays));
    }

    /// <summary>The page itself. The words of each account say there and back whichever way it is drawn.</summary>
    [Fact]
    public async Task The_page_has_the_switch_and_its_words_say_there_and_back_either_way()
    {
        var home = InventedFlow.Small();
        foreach (var (cookie, isBoth) in new[] { ("", false), ("prospera.flow-ways=both", true) })
        {
            var html = await DrawAsync(home, "?period=28-days", "small-" + (isBoth ? "both" : "net"), cookie);

            Assert.Contains("action=\"/prospera/flow/ways?period=28-days\"", html);
            Assert.Matches($"value=\"{(isBoth ? "both" : "net")}\" aria-current=\"true\"", html);
            Assert.Single(Regex.Matches(html, "name=\"ways\" value=\"(net|both)\" aria-current"));
            Assert.Single(Regex.Matches(html, "id=\"flow-ways\""));
            Assert.Equal(isBoth, html.Contains("class=\"flow-back\"", StringComparison.Ordinal));
            Assert.Equal(isBoth, html.Contains(">Came back<", StringComparison.Ordinal));
            Assert.Equal(!isBoth, html.Contains("The picture leaves out the $1,400.00 that went round. <button class=\"in-words tap tap--after\" type=\"submit\" form=\"flow-ways\" name=\"ways\" value=\"both\">Both ways</button> shows it.", StringComparison.Ordinal));
            Assert.Contains("Went round and came back: $400.00, Everyday → Holding → Rainy day → Everyday.", html);
            Assert.Contains("2 transfers, 1 Dec to 15 Dec; $1,000.00 came back", html);
            Assert.Contains("2 transfers, 1 Dec to 15 Dec; $1,000.00 went the other way", html);
            Assert.Contains("left there, $1,000.00 went round and came back", html);
            Assert.Contains(">$400.00 went round and came back<", html);
        }
    }

    [Theory]
    [InlineData("small", "")]
    [InlineData("shared", "")]
    [InlineData("busy", "")]
    [InlineData("busy", "Joint everyday")]
    public async Task Every_way_to_look_at_it_can_be_drawn_and_read(string which, string follow)
    {
        var home = which switch { "small" => InventedFlow.Small(), "shared" => InventedFlow.Shared(), _ => InventedFlow.Busy() };
        foreach (var isBoth in new[] { false, true })
        {
            var query = follow.Length == 0 ? "?period=28-days" : $"?period=28-days&account={home.Accounts.Single(a => a.Name == follow).Id}";
            var html = await DrawAsync(home, query, $"{which}{(follow.Length > 0 ? "-one" : "")}-{(isBoth ? "both" : "net")}", isBoth ? "prospera.flow-ways=both" : "", follow);
            Assert.Contains(follow.Length > 0 ? follow + ", " : "Every account balances", html);
            if (!isBoth || which != "busy") continue;
            // Where a box says what went back and not its lane, the lane still tells how often and when, in both drawings.
            var at = html.IndexOf("class=\"flow-narrow\"", StringComparison.Ordinal);
            Assert.Contains("<title>Rainy day to Joint everyday: $800.00 back, 1 transfer, 17 Dec</title>", html[..at]);
            Assert.Contains("data-name=\"Rainy day to Joint everyday\" data-told=\"$800.00 back, 1 transfer, 17 Dec\"", html[at..]);
        }

        foreach (var narrow in new[] { false, true })
        {
            var flow = FlowText.Around(home.Flow(follow.Length > 0 ? follow : null));
            var picture = narrow ? FlowPicture.Narrow(flow, both: true)! : FlowPicture.Of(flow, both: true)!;
            Balances(flow, picture);
            CanBeRead(picture, narrow);
            // Twelve accounts are drawn from left to right on a page 1280 across, whichever way.
            if (!narrow) Assert.All([picture, FlowPicture.Of(flow)!], p => Assert.NotNull(p.ShownFrom));
        }
    }

    [Fact]
    public void Each_width_a_picture_can_ask_for_has_a_rule()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "src/Modules/Prospera/assets/css/app.css"))) folder = folder.Parent;
        var css = File.ReadAllText(Path.Combine(folder.FullName, "src/Modules/Prospera/assets/css/app.css"));
        Assert.All(FlowPicture.ShownFroms, n => Assert.Contains($"@container (min-width: {n}rem) {{ .flow-from-{n} {{ display: block; }} .flow-from-{n} + .flow-narrow {{ display: none; }} }}", css));
        Assert.All(FlowPicture.Leasts, n => Assert.Contains($".chart .flow-least-{n} > svg {{ min-width: {n}rem; }}", css));
        Assert.Equal(FlowPicture.Widest, FlowPicture.ShownFroms[^1] * 16);
    }

    /// <summary>In both ways each of them is in the picture, so there is nothing to explain.</summary>
    [Fact]
    public void Only_the_net_picture_says_what_it_does_not_follow()
    {
        var flow = InventedFlow.Busy().Flow("Joint everyday");
        Assert.Equal(" Where that went to another of your accounts, it is followed on from there, but not into Holidays and Sam everyday, because as much came back.", FlowText.WentOn(flow));
        Assert.Equal(" Where that went to another of your accounts, it is followed on from there.", FlowText.WentOn(flow, both: true));
    }

    /// <summary>What is planned both ways, with a part of it seen. It is looked at as the page is.</summary>
    [Fact]
    public async Task What_is_planned_is_drawn_both_ways_on_the_page()
    {
        var home = InventedFlow.Small();
        foreach (var isBoth in new[] { false, true })
        {
            var html = await DrawAsync(home, "?view=planned&period=28-days", "planned-" + (isBoth ? "both" : "net"), isBoth ? "prospera.flow-ways=both" : "", planned: true);
            Assert.Equal(isBoth, html.Contains("class=\"flow-back", StringComparison.Ordinal));
            Assert.Equal(isBoth, html.Contains("My savings to Everyday: Planned $1,000.00 back", StringComparison.Ordinal));
            Assert.Equal(!isBoth, html.Contains("The picture leaves out the $1,400.00 that goes round.", StringComparison.Ordinal));
        }
    }

    private static Task<string> DrawAsync(InventedFlow home, string query, string look, string cookie, string follow = "", bool planned = false) =>
        PageDrawing.DrawAsync<FlowPage>("/prospera/flow" + query, look, new()
        {
            ["accounts"] = new ListAccountsResponse { Accounts = { home.Accounts } }, ["people"] = new ListPeopleResponse(), ["categories"] = new ListCategoriesResponse(), ["budgets"] = new ListBudgetsResponse(),
            ["budgets/accounts:suggest"] = new SuggestBudgetAccountsResponse(), ["budgets/accounts:shortfalls"] = new ListAccountShortfallsResponse(), ["flow"] = planned ? home.Planned() : home.Flow(follow.Length > 0 ? follow : null),
        }, cookie: cookie, clock: new Clock());

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 28, 2, 0, 0, TimeSpan.Zero);
    }

    /// <summary>The first sum of money in it.</summary>
    private static long Cents(string words) => long.Parse(string.Concat(Money().Match(words).Value.Where(char.IsDigit)), CultureInfo.InvariantCulture);

    private static IEnumerable<(double X, double Y)> Places(string path) => Number().Matches(path).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).Chunk(2).Select(p => (p[0], p[1]));

    [GeneratedRegex(@"\$[\d,]+\.\d\d")]
    private static partial Regex Money();

    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex Number();
}
