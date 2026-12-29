using System.Text;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>What a person says of a payment decides before any rule, and changes nothing else.</summary>
public class AnswerTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static readonly Weeks Recent = new(Today.AddDays(-91), Today.AddDays(-1));
    private static readonly Guid Everyday = Guid.NewGuid();
    private static int ids;

    private static Payment Paid(DateOnly on, long cents, string text = "Any Shop") => new(new(++ids, 0, 0, new byte[8]), Everyday, on, cents, text);

    private static IEnumerable<Payment> Weekly(int from, int to, long cents, string text = "Any Shop") => Enumerable.Range(to, from - to).Select(w => Paid(Today.AddDays((-7 * w) - 3), cents, text));

    private static PaymentFlow Out(IEnumerable<Payment> payments, int weeks = 104) => new("any", true, [.. payments], Recent, Today.AddDays(-7 * weeks));

    private static PaymentFlow Moved(IEnumerable<Payment> payments, int weeks = 104) => Out(payments, weeks) with { MoneyOut = false, IsTransfer = true };

    private static HouseholdSignals Find(IReadOnlyList<PaymentFlow> flows, bool isOn, params (Payment Of, PaymentSaid Said)[] answers) =>
        SignalFinder.Find(flows, [.. flows.Where(f => !f.IsTransfer).SelectMany(f => f.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)], isOn: isOn,
            answers: answers.ToDictionary(a => a.Of.Id, a => a.Said));

    private static FlowSignal One(PaymentFlow flow, bool isOn, params (Payment Of, PaymentSaid Said)[] answers) => Find([flow], isOn, answers).Flows[0];

    /// <summary>
    /// 3,000 awkward households, each asked four ways. An answer about something that isn't there changes nothing, to the cent, turned on or off. "One-off" is as if the payment had never been. "Will
    /// happen again" changes nothing where the payment counts already, and otherwise adds a part of it and touches no other.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_answer_changes_that_payment_and_nothing_else(bool isOn)
    {
        long[] sizes = [20_00, 134_00, 150_00, 200_00, 210_00, 300_00, 900_00, 1_000_00, 1_010_00, 1_400_00, 2_000_00, 3_000_00, 5_000_00];
        string[] words = ["MARKET", "ROOFER", "MARKET MAY 12", "FENCE CO"];
        var (again, already) = (0, 0);
        for (var seed = 0; seed < 3_000; seed++)
        {
            var random = new Random(seed);
            var since = Today.AddDays(-(7 * random.Next(2, 120)) - random.Next(7));
            var weeks = new Weeks(Today.AddDays(-7 * Math.Min(13, (Today.DayNumber - since.DayNumber) / 7)), Today.AddDays(-1));
            IReadOnlyList<Payment> Some(int most, int sign) => [.. Enumerable.Range(0, random.Next(1, most)).Select(_ =>
                Paid(Today.AddDays(-1 - random.Next(Today.DayNumber - since.DayNumber)), (random.Next(9) == 0 && sign < 0 ? 1 : sign) * sizes[random.Next(sizes.Length)] * (100 + random.Next(3)) / 100, words[random.Next(4)]))];
            List<PaymentFlow> flows = [new("out", true, Some(40, -1), weeks, since, Group: "o"), new("more", true, Some(20, -1), weeks, since, Group: "o"), new("moved", false, Some(20, 1), weeks, since, IsTransfer: true)];
            var plain = Find(flows, isOn);
            Same(plain, Find(flows, isOn, (Paid(Today.AddDays(-5), -900_00), PaymentSaid.OneOff), (Paid(Today.AddDays(-5), 900_00), PaymentSaid.Again)), $"{seed}, another's");

            var at = random.Next(3);
            var one = flows[at].Payments[random.Next(flows[at].Payments.Count)];
            Same(Find([.. flows.Select(f => f with { Payments = [.. f.Payments.Where(p => p != one)] })], isOn), Find(flows, isOn, (one, PaymentSaid.OneOff)), $"{seed}, one-off");

            // One that was left out, where there is any.
            if (plain.Flows.Select((f, i) => (f, i)).FirstOrDefault(f => f.f.LeftOut.Count > 0) is { f: { } its } found) (at, one) = (found.i, its.LeftOut[0].Payment);
            var with = Find(flows, isOn, (one, PaymentSaid.Again));
            if (one.On < weeks.From || plain.Flows[at].Goes.Counted.ContainsKey(one.Id))
            {
                Same(plain, with, $"{seed}, counted already");
                already++;
                continue;
            }

            again++;
            var (before, after) = (plain.Flows[at], with.Flows[at]);
            Assert.All(before.Goes.Counted, c => Assert.Equal(c.Value, after.Goes.Counted[c.Key]));
            var added = after.Goes.Cents - before.Goes.Cents;
            Assert.True(Math.Sign(added) == Math.Sign(one.Cents) && Math.Abs(added) <= Math.Abs(one.Cents), $"{seed}: {added} of {one.Cents}");
            Assert.DoesNotContain(after.LeftOut, l => l.Payment.Id == one.Id);
            Assert.Equal((one, PaymentSaid.Again, added), Assert.Single(after.Answered!) is var said ? (said.Payment, said.Said, said.Cents) : default);
        }

        Assert.True(Math.Min(again, already) > 100, $"{again} and {already}");

        static void Same(HouseholdSignals one, HouseholdSignals other, string which)
        {
            Assert.True(one.Used == other.Used, which);
            foreach (var (a, b) in one.Flows.Zip(other.Flows))
            {
                Assert.True(a.Goes.Cents == b.Goes.Cents, $"{which}: {a.Goes.Cents} and {b.Goes.Cents}");
                Assert.True(a.Goes.Once.Order().SequenceEqual(b.Goes.Once.Order()) && a.LeftOut.Select(l => l.Payment.Id).SequenceEqual(b.LeftOut.Select(l => l.Payment.Id)), which);
            }
        }
    }

    /// <summary>One is left out by what is usual for its flow, one by the rule there was, one by the large ones of a year. Each counts as often as nothing like it came: once in the year.</summary>
    [Fact]
    public void What_was_left_out_counts_for_a_quarter_when_it_will_happen_again()
    {
        var (service, car) = (Paid(Today.AddDays(-20), -900_00, "Any Motors"), Paid(Today.AddDays(-20), -20_000_00, "Any Dealer"));
        Payment[] fuel = [.. Weekly(104, 0, -60_00)];

        Assert.Equal((-13 * 60_00, 900_00), (One(Out([.. fuel, service]), true).Goes.Cents, One(Out([.. fuel, service]), true).Goes.Once.Single()));
        Assert.Equal(-(13 * 60_00) - 225_00, One(Out([.. fuel, service]), true, (service, PaymentSaid.Again)).Goes.Cents);
        // Turned off too, where only the very large ones are left out.
        Assert.Equal(-(13 * 60_00) - 5_000_00, One(Out([.. fuel, car]), false, (car, PaymentSaid.Again)).Goes.Cents);
        Assert.Empty(One(Out([.. fuel, car]), false, (car, PaymentSaid.Again)).Goes.Once);
        // With half a year of records it came once in that: 91 of 182 days.
        Assert.Equal(-(13 * 60_00) - 450_00, One(Out([.. Weekly(26, 0, -60_00), service], 26), true, (service, PaymentSaid.Again)).Goes.Cents);

        var (saved, boat) = (Weekly(104, 0, 100_00).ToList(), Paid(Today.AddDays(-30), 8_000_00));
        Assert.Equal((13 * 100_00) + 2_000_00, One(Moved([.. saved, boat]), true, (boat, PaymentSaid.Again)).Goes.Cents);
        Assert.Equal(13 * 100_00, One(Moved([.. saved, boat]), true).Goes.Cents);
    }

    /// <summary>What counts already, a yearly bill or one of a few large withdrawals, doesn't once it was a one-off, and what was like it goes by itself.</summary>
    [Fact]
    public void What_counted_does_not_once_it_was_a_one_off()
    {
        var (last, now) = (Paid(Today.AddDays(-380), -1_200_00, "Any Insurer"), Paid(Today.AddDays(-16), -1_200_00, "Any Insurer"));
        Payment[] fuel = [.. Weekly(104, 0, -60_00)];
        foreach (var isOn in new[] { true, false })
        {
            Assert.Equal(-(13 * 60_00) - 300_00, One(Out([.. fuel, last, now]), isOn).Goes.Cents);
            var said = One(Out([.. fuel, last, now]), isOn, (now, PaymentSaid.OneOff));
            Assert.Equal((-13 * 60_00, 0, 0), (said.Goes.Cents, said.Goes.Once.Count, said.LeftOut.Count));
            Assert.Equal((now, PaymentSaid.OneOff, 0L), said.Answered![0] is var one ? (one.Payment, one.Said, one.Cents) : default);
        }

        Payment[] large = [Paid(Today.AddDays(-330), 3_000_00), Paid(Today.AddDays(-200), 3_000_00), Paid(Today.AddDays(-80), 3_000_00), Paid(Today.AddDays(-20), 3_000_00)];
        Assert.True(One(Moved(large), true).Goes.IsByYear);
        Assert.False(One(Moved(large), true, (large[3], PaymentSaid.OneOff)).Goes.IsByYear);
    }

    /// <summary>
    /// $900 for the first time in an account's records, in a flow of $60 a week, and again each so many weeks. For each week until it comes again: how far the average is from the truth without an answer,
    /// with "will happen again", and if that counted in every week and not only in the 13 after it. Printed to the file that SIGNALS_ANSWERS names.
    /// </summary>
    [Fact]
    public void Will_happen_again_is_nearer_to_the_truth_in_the_weeks_it_counts()
    {
        var text = new StringBuilder("each | records | in the 13 weeks after: none, again | until it comes again: none, again, always\n");
        foreach (var each in new[] { 26, 52, 104 })
        {
            foreach (var records in new[] { 26, 52, 104 })
            {
                var (truth, none, again, always) = (60_00 + (900_00.0 / each), new List<double>(), new List<double>(), new List<double>());
                for (var after = 0; after < each; after++)
                {
                    var service = Paid(Today.AddDays((-7 * after) - 3), -900_00, "Any Motors");
                    var flow = Out([.. Weekly(records + after, 0, -60_00), service], records + after);
                    none.Add(Math.Abs(One(flow, true).WeeklyCents - truth));
                    again.Add(Math.Abs(One(flow, true, (service, PaymentSaid.Again)).WeeklyCents - truth));
                    always.Add(Math.Abs(60_00 + (900_00.0 / Math.Min(52, records + after)) - truth));
                }

                text.AppendLine($"{each,4} | {records,4} | {none.Take(13).Average() / 100:0.00} {again.Take(13).Average() / 100:0.00} | {none.Average() / 100:0.00} {again.Average() / 100:0.00} {always.Average() / 100:0.00}");
                if (each <= 52) Assert.True(again.Take(13).Average() <= none.Take(13).Average() + 1, text.ToString());
            }
        }

        if (Environment.GetEnvironmentVariable("SIGNALS_ANSWERS") is { Length: > 0 } path) File.WriteAllText(path, text.ToString());
    }

    /// <summary>With short records nobody can tell a one-off from what will come again. Who said it doesn't have to look for older files.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_said_to_happen_again_is_not_unsure(bool isOn)
    {
        var car = Paid(Today.AddDays(-20), -24_000_00, "Any Motors");
        var alone = Out([.. Weekly(14, 0, -100_00), car], 14);

        Assert.Equal([car], One(alone, isOn).Goes.Unsure);
        var said = One(alone, isOn, (car, PaymentSaid.Again));
        Assert.Empty(said.Goes.Unsure);
        Assert.Equal(One(alone, isOn).Goes.Cents, said.Goes.Cents);
        // Without it there are the 13 weeks of $100.
        said = One(alone, isOn, (car, PaymentSaid.OneOff));
        Assert.Equal((-1_300_00, 0, 0), (said.Goes.Cents, said.Goes.Unsure.Count, said.LeftOut.Count));
    }

    /// <summary>Two of the same size, as a deposit and the rest of a price can be: what is said of one is said of that one.</summary>
    [Fact]
    public void Of_two_alike_only_the_one_that_was_answered_is_settled()
    {
        var (car, roof) = (Paid(Today.AddDays(-20), -24_000_00, "Any Motors"), Paid(Today.AddDays(-22), -24_000_00, "Any Roofer"));
        var both = Out([.. Weekly(14, 0, -10_00), car, roof], 14);

        Assert.Empty(One(both, true, (car, PaymentSaid.OneOff), (roof, PaymentSaid.Again)).Goes.Unsure);
        Assert.Equal([roof], One(both, true, (car, PaymentSaid.OneOff)).Goes.Unsure);
    }
}
