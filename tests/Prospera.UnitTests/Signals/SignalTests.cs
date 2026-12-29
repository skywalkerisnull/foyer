using System.Diagnostics;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

public class SignalTests
{
    private static readonly DateOnly Today = InventedHouseholds.Today;
    private static readonly Weeks Recent = new(Today.AddDays(-91), Today.AddDays(-1));
    private static readonly Guid Everyday = Guid.NewGuid();
    private static int ids;

    private static Payment Paid(DateOnly on, long cents, string text = "Any Shop", Guid? account = null) => new(new(++ids, 0, 0, new byte[8]), account ?? Everyday, on, cents, text);

    private static IEnumerable<Payment> Weekly(int from, int to, long cents, string text = "Any Shop", Guid? account = null) =>
        Enumerable.Range(to, from - to).Select(w => Paid(Today.AddDays((-7 * w) - 3), cents, text, account));

    private static PaymentFlow Out(IEnumerable<Payment> payments, int weeks = 104) => new("any", true, [.. payments], Recent, Today.AddDays(-7 * weeks));

    private static Records RecordsOf(IEnumerable<Payment> payments) => new(payments.Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents));

    private static Estimate Now(PaymentFlow flow, Step step, Caution caution = Caution.Usual) =>
        Estimators.Of(step, caution, Estimators.AsItIs)(Known.Now(flow, RecordsOf(flow.Payments)))!;

    public static TheoryData<string> Households => [.. InventedHouseholds.All.Keys];

    private static HouseholdSignals Find(InventedHousehold h) => SignalFinder.Find(h.Flows, h.Records);

    /// <summary>The rule at the bottom is asked for every step on every day stood on, and is never given a payment from that day or later.</summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void No_estimate_sees_the_day_it_stands_on(string name)
    {
        var household = InventedHouseholds.All[name](3);
        var records = new Records(household.Records);
        DateOnly? stand = null;
        var asked = 0;
        GoingOn Watch(PaymentFlow flow, IReadOnlyCollection<Payment> payments, IReadOnlyCollection<Payment> alike, Weeks weeks)
        {
            asked++;
            Assert.Empty(flow.Payments);
            Assert.All(payments.Concat(alike), p => Assert.True(p.On < stand));
            Assert.True(weeks.To < stand);
            return Estimators.AsItIs(flow, payments, alike, weeks);
        }

        var flows = household.Flows.Select(f => Known.Now(f, records)).ToList();
        foreach (var day in Hindsight.Stands(household.Flows))
        {
            stand = day;
            Hindsight.On(day, flows, [.. Enum.GetValues<Step>().Select(s => Estimators.Of(s, Caution.Usual, Watch))]);
        }

        Assert.Equal(name is not ("nothing" or "six weeks"), asked > 0);
    }

    /// <summary>Whatever comes on that day and after, in the flow or anywhere in the records, it says the same.</summary>
    [Fact]
    public void What_came_after_changes_no_estimate()
    {
        foreach (var household in InventedHouseholds.All.Values.Select(make => make(5)))
        {
            foreach (var stand in Hindsight.Stands(household.Flows).Where((_, i) => i % 5 == 0))
            {
                List<PaymentFlow> cut = [.. household.Flows.Select(f => f with { Payments = [.. f.Payments.Where(p => p.On < stand), Paid(stand, 77_777_00), .. f.Payments.Where(p => p.On > stand).Select(p => p with { Cents = p.Cents * 3 })] })];
                var (one, other) = (new Records(household.Records), new Records(cut.Where(f => !f.IsTransfer).SelectMany(f => f.Payments)));
                foreach (var step in Enum.GetValues<Step>())
                {
                    var way = Estimators.Of(step, Caution.Usual, Estimators.AsItIs);
                    Assert.Equal(household.Flows.Select(f => way(Known.Now(f, one).On(stand))?.Goes.Cents), cut.Select(f => way(Known.Now(f, other).On(stand))?.Goes.Cents));
                }
            }
        }
    }

    /// <summary>Only what could matter is handed to the rule, for speed. It must say the same as with all the records.</summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void Fewer_records_give_the_rule_the_same_answer(string name)
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var household = InventedHouseholds.All[name](seed);
            var records = new Records(household.Records);
            foreach (var flow in household.Flows)
            {
                var within = flow.Payments.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To).ToList();
                var all = Estimators.AsItIs(flow, within, flow.IsTransfer ? flow.Payments : household.Records, flow.Weeks);
                var some = Estimators.Of(Step.Recent, Caution.Usual, Estimators.AsItIs)(Known.Now(flow, records))!.Goes;
                Assert.Equal((all.Cents, all.Once.Order(), all.Seldom.Order(), all.Unsure.Select(p => p.Id).Order()), (some.Cents, some.Once.Order(), some.Seldom.Order(), some.Unsure.Select(p => p.Id).Order()), (a, b) =>
                    a.Cents == b.Cents && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3) && a.Item4.SequenceEqual(b.Item4));
            }
        }
    }

    /// <summary>On seeds that no number was chosen by.</summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void No_household_does_worse_than_without(string name)
    {
        var all = MeasureSignals.Aside.Select(InventedHouseholds.All[name]).ToList();
        double Off(Step step) => all.Average(h => MeasureSignals.Off(h, Estimators.Of(step, Caution.Usual, Estimators.AsItIs))) / 100;

        Assert.True(Off(Step.UsualSizes) <= Off(Step.Recent) + 1, $"{Off(Step.UsualSizes):0.00} and {Off(Step.Recent):0.00}");
        Assert.True(Off(Step.UsualSizes) <= Off(Step.PlainAverage) + 1, $"{Off(Step.UsualSizes):0.00} and {Off(Step.PlainAverage):0.00}");
    }

    [Fact]
    public void Noise_alone_has_nothing_to_find()
    {
        var found = Enumerable.Range(2_000, 100).Select(InventedHouseholds.Noise).Select(h => Find(h)).ToList();

        Assert.All(found, f => Assert.Equal(Step.UsualSizes, f.Used));
        var unusual = found.Count(f => f.Flows.Any(s => s.LeftOut.Count > 0));
        Assert.True(unusual <= 5, $"{unusual}");
    }

    [Fact]
    public void A_car_a_holiday_and_a_refund_are_left_out()
    {
        var found = Find(InventedHouseholds.All["car, holiday, refund"](1));

        FlowSignal The(string name) => found.Flows.Single(f => f.Flow.Name == name);
        Assert.Equal((0, "Any Motors"), (The("car").Goes.Cents, Assert.Single(The("car").LeftOut).Payment.Text));
        Assert.Equal(6, The("eating out").LeftOut.Count(l => l.Payment.Text.StartsWith("Hotel", StringComparison.Ordinal)));
        Assert.Equal(("Any Appliances refund", LeftOutFor.UnusualForItsFlow), (Assert.Single(The("groceries").LeftOut).Payment.Text, The("groceries").LeftOut[0].Why));
    }

    /// <summary>$900 is far more than a small flow has. Something like it came a year ago in the second, so there the rule that was decides, and $900 is too little for that.</summary>
    [Fact]
    public void One_that_something_was_like_is_no_one_off()
    {
        var some = Weekly(104, 0, -50_00).ToList();
        var tyres = Paid(Today.AddDays(-20), -900_00, "Tyres");

        Assert.Equal([tyres], Now(Out([.. some, tyres]), Step.UsualSizes).Unusual);
        Assert.Empty(Now(Out([.. some, tyres, Paid(Today.AddDays(-400), -850_00, "Tyres")]), Step.UsualSizes).Unusual);
        // Seven payments don't say what is usual, and nor do 25 weeks.
        Assert.Empty(Now(Out([.. Weekly(6, 0, -50_00), tyres]), Step.UsualSizes).Unusual);
        Assert.Empty(Now(Out([.. Weekly(25, 0, -50_00), tyres], 25), Step.UsualSizes).Unusual);
    }

    /// <summary>$500 each week, and one of several weeks at once: before the weeks it is for, or after them. The next comes when it would have.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void Several_weeks_paid_at_once_are_no_one_off(int times, bool isEarly)
    {
        foreach (var isTransfer in new[] { false, true })
        {
            var sign = isTransfer ? 1 : -1;
            // It stands for the weeks 8 and those before, or those after.
            var weeks = Enumerable.Range(0, 104).Where(w => isEarly ? w <= 8 - times || w > 8 : w < 8 || w >= 8 + times);
            var flow = Out([.. weeks.Select(w => Paid(Today.AddDays((-7 * w) - 3), sign * 500_00, "Any Agent")), Paid(Today.AddDays(-59), sign * 500_00 * times, "Any Agent")]) with { MoneyOut = !isTransfer, IsTransfer = isTransfer };

            var said = Now(flow, Step.UsualSizes);

            Assert.Empty(said.Unusual);
            Assert.Equal(sign * 500_00, said.For(1));
            Assert.Equal((said.Goes.Cents, 0), (Now(flow, Step.Recent).Goes.Cents, Now(flow, Step.Recent).Goes.Once.Count));
        }
    }

    /// <summary>Twice to three times as much in an ordinary week is unusual, by other words or by the same. In a gap it is only for that when the words are the same.</summary>
    [Theory]
    [InlineData("Any Motors", 2, false, 1)]
    [InlineData("Any Agent", 2, false, 1)]
    [InlineData("Any Agent", 3, false, 1)]
    [InlineData("Any Motors", 2, true, 1)]
    [InlineData("Any Agent", 2, true, 0)]
    // The gap is of two weeks, and it is worth six.
    [InlineData("Any Agent", 6, true, 1)]
    public void A_car_of_twice_a_usual_sum_is_still_found(string words, int times, bool isGap, int found)
    {
        var flow = Out([.. Weekly(104, 8, -500_00, "Any Agent"), .. Weekly(isGap ? 7 : 8, 0, -500_00, "Any Agent"), Paid(Today.AddDays(-58), -500_00 * times - 1_00, words)]);
        // The one it would be paid with isn't there.
        if (isGap) flow = flow with { Payments = [.. flow.Payments.Where(p => p.On != Today.AddDays(-59))] };

        Assert.Equal(found, Now(flow, Step.UsualSizes).Unusual.Count);
    }

    /// <summary>What was just taken from savings that a little goes from each week is a one-off at once: a transfer has no words that say what it is for.</summary>
    [Fact]
    public void A_large_transfer_this_week_is_not_taken_to_be_paid_ahead()
    {
        var flow = Out([.. Weekly(104, 0, 200_00, ""), Paid(Today.AddDays(-1), 1_000_00, "")]) with { MoneyOut = false, IsTransfer = true };

        Assert.Single(Now(flow, Step.UsualSizes).Unusual);
    }

    /// <summary>Two of a few large withdrawals a year go by the year whether what is unusual is left out or not, and none of them is unusual.</summary>
    [Fact]
    public void A_few_large_withdrawals_a_year_go_by_the_year_either_way()
    {
        var flow = Out([.. new[] { (61, 1_300_00L), (47, 1_200_00L), (24, 1_300_00L), (12, 1_150_00L), (5, 1_250_00L) }.Select(t => Paid(Today.AddDays(-7 * t.Item1), t.Item2, ""))]) with { MoneyOut = false, IsTransfer = true };

        var (without, with) = (Now(flow, Step.Recent), Now(flow, Step.UsualSizes));

        Assert.True(without.Goes.IsByYear && with.Goes.IsByYear);
        Assert.Empty(with.Unusual);
        Assert.Equal(without.For(1), with.For(1));
        Assert.InRange(with.For(1), 94_00, 105_00);
    }

    /// <summary>Paid ahead this week, nobody can say yet: it counts until the next comes, or was due for all that it could be for.</summary>
    [Fact]
    public void One_just_paid_ahead_counts_until_it_is_plain()
    {
        PaymentFlow Since(int weeks, bool goesOn) => Out([.. Weekly(104, weeks, -500_00, "Any Agent"), Paid(Today.AddDays((-7 * weeks) + 4), -1_500_00, "Any Agent"), .. goesOn ? Weekly(weeks - 1, 0, -500_00, "Any Agent") : []]);

        Assert.Empty(Now(Since(1, false), Step.UsualSizes).Unusual);
        Assert.Empty(Now(Since(3, false), Step.UsualSizes).Unusual);
        Assert.Single(Now(Since(2, true), Step.UsualSizes).Unusual);
        // Three weeks of a pay that varies aren't three times the usual one to the dollar.
        var varies = Out([.. Weekly(104, 1, -500_00, "Any Agent"), Paid(Today.AddDays(-3), -1_560_00, "Any Agent")]);
        Assert.Empty(Now(varies, Step.UsualSizes).Unusual);
    }

    /// <summary>Groceries of $100 to $300, whose middle is $200 and whose spread is $74: the limits are $385, $422 and $497 at 2.5, 3 and 4.</summary>
    [Theory]
    [InlineData(-380_00, 0)]
    [InlineData(-410_00, 1)]
    [InlineData(-450_00, 2)]
    [InlineData(-600_00, 3)]
    public void The_home_says_how_careful_to_be(long cents, int by)
    {
        // Fortnightly, so that it is worth weeks of them.
        long[] sizes = [-100_00, -150_00, -200_00, -250_00, -300_00];
        var flow = Out([.. Enumerable.Range(0, 50).Select(i => Paid(Today.AddDays((-14 * i) - 3), sizes[i % 5])), Paid(Today.AddDays(-30), cents, "Something else")]);

        Assert.Equal(by, new[] { Caution.More, Caution.Usual, Caution.OnlyWhatIsPlain }.Count(c => Now(flow, Step.UsualSizes, c).Unusual.Count > 0));
    }

    /// <summary>What the forecast did before any of this: the ordinary rule over a budget's whole spending, however it is split by category here.</summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void Turned_off_it_is_the_rule_there_was(string name)
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var household = InventedHouseholds.All[name](seed);

            var found = SignalFinder.Find(household.Flows, household.Records, isOn: false);

            Assert.Equal((Step.Recent, 0, 0), (found.Used, found.Steps.Count, found.Stands));
            foreach (var group in found.Flows.GroupBy(f => f.Flow.Group ?? f.Flow.Name))
            {
                var flow = group.First().Flow;
                var all = group.SelectMany(f => f.Flow.Payments).ToList();
                var then = flow.IsTransfer ? RecentPayments.Moved(all, flow.Weeks, flow.Since) : RecentPayments.Of([.. all.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To)], household.Records, flow.Weeks, flow.MoneyOut, flow.Since);
                Assert.Equal((then.Cents, then.Once.Count, then.Seldom.Count), (group.Sum(f => f.For(flow.Weeks.Count)), group.Sum(f => f.Goes.Once.Count), group.Sum(f => f.Goes.Seldom.Count)));
            }
        }
    }

    /// <summary>
    /// 8,000 households made to be awkward: a few sizes that are just over and under the rule's limits, refunds larger than all spending, budgets whose weeks begin and end apart, and
    /// pairs of accounts with a transfer after their own last week. Turned off, each average is what <see cref="RecentPayments"/> says of the same payments, to the cent and with the same to
    /// say of it. Split by category, as when it is on, the amounts and the one-offs are the same too.
    /// </summary>
    [Fact]
    public void Turned_off_it_is_the_same_for_any_household()
    {
        long[] sizes = [20_00, 134_00, 150_00, 200_00, 210_00, 300_00, 900_00, 1_000_00, 1_010_00, 1_400_00, 2_000_00, 3_000_00, 5_000_00];
        string[] words = ["MARKET", "ROOFER", "MARKET MAY 12", "FENCE CO"];
        Guid[] accounts = [Guid.NewGuid(), Guid.NewGuid()];
        var (refunded, later, long_, byYear) = (0, 0, 0, 0);
        for (var seed = 0; seed < 8_000; seed++)
        {
            var random = new Random(seed);
            var flows = new List<PaymentFlow>();
            for (var budget = 0; budget < 3; budget++)
            {
                // The last budget's records stop up to eight weeks before the others'.
                var to = Today.AddDays((budget == 2 ? -7 * random.Next(9) : 0) - 1);
                var since = to.AddDays(1 - (7 * random.Next(2, 120)) - random.Next(7));
                var weeks = new Weeks(to.AddDays(1 - (7 * Math.Min(13, (to.DayNumber + 1 - since.DayNumber) / 7))), to);
                IReadOnlyList<Payment> Some(int most, int sign, bool other) => [.. Enumerable.Range(0, random.Next(1, most)).Select(_ => Paid(
                    Today.AddDays(-1 - random.Next(Today.DayNumber - since.DayNumber)), (other && random.Next(8) == 0 ? -sign : sign) * sizes[random.Next(sizes.Length)] * (100 + random.Next(3)) / 100,
                    words[random.Next(4)], accounts[random.Next(2)]))];
                flows.Add(new($"out {budget}", true, Some(40, -1, true), weeks, since));
                flows.Add(new($"in {budget}", false, Some(12, 1, true), weeks, since));
                flows.Add(new($"moved {budget}", false, Some(20, 1, true), weeks, since, IsTransfer: true));
            }

            List<Payment> records = [.. flows.Where(f => !f.IsTransfer).SelectMany(f => f.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)];
            List<PaymentFlow> split = [.. flows.SelectMany(f => f.IsTransfer ? [f] : f.Payments.Select((p, i) => (p, i)).GroupBy(p => p.i % 3).Select(g => f with { Payments = [.. g.Select(p => p.p)], Group = f.Name }))];
            var (one, parts) = (SignalFinder.Find(flows, records, isOn: false, hasSeasons: false).Flows, SignalFinder.Find(split, records, isOn: false, hasSeasons: false).Flows.ToLookup(f => f.Flow.Name));
            foreach (var found in one)
            {
                var flow = found.Flow;
                List<Payment> within = [.. flow.Payments.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To)];
                var then = flow.IsTransfer ? RecentPayments.Moved(flow.Payments, flow.Weeks, flow.Since) : RecentPayments.Of(within, records, flow.Weeks, flow.MoneyOut, flow.Since);
                AssertSame(then, [found], $"{seed} {flow.Name}");
                AssertSame(then, [.. parts[flow.Name]], $"{seed} {flow.Name}, split");
                refunded += !flow.IsTransfer && within.Where(p => p.Cents < 0 != flow.MoneyOut).Sum(p => Math.Abs(p.Cents)) > within.Where(p => p.Cents < 0 == flow.MoneyOut).Sum(p => Math.Abs(p.Cents)) ? 1 : 0;
                later += flow.IsTransfer && flow.Payments.Any(p => p.On > flow.Weeks.To) ? 1 : 0;
                long_ += then.Once.Count > 0 ? 1 : 0;
                byYear += then.IsByYear ? 1 : 0;
            }
        }

        // There were many of each.
        Assert.True(Math.Min(refunded, Math.Min(later, long_)) > 1_000, $"{refunded}, {later} and {long_}");
        Assert.True(byYear > 100, $"{byYear}");

        static void AssertSame(GoingOn then, IReadOnlyList<FlowSignal> now, string which)
        {
            Assert.True(then.Cents == now.Sum(f => f.For(f.Flow.Weeks.Count)), $"{which}: {then.Cents} and {now.Sum(f => f.Goes.Cents)}");
            Assert.True(then.Once.Order().SequenceEqual(now.SelectMany(f => f.Goes.Once).Order()), which);
            if (now is [{ Flow.Group: null } whole]) Assert.True(then.Unsure.Select(p => p.Id).Order().SequenceEqual(whole.Goes.Unsure.Select(p => p.Id).Order()) && then.Seldom.Order().SequenceEqual(whole.Goes.Seldom.Order()), which);

            Assert.True(then.IsByYear == now.Any(f => f.Goes.IsByYear), which);
            Assert.All(now.SelectMany(f => f.Goes.Counted), c => Assert.Equal(then.Counted[c.Key], c.Value));
        }
    }

    /// <summary>One payment of $900 for two things: each category has its part of what the rule says of all of it, to the cent.</summary>
    [Fact]
    public void A_split_payment_is_one_for_the_rule_and_two_for_its_categories()
    {
        var (one, other) = (Paid(Today.AddDays(-20), -600_01, "Any Store"), Paid(Today.AddDays(-20), -299_99, "Any Store"));
        other = other with { Id = one.Id };
        var before = Paid(Today.AddDays(-20 - 182), -900_00, "Any Store");
        PaymentFlow The(string name, params Payment[] some) => Out(some) with { Name = name, Group = "out" };

        var found = SignalFinder.Find([The("tools", one), The("garden", other)], [before, one with { Cents = -900_00 }]);

        // Two in half a year: 91 of 182 days, so half of it.
        Assert.Equal((-300_01, -150_00), (found.Flows[0].Goes.Cents, found.Flows[1].Goes.Cents));
        Assert.Equal((600_01, 299_99), (Assert.Single(found.Flows[0].Goes.Seldom), Assert.Single(found.Flows[1].Goes.Seldom)));
    }

    /// <summary>
    /// What happens now, and isn't right: with nothing else to go by, a first pay from a new employer is like nothing before, so it is left out until the second comes. It is
    /// said, with a way to add it. Beside the pays of an old job it counts at once.
    /// </summary>
    [Fact]
    public void A_first_pay_can_look_like_a_one_off_until_the_second()
    {
        var interest = Enumerable.Range(0, 24).Select(m => Paid(Today.AddDays((-30 * m) - 2), 12_00, "Interest paid")).ToList();
        var first = Paid(Today.AddDays(-16), 3_700_00, "New Employer");
        var second = Paid(Today.AddDays(-2), 3_700_00, "New Employer");
        FlowSignal The(params IEnumerable<Payment> some) => Assert.Single(SignalFinder.Find([Out(some) with { MoneyOut = false }], [.. some.Where(p => p.Cents >= RecentPayments.LeastAlikeCents)]).Flows);

        Assert.Equal(first, Assert.Single(The([.. interest, first]).LeftOut).Payment);
        Assert.Empty(The([.. interest, first, second]).LeftOut);
        // The old pays stopped a fortnight before the new one began, and then two months before.
        Assert.Empty(The([.. Enumerable.Range(2, 40).Select(i => Paid(Today.AddDays(-14 * i), 2_600_00, "Old Employer")), first]).LeftOut);
        Assert.Contains(The([.. Enumerable.Range(5, 40).Select(i => Paid(Today.AddDays(-14 * i), 2_600_00, "Old Employer")), first]).LeftOut, l => l.Payment == first);
    }

    [Theory]
    [MemberData(nameof(Households))]
    public void The_order_of_payments_never_matters(string name)
    {
        var household = InventedHouseholds.All[name](4);

        var (one, other) = (Find(household), Find(household.Reversed()));

        Assert.Equal((one.Used, one.Plain, one.Stands), (other.Used, other.Plain, other.Stands));
        Assert.Equal(one.Steps, other.Steps);
        Assert.Equal(one.Flows.Select(f => (f.Goes.Cents, f.LeftOut.Count)), other.Flows.Select(f => (f.Goes.Cents, f.LeftOut.Count)));
    }

    [Fact]
    public void A_cent_more_moves_it_by_a_cent_at_most()
    {
        var household = InventedHouseholds.All["steady"](6);
        var records = new Records(household.Records);
        foreach (var flow in household.Flows)
        {
            foreach (var step in Enum.GetValues<Step>())
            {
                long Of(PaymentFlow of) => Estimators.Of(step, Caution.Usual, Estimators.AsItIs)(Known.Now(of, records))!.Goes.Cents;
                var before = Of(flow);
                for (var i = 0; i < flow.Payments.Count; i += 7) Assert.InRange(Of(flow with { Payments = [.. flow.Payments.Select((p, at) => at == i ? p with { Cents = p.Cents + 1 } : p)] }) - before, 0, 1);
            }
        }
    }

    /// <summary>A hundred trillion dollars at a time.</summary>
    [Fact]
    public void Nothing_overflows()
    {
        var flow = Out([.. Weekly(104, 0, -10_000_000_000_000_000), Paid(Today.AddDays(-2), 900_000_000_000_000_000, "Back")]);

        var found = SignalFinder.Find([flow], [.. flow.Payments]);

        Assert.Equal(10_000_000_000_000_000, found.Flows[0].WeeklyCents);
    }

    private static (Step, StepUse) Chosen(params int[] off)
    {
        var stands = Enumerable.Range(0, off.Length).Select(i => Today.AddDays(28 * i)).ToList();
        List<Errors> Each(Func<int, int> by) => [.. off.Select(o => new Errors(by(o), 1_000))];
        var (used, steps) = Choice.Of(stands, new Dictionary<Step, List<Errors>> { [Step.PlainAverage] = Each(_ => 100), [Step.Recent] = Each(_ => 100), [Step.UsualSizes] = Each(o => o) });
        return (used, Assert.Single(steps));
    }

    /// <summary>It is used from the start, stops at a tenth worse over all the days so far when there are four, and begins again at a tenth better.</summary>
    [Fact]
    public void A_step_does_not_flip()
    {
        // With three days nobody can say.
        Assert.Equal(Step.UsualSizes, Chosen(200, 200, 200).Item1);
        var (used, step) = Chosen(109, 109, 109, 109);
        Assert.Equal((Step.UsualSizes, true, null), (used, step.IsUsed, step.Since));
        Assert.Equal((new Errors(436, 4_000), new Errors(400, 4_000)), (step.With, step.Without));
        (used, step) = Chosen(110, 110, 110, 110, 100);
        Assert.Equal((Step.Recent, false, Today.AddDays((28 * 3) + 91)), (used, step.IsUsed, step.Since));
        // 640 of 700 is less than a tenth better, and 700 of 800 is more.
        Assert.Equal(Step.Recent, Chosen(110, 110, 110, 110, 100, 50, 50).Item1);
        (used, step) = Chosen(110, 110, 110, 110, 100, 50, 50, 60);
        Assert.Equal((Step.UsualSizes, Today.AddDays((28 * 7) + 91)), (used, step.Since));
    }

    /// <summary>The same household looked at each week for half a year. Records only grow, so the days stood on are the same but for a new one each fourth week.</summary>
    [Fact]
    public void The_choice_stays_from_week_to_week()
    {
        var changes = 0;
        foreach (var household in InventedHouseholds.All.Values.Select(make => make(8)))
        {
            Step? before = null;
            for (var ago = 26; ago >= 0; ago--)
            {
                var to = Today.AddDays((-7 * ago) - 1);
                var flows = household.Flows.Where(f => f.Weeks.Count == 13).Select(f => f with { Weeks = new(to.AddDays(-90), to), Payments = [.. f.Payments.Where(p => p.On <= to)] }).ToList();
                var used = SignalFinder.Find(flows, [.. household.Records.Where(p => p.On <= to)]).Used;
                if (before is not null && used != before) changes++;
                before = used;
            }
        }

        // Of 468 weeks.
        Assert.InRange(changes, 0, 9);
    }

    /// <summary>A transfer that also paid a budget back is less by that. However much it was, it comes off, or money would be made from nothing.</summary>
    [Fact]
    public void What_a_transfer_paid_back_always_comes_off()
    {
        var flow = new PaymentFlow("any", false, [.. Weekly(104, 0, 200_00, ""), Paid(Today.AddDays(-9), -5_000_00, "")], Recent, Today.AddDays(-728), IsTransfer: true);

        Assert.Equal((13 * 200_00) - 5_000_00, Now(flow, Step.UsualSizes).Goes.Cents);
    }

    /// <summary>Ten years of a household: 100,000 payments in 60 categories and 10 ways between accounts, of which the last three years and four months are summed, as the forecast reads them.</summary>
    [Fact]
    public void Ten_years_add_little_to_a_forecast()
    {
        var random = new Random(1);
        var read = Today.AddDays(-7 * Hindsight.WeeksRead);
        Payment One() => Paid(Today.AddDays(-1 - random.Next(3_650)), -(random.Next(12) == 0 ? random.Next(200_00, 3_000_00) : random.Next(5_00, 200_00)), $"Shop {(char)('A' + random.Next(26))}{(char)('A' + random.Next(26))} {random.Next(10_000)}");
        var spent = Enumerable.Range(0, 60).Select(f => Enumerable.Range(0, 1_600).Select(_ => One()).ToList()).ToList();
        List<PaymentFlow> flows = [.. spent.Select((s, i) => Out([.. s.Where(p => p.On >= read)], 520) with { Name = $"{i}", Group = $"{i / 20}" }),
            .. Enumerable.Range(0, 10).Select(i => new PaymentFlow($"t{i}", false, [.. Weekly(400, 0, 200_00 + i, "")], Recent, Today.AddDays(-3_650), IsTransfer: true))];
        List<Payment> records = [.. spent.SelectMany(s => s).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)];
        SignalFinder.Find(flows[..2], records);

        var (off, on) = (Time(false), Time(true));

        TestContext.Current.TestOutputHelper?.WriteLine($"ten years, {flows.Sum(f => f.Payments.Count)} of {spent.Sum(s => s.Count)} payments summed: {off.TotalMilliseconds:0} ms as it was, {on.TotalMilliseconds:0} ms with this");
        Assert.True(on < TimeSpan.FromSeconds(3), $"It took {on}.");

        TimeSpan Time(bool isOn)
        {
            var timer = Stopwatch.StartNew();
            SignalFinder.Find(flows, records, isOn: isOn);
            return timer.Elapsed;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_large_household_is_quick(bool areAllLarge)
    {
        var (quarter, whole) = (Household(10, 13), Household(40, 26));

        Growth.StaysEven(() => SignalFinder.Find(quarter.Flows, quarter.Records), () => SignalFinder.Find(whole.Flows, whole.Records));

        // Two years, 34 payments a day in the whole one, and as many more flows and shops. One in twelve is $200 or more; or all of them, which no household has.
        (List<PaymentFlow> Flows, List<Payment> Records) Household(int count, int letters)
        {
            var random = new Random(1);
            var flows = Enumerable.Range(0, count).Select(f => Out([.. Enumerable.Range(0, 625).Select(i => Paid(Today.AddDays(-1 - random.Next(728)),
                areAllLarge || random.Next(12) == 0 ? -random.Next(200_00, 2_000_00) : -random.Next(5_00, 200_00), $"Shop {(char)('A' + random.Next(letters))}{(char)('A' + random.Next(letters))} {i}"))]) with { Name = $"{f}" }).ToList();
            return (flows, [.. flows.SelectMany(f => f.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)]);
        }
    }
}
