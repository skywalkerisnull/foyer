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

    private static Records RecordsOf(IEnumerable<Payment> payments, Dictionary<Guid, DateOnly>? latest = null) => new(payments.Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents), latest ?? []);

    private static Estimate Now(PaymentFlow flow, Step step, Caution caution = Caution.Usual, Dictionary<Guid, DateOnly>? latest = null) =>
        Estimators.Of(step, caution, Estimators.AsItIs)(Known.Now(flow, RecordsOf(flow.Payments, latest)))!;

    public static TheoryData<string> Households => [.. InventedHouseholds.All.Keys];

    private static HouseholdSignals Find(InventedHousehold h) => SignalFinder.Find(h.Flows, h.Records, h.Latest);

    /// <summary>The rule at the bottom is asked for every step on every day stood on, and is never given a payment from that day or later.</summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void No_estimate_sees_the_day_it_stands_on(string name)
    {
        var household = InventedHouseholds.All[name](3);
        var records = new Records(household.Records, household.Latest);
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
                var (one, other) = (new Records(household.Records, household.Latest), new Records(cut.Where(f => !f.IsTransfer).SelectMany(f => f.Payments), household.Latest));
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
            var records = new Records(household.Records, household.Latest);
            foreach (var flow in household.Flows)
            {
                var within = flow.Payments.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To).ToList();
                var all = Estimators.AsItIs(flow, within, flow.IsTransfer ? flow.Payments : household.Records, flow.Weeks);
                var some = Estimators.Of(Step.Recent, Caution.Usual, Estimators.AsItIs)(Known.Now(flow, records))!.Goes;
                Assert.Equal((all.Cents, all.Once.Order(), all.Seldom.Order(), all.Unsure.Order()), (some.Cents, some.Once.Order(), some.Seldom.Order(), some.Unsure.Order()), (a, b) =>
                    a.Cents == b.Cents && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3) && a.Item4.SequenceEqual(b.Item4));
            }
        }
    }

    /// <summary>
    /// On seeds that no number was chosen by. Up to $1.50 a week is the price of what the noise is mistaken for now and then: groceries that got dearer five to thirteen weeks ago are $1.32 worse
    /// with changes of level, since a new level over fewer weeks is a rougher one.
    /// </summary>
    [Theory]
    [MemberData(nameof(Households))]
    public void No_household_does_worse_than_without(string name)
    {
        var all = MeasureSignals.Aside.Select(InventedHouseholds.All[name]).ToList();
        double Off(Step step) => all.Average(h => MeasureSignals.Off(h, Estimators.Of(step, Caution.Usual, Estimators.AsItIs))) / 100;

        Assert.True(Off(Step.UsualSizes) <= Off(Step.Recent) + 1, $"{Off(Step.UsualSizes):0.00} and {Off(Step.Recent):0.00}");
        Assert.True(Off(Step.Levels) <= Off(Step.Recent) + 1.5, $"{Off(Step.Levels):0.00} and {Off(Step.Recent):0.00}");
        Assert.True(Off(Step.Levels) <= Off(Step.PlainAverage) + 1, $"{Off(Step.Levels):0.00} and {Off(Step.PlainAverage):0.00}");
    }

    [Fact]
    public void Noise_alone_has_nothing_to_find()
    {
        var found = Enumerable.Range(2_000, 100).Select(InventedHouseholds.Noise).Select(h => Find(h)).ToList();

        Assert.All(found, f => Assert.Equal(Step.Levels, f.Used));
        var (changes, unusual) = (found.Count(f => f.Flows.Any(s => s.Change is not null)), found.Count(f => f.Flows.Any(s => s.LeftOut.Any(l => l.Why != LeftOutFor.BeforeTheChange))));
        Assert.True(changes <= 5 && unusual <= 5, $"{changes} changes and {unusual} unusual ones");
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

            var found = SignalFinder.Find(household.Flows, household.Records, household.Latest, isOn: false);

            Assert.Equal((Step.Recent, 0, 0), (found.Used, found.Steps.Count, found.Stands));
            foreach (var group in found.Flows.GroupBy(f => f.Flow.Group ?? f.Flow.Name))
            {
                var flow = group.First().Flow;
                var all = group.SelectMany(f => f.Flow.Payments).ToList();
                var then = flow.IsTransfer ? RecentPayments.Moved(all, flow.Weeks, flow.Since) : RecentPayments.Of([.. all.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To)], household.Records, flow.Weeks, flow.MoneyOut, flow.Since);
                Assert.Equal((then.Cents, then.Once.Count, then.Seldom.Count), (group.Sum(f => f.For(flow.Weeks.Count)), group.Sum(f => f.Goes.Once.Count), group.Sum(f => f.Goes.Seldom.Count)));
                Assert.All(group, f => Assert.Null(f.Change));
            }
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

        var found = SignalFinder.Find([The("tools", one), The("garden", other)], [before, one with { Cents = -900_00 }], new Dictionary<Guid, DateOnly>());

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
        FlowSignal The(params IEnumerable<Payment> some) => Assert.Single(SignalFinder.Find([Out(some) with { MoneyOut = false }], [.. some.Where(p => p.Cents >= RecentPayments.LeastAlikeCents)], new Dictionary<Guid, DateOnly>()).Flows);

        Assert.Equal(first, Assert.Single(The([.. interest, first]).LeftOut).Payment);
        Assert.Empty(The([.. interest, first, second]).LeftOut);
        // The old pays stopped a fortnight before the new one began, and then two months before.
        Assert.Empty(The([.. Enumerable.Range(2, 40).Select(i => Paid(Today.AddDays(-14 * i), 2_600_00, "Old Employer")), first]).LeftOut);
        Assert.Contains(The([.. Enumerable.Range(5, 40).Select(i => Paid(Today.AddDays(-14 * i), 2_600_00, "Old Employer")), first]).LeftOut, l => l.Payment == first);
    }

    /// <summary>
    /// What happens now, and isn't right: a shop that someone gave another category five weeks ago is a fall in one and a rise in the other, though nothing changed. What is spent
    /// in all stays the same.
    /// </summary>
    [Fact]
    public void Another_category_for_a_shop_looks_like_two_changes()
    {
        var (before, since) = (Out(Weekly(104, 5, -200_00)) with { Name = "groceries", Group = "out" }, Out(Weekly(5, 0, -200_00)) with { Name = "household", Group = "out" });

        var found = SignalFinder.Find([before, since], [.. before.Payments, .. since.Payments], new Dictionary<Guid, DateOnly>()).Flows;

        Assert.Equal([(200_00L, 0L), (0L, 200_00L)], found.Select(f => (f.Change!.FromWeeklyCents, f.Change.ToWeeklyCents)));
        Assert.Equal(200_00, found.Sum(f => f.WeeklyCents));
    }

    /// <summary>$500 until five weeks ago, and $600 elsewhere since: never $1,100, and never more than either. After one payment the average goes on as it was.</summary>
    [Theory]
    [InlineData(1, 507_69, false)]
    [InlineData(2, 515_38, false)]
    [InlineData(3, 523_08, false)]
    [InlineData(4, 600_00, true)]
    [InlineData(5, 600_00, true)]
    [InlineData(12, 600_00, true)]
    public void Rent_that_moved_isnt_added_to_the_old_one(int since, long weekly, bool changed)
    {
        var flow = Out([.. Weekly(52, since, -500_00, "Any Agent"), .. Weekly(since, 0, -600_00, "Other Homes", Guid.NewGuid())], 52);

        var said = Now(flow, Step.Levels);

        Assert.Equal((weekly, changed), (-said.For(1), said.ChangedOn == Today.AddDays(-7 * since)));
    }

    [Fact]
    public void A_change_is_said_with_what_it_was_and_is()
    {
        var flow = Out([.. Weekly(104, 8, -300_00), .. Weekly(8, 0, -400_00)]);

        var said = Assert.Single(SignalFinder.Find([flow], [.. flow.Payments], new Dictionary<Guid, DateOnly>()).Flows);

        Assert.Equal((new LevelChange(Today.AddDays(-56), 300_00, 400_00), 400_00, 8), (said.Change, said.WeeklyCents, said.Over.Count));
        Assert.Equal(5, said.LeftOut.Count(l => l.Why == LeftOutFor.BeforeTheChange));
    }

    [Fact]
    public void One_big_month_is_no_change()
    {
        var random = new Random(1);
        var flow = Out(Enumerable.Range(0, 104).Select(w => Paid(Today.AddDays((-7 * w) - 3), -(w < 4 ? 2 : 1) * random.Next(150_00, 250_00))));

        Assert.Null(Now(flow, Step.Levels).ChangedOn);
    }

    /// <summary>Four withdrawals of $1,000, and then none for seven weeks. If the file only goes to when they stopped, nobody can say that they did.</summary>
    [Fact]
    public void What_is_over_does_not_go_on_unless_the_file_is_behind()
    {
        var flow = new PaymentFlow("any", false, [.. Weekly(11, 7, 1_000_00, "")], Recent, Today.AddDays(-728), IsTransfer: true);
        var job = Out(Weekly(104, 7, -450_00));

        Assert.Equal(0, Now(flow, Step.Levels).Goes.Cents);
        Assert.Equal(4_000_00, Now(flow with { Latest = Today.AddDays(-49) }, Step.Levels).Goes.Cents);
        Assert.Equal(0, Now(job, Step.Levels).Goes.Cents);
        Assert.NotEqual(0, Now(job, Step.Levels, latest: new() { [Everyday] = Today.AddDays(-49) }).Goes.Cents);
    }

    [Theory]
    [MemberData(nameof(Households))]
    public void The_order_of_payments_never_matters(string name)
    {
        var household = InventedHouseholds.All[name](4);

        var (one, other) = (Find(household), Find(household.Reversed()));

        Assert.Equal((one.Used, one.Plain, one.Stands), (other.Used, other.Plain, other.Stands));
        Assert.Equal(one.Steps, other.Steps);
        Assert.Equal(one.Flows.Select(f => (f.Goes.Cents, f.Over, f.Change, f.LeftOut.Count)), other.Flows.Select(f => (f.Goes.Cents, f.Over, f.Change, f.LeftOut.Count)));
    }

    [Fact]
    public void A_cent_more_moves_it_by_a_cent_at_most()
    {
        var household = InventedHouseholds.All["steady"](6);
        var records = new Records(household.Records, household.Latest);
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

        var found = SignalFinder.Find([flow], [.. flow.Payments], new Dictionary<Guid, DateOnly>());

        Assert.Equal(10_000_000_000_000_000, found.Flows[0].WeeklyCents);
    }

    private static (Step, IReadOnlyList<StepUse>) Chosen(params int[] levelsOff)
    {
        var stands = Enumerable.Range(0, levelsOff.Length).Select(i => Today.AddDays(28 * i)).ToList();
        List<Errors> Each(Func<int, int> off) => [.. levelsOff.Select(l => new Errors(off(l), 1_000))];
        return Choice.Of(stands, new Dictionary<Step, List<Errors>> { [Step.PlainAverage] = Each(_ => 100), [Step.Recent] = Each(_ => 100), [Step.UsualSizes] = Each(_ => 100), [Step.Levels] = Each(l => l) });
    }

    /// <summary>It is used from the fourth day, stops at a tenth worse over all the days so far, and begins again at a tenth better.</summary>
    [Fact]
    public void A_step_does_not_flip()
    {
        // With three days nobody can say.
        Assert.Equal(Step.UsualSizes, Chosen(0, 0, 0).Item1);
        var (used, steps) = Chosen(109, 109, 109, 109);
        Assert.Equal((Step.Levels, true, null), (used, steps[1].IsUsed, steps[1].Since));
        Assert.Equal((new Errors(436, 4_000), new Errors(400, 4_000)), (steps[1].With, steps[1].Without));
        (used, steps) = Chosen(110, 110, 110, 110, 100);
        Assert.Equal((Step.UsualSizes, false, Today.AddDays((28 * 3) + 91)), (used, steps[1].IsUsed, steps[1].Since));
        // 640 of 700 is less than a tenth better, and 700 of 800 is more.
        Assert.Equal(Step.UsualSizes, Chosen(110, 110, 110, 110, 100, 50, 50).Item1);
        (used, steps) = Chosen(110, 110, 110, 110, 100, 50, 50, 60);
        Assert.Equal((Step.Levels, Today.AddDays((28 * 7) + 91)), (used, steps[1].Since));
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
                var used = SignalFinder.Find(flows, [.. household.Records.Where(p => p.On <= to)], household.Latest).Used;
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
        SignalFinder.Find(flows[..2], records, new Dictionary<Guid, DateOnly>());

        var (off, on) = (Time(false), Time(true));

        TestContext.Current.TestOutputHelper?.WriteLine($"ten years: {off.TotalMilliseconds:0} ms as it was, {on.TotalMilliseconds:0} ms with this");
        Assert.True(on < TimeSpan.FromSeconds(3), $"It took {on}.");

        TimeSpan Time(bool isOn)
        {
            var timer = Stopwatch.StartNew();
            SignalFinder.Find(flows, records, new Dictionary<Guid, DateOnly>(), isOn: isOn);
            return timer.Elapsed;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_large_household_is_quick(bool areAllLarge)
    {
        var random = new Random(1);
        // Two years of 34 a day in 40 flows, one in twelve of them $200 or more; or all of them, which no household has.
        var flows = Enumerable.Range(0, 40).Select(f => Out([.. Enumerable.Range(0, 625).Select(i => Paid(Today.AddDays(-1 - random.Next(728)),
            areAllLarge || random.Next(12) == 0 ? -random.Next(200_00, 2_000_00) : -random.Next(5_00, 200_00), $"Shop {(char)('A' + random.Next(26))}{(char)('A' + random.Next(26))} {i}"))]) with { Name = $"{f}" }).ToList();
        List<Payment> records = [.. flows.SelectMany(f => f.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)];
        SignalFinder.Find(flows[..2], records, new Dictionary<Guid, DateOnly>());
        var timer = Stopwatch.StartNew();

        SignalFinder.Find(flows, records, new Dictionary<Guid, DateOnly>());

        TestContext.Current.TestOutputHelper?.WriteLine($"25,000 payments: {timer.ElapsedMilliseconds} ms");
        // The second takes about one by itself, and more while the other tests run.
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(areAllLarge ? 5 : 2), $"It took {timer.Elapsed}.");
    }
}
