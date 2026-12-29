using System.Reflection;
using System.Text.RegularExpressions;
using Foyer;
using Foyer.Tests;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;
using Prospera.Server.Web;
using static Prospera.UnitTests.Forecasting.Sample;
using Flow = Prospera.Forecasting.Flow;
using FlowKind = Prospera.Forecasting.FlowKind;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests.Settings;

/// <summary>What the settings of budgets, bills, transfers and forecasts do. Those that need the records are in the integration tests.</summary>
public class PlanningSettingsTests
{
    private static readonly Guid Everyday = Guid.NewGuid(), Savings = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static HomeChoices With<T>(Setting<T> setting, T value) where T : notnull => Usual.Of(new Chosen().With(setting, value));

    /// <summary>What Prospera did before any of it could be chosen, in figures. A change here changes what a home that has chosen nothing sees.</summary>
    [Fact]
    public void The_usual_values_are_what_prospera_always_did()
    {
        Assert.Equal(new PaymentMatch(4, 7, 6, 14, 5, 3), Usual.Match);
        Assert.Equal(new TransferRules(3, 10, 33, 14, 60, 3), Usual.Transfers);
        Assert.Equal(new AmountsAlike(5, 25), Usual.Alike);
        Assert.Equal(new YearDay(7, 1), Usual.Rises);
        Assert.Equal(new WhatIfStarts(50, 800, 600, 60, 20, 5), WhatIfStarts.Of(Usual.Home));
        Assert.Equal([1, 5, 10, 30], Horizons.Offered(Usual.Home));
        Assert.Equal(1_000_00, PlanBuilder.LeastOnceOf(Usual.Home));
        Assert.Equal((35, 35, 35), (Usual.Home.Get(ProsperaSettings.SafeWindow), Usual.Home.Get(ProsperaSettings.MissedFor), Usual.Home.Get(ProsperaSettings.RecurringAhead)));
        Assert.Equal((40, 16, 2), (Usual.Home.Get(ProsperaSettings.ForecastsRemembered), Usual.Home.Get(ProsperaSettings.ForecastMemory), Usual.Home.Get(ProsperaSettings.ForecastsAtOnce)));
        Assert.Equal(("joint", "week", "cash", "0", "1"),
            (ProsperaSettings.BudgetOpens.Usually(), ProsperaSettings.BudgetPeriod.Usually(), ProsperaSettings.FirstGraph.Usually(), ProsperaSettings.EachPerson.Usually(), ProsperaSettings.LikelyRange.Usually()));
        Assert.Equal("prospera.each-person", ProsperaSettings.EachPerson.Cookie);
    }

    /// <summary>Each pair where one has to be no less than the other, at the worst both may be.</summary>
    [Fact]
    public void No_choice_breaks_a_rule_between_two()
    {
        Assert.True(Least(ProsperaSettings.LateFor) >= Most(ProsperaSettings.MatchAfter), "A payment could pay what was already called missed.");
        Assert.True(Least(ProsperaSettings.MissedFor) > Most(ProsperaSettings.LateFor), "What was missed could never be warned of.");
        Assert.True(Least(ProsperaSettings.FoundAmount) >= Most(ProsperaSettings.MatchAmount), "Amounts could be the same and still too different to find.");
        Assert.True(Least(ProsperaSettings.TransferWaits) > Most(ProsperaSettings.TransferApart), "One side could be waited for less long than two are looked for.");
        Assert.True(Least(ProsperaSettings.SettleOlder) > Most(ProsperaSettings.SettleBefore), "Older purchases could be fewer.");
        Assert.True(Least(ProsperaSettings.RecurringAhead) > 7 && Least(ProsperaSettings.RecurringAhead) >= Most(ProsperaSettings.MatchBefore), "The longer list could be the shorter one.");
        Assert.True(Most(ProsperaSettings.Horizons) == Horizons.Longest);
        Assert.True(Least(ProsperaSettings.OneOffSize) * 100L >= RecentPayments.LeastToSpreadCents, "One could be left out that has no buttons to put it back.");

        static int Least(Setting setting) => setting.Least;
        static int Most(Setting setting) => setting.Most;
    }

    private static OccurrenceState Paid(HomeChoices home, int after, long cents = -100_00, bool toLoan = false) => Assert.Single(OccurrenceMatcher.Match(
        [new(Guid.NewGuid(), new(2026, 12, 12), -100_00, false, Everyday, "WATER", ToLoan: toLoan)], [new(Guid.NewGuid(), Everyday, new DateOnly(2026, 12, 12).AddDays(after), cents, "WATER CO")], [], Today, PaymentMatch.Of(home))).State;

    [Fact, Setting("prospera.match_before")]
    public void A_payment_can_be_as_early_as_chosen()
    {
        Assert.Equal(OccurrenceState.Late, Paid(Usual.Home, -9));
        Assert.Equal(OccurrenceState.Paid, Paid(With(ProsperaSettings.MatchBefore, 9), -9));
        Assert.Equal(OccurrenceState.Late, Paid(With(ProsperaSettings.MatchBefore, 9), -10));
    }

    [Fact, Setting("prospera.match_loan_before")]
    public void A_loan_repayment_can_be_as_early_as_chosen()
    {
        var home = With(ProsperaSettings.MatchLoanBefore, 10);

        Assert.Equal((OccurrenceState.Late, OccurrenceState.Paid, OccurrenceState.Late), (Paid(Usual.Home, -10, toLoan: true), Paid(home, -10, toLoan: true), Paid(home, -10)));
    }

    [Fact, Setting("prospera.match_after")]
    public void A_payment_can_come_as_late_as_chosen()
    {
        Assert.Equal(OccurrenceState.Paid, Paid(Usual.Home, 6));
        Assert.Equal((OccurrenceState.Paid, OccurrenceState.Late), (Paid(With(ProsperaSettings.MatchAfter, 2), 2), Paid(With(ProsperaSettings.MatchAfter, 2), 3)));
    }

    [Fact, Setting("prospera.match_amount")]
    public void An_amount_can_differ_by_as_much_as_chosen()
    {
        Assert.Equal((OccurrenceState.Paid, OccurrenceState.Late), (Paid(Usual.Home, 0, -105_00), Paid(Usual.Home, 0, -112_00)));
        Assert.Equal((OccurrenceState.Paid, OccurrenceState.Late), (Paid(With(ProsperaSettings.MatchAmount, 12), 0, -112_00), Paid(With(ProsperaSettings.MatchAmount, 12), 0, -112_01)));
        Assert.Equal((OccurrenceState.Paid, OccurrenceState.Late), (Paid(With(ProsperaSettings.MatchAmount, 0), 0), Paid(With(ProsperaSettings.MatchAmount, 0), 0, -100_01)));
    }

    [Fact, Setting("prospera.late_for")]
    public void What_isnt_paid_is_late_for_as_long_as_chosen()
    {
        var rules = PaymentMatch.Of(With(ProsperaSettings.LateFor, 20));

        Assert.Equal((OccurrenceState.Late, OccurrenceState.Missed), (OccurrenceMatcher.Unpaid(Today.AddDays(-20), Today, rules), OccurrenceMatcher.Unpaid(Today.AddDays(-21), Today, rules)));
        Assert.Equal(OccurrenceState.Missed, OccurrenceMatcher.Unpaid(Today.AddDays(-20), Today, Usual.Match));
    }

    /// <summary>What is given for one period must hold for any other, or a bill would be paid on one page and not on the next.</summary>
    [Fact]
    public void What_pays_a_bill_doesnt_depend_on_the_period_looked_at_whatever_is_chosen()
    {
        var random = new Random(4711);
        foreach (var early in new[] { 0, 4, 14 })
        {
            var match = Usual.Match with { DaysBefore = early, LoanDaysBefore = 14 - early, DaysAfter = 6, AmountPercent = 20 };
            for (var round = 0; round < 40; round++)
            {
                var every = random.Next(2) == 0 ? 7 : 14;
                ItemDue[] dues = [.. Enumerable.Range(0, 80).Select(i => new ItemDue(Everyday, new DateOnly(2026, 1, 1).AddDays(i * every), -100_00, false, Everyday, "WATER"))];
                Server.Recurring.Candidate[] paid = [.. Enumerable.Range(0, 90).Select(_ => new Server.Recurring.Candidate(Guid.NewGuid(), Everyday, new DateOnly(2026, 1, 1).AddDays(random.Next(80 * every)), -100_00, "WATER"))];
                var whole = OccurrenceMatcher.Match(dues, paid, [], new(2030, 1, 1), match).ToDictionary(o => o.Due);
                var (from, to) = (dues[36].Due, dues[44].Due);
                var part = OccurrenceMatcher.Match([.. dues.Where(d => d.Due >= from.AddDays(-match.Margin) && d.Due <= to.AddDays(match.Margin))], paid, [], new(2030, 1, 1), match);
                foreach (var one in part.Where(o => o.Due >= from && o.Due <= to)) Assert.Equal(whole[one.Due], one);
            }
        }
    }

    [Fact, Setting("prospera.recurring_found")]
    public void A_bill_is_suggested_when_its_amounts_are_as_alike_as_chosen()
    {
        Seen[] history = [.. new[] { -100_00, -140_00, -100_00, -60_00 }.Select((cents, i) => new Seen(Everyday, new DateOnly(2026, 9, 12).AddMonths(i), cents, "WATER"))];

        Assert.Empty(RecurringDetector.Suggest(history, Usual.Alike));
        Assert.Single(RecurringDetector.Suggest(history, AmountsAlike.Of(With(ProsperaSettings.FoundAmount, 45))));
    }

    [Fact, Setting("prospera.transfer_apart")]
    public void The_two_sides_of_a_transfer_can_be_as_far_apart_as_chosen()
    {
        Server.Transactions.Candidate[] sides = [new(Guid.NewGuid(), Everyday, new(2026, 12, 1), -500_00), new(Guid.NewGuid(), Savings, new(2026, 12, 6), 500_00)];

        Assert.Empty(TransferMatcher.Suggest(sides, Usual.Transfers.DaysApart));
        // Further apart than usual, so "Confirm all" leaves it to be confirmed by itself.
        Assert.False(Assert.Single(TransferMatcher.Suggest(sides, TransferRules.Of(With(ProsperaSettings.TransferApart, 5)).DaysApart)).Unambiguous);
        Assert.True(Assert.Single(TransferMatcher.Suggest([sides[0], sides[1] with { Date = new(2026, 12, 4) }], 5)).Unambiguous);
        Assert.Equal(5, PaymentMatch.Of(With(ProsperaSettings.TransferApart, 5)).DaysApart);
    }

    [Fact, Setting("prospera.through_apart")]
    public void Money_can_stay_as_long_as_chosen_and_be_asked_about_as_gone_straight_through()
    {
        ThroughRow[] rows = [new(Guid.NewGuid(), Everyday, new(2026, 12, 1), 13_50, "ALEXANDRA M EXAMPLELifeline", ThroughHold.None), new(Guid.NewGuid(), Everyday, new(2026, 12, 7), -13_50, "ONLINE D7217 Lifeline", ThroughHold.None)];
        var words = new StraightThroughWords([rows[0].Description]);

        Assert.Empty(Find(ProsperaSettings.ThroughApart.Usually()));
        // Further apart than usual, so a person says.
        Assert.Equal(ThroughDoubt.Days, Assert.Single(Find(With(ProsperaSettings.ThroughApart, 7).Get(ProsperaSettings.ThroughApart))).Doubt);

        IReadOnlyList<ThroughPair> Find(int days) => StraightThroughMatcher.Find(rows, words, days, new Dictionary<Guid, DateOnly>());
    }

    private static MarkedSide Out(int day, long cents) => new(Guid.NewGuid(), new DateOnly(2026, 12, day), cents, Everyday, Savings, false);

    [Fact, Setting("prospera.transfer_waits")]
    public void Money_can_take_as_long_to_arrive_as_chosen()
    {
        MarkedSide[] sides = [Out(1, 500_00), Out(10, 500_00) with { Arrived = true }];

        Assert.Single(BothSides.Join(sides, Usual.Transfers));
        Assert.Equal(2, BothSides.Join(sides, TransferRules.Of(With(ProsperaSettings.TransferWaits, 8))).Count);
        Assert.Equal(20, TransferRules.Of(With(ProsperaSettings.TransferWaits, 20)).WaitingDays);
    }

    /// <summary>The 1st's never arrived, and the 15th's was only seen where it arrived. Nobody said that they are one.</summary>
    [Fact]
    public void Two_payments_a_fortnight_apart_stay_two_however_long_money_may_take()
    {
        MarkedSide[] sides = [Out(1, 500_00), Out(15, 500_00) with { Arrived = true }];

        Assert.Equal(2, BothSides.Join(sides, TransferRules.Of(With(ProsperaSettings.TransferWaits, 20))).Count);
    }

    [Fact]
    public void Looking_nearer_hides_no_rival_of_a_suggestion()
    {
        var rules = TransferRules.Of(With(ProsperaSettings.TransferApart, 2));
        Server.Transactions.Candidate[] sides = [new(Guid.NewGuid(), Everyday, new(2026, 12, 1), -500_00), new(Guid.NewGuid(), Savings, new(2026, 12, 2), 500_00), new(Guid.NewGuid(), Savings, new(2026, 12, 4), 500_00)];

        var one = Assert.Single(TransferMatcher.Suggest(sides, rules.DaysApart, rules.RivalDays));

        Assert.Equal((sides[1].Id, false), (one.InId, one.Unambiguous));
    }

    [Fact]
    public void Every_setting_with_a_say_in_what_is_linked_by_itself_says_so()
    {
        Setting[] with = [ProsperaSettings.MatchBefore, ProsperaSettings.MatchLoanBefore, ProsperaSettings.MatchAfter, ProsperaSettings.MatchAmount, ProsperaSettings.TransferApart, ProsperaSettings.TransferWaits, ProsperaSettings.TransferFee, ProsperaSettings.SettleBefore];

        Assert.All(with, s => Assert.EndsWith(ProsperaSettings.Alone, s.Description, StringComparison.Ordinal));
    }

    [Fact, Setting("prospera.transfer_fee")]
    public void What_didnt_arrive_is_a_fee_up_to_the_part_chosen()
    {
        MarkedSide[] sides = [Out(1, 1000_00), Out(2, 960_00) with { Arrived = true }];

        Assert.Equal((0, 40_00), Of(Usual.Transfers));
        Assert.Equal((40_00, 0), Of(TransferRules.Of(With(ProsperaSettings.TransferFee, 25))));

        (long Fee, long Waiting) Of(TransferRules rules) => Assert.Single(BothSides.Join(sides, rules)) is var move ? (move.FeeCents, move.WaitingCents) : default;
    }

    [Fact, Setting("prospera.horizons")]
    public void Forecasts_offer_the_years_chosen()
    {
        var home = With<IReadOnlyList<int>>(ProsperaSettings.Horizons, [15, 3, 3, 20, 2, 25]);

        // The shortest first, each once, and no more than there is room for.
        Assert.Equal([2, 3, 15, 20], Horizons.Offered(home));
        Assert.Equal("2, 3, 15 or 20 years", Horizons.Words(Horizons.Offered(home)));
        Assert.Equal((15, 0, 0), (ForecastAsk.YearsOf("15", home), ForecastAsk.YearsOf("10", home), ForecastAsk.YearsOf("25", home)));
        Assert.Equal("1 year", Horizons.Words(Horizons.Offered(With<IReadOnlyList<int>>(ProsperaSettings.Horizons, [1]))));
    }

    /// <summary>Groceries of $100 to $300 a fortnight, and one of $450: plain enough for all but the most careful.</summary>
    [Fact, Setting("prospera.unusual_caution")]
    public void How_much_is_left_out_is_chosen()
    {
        long[] sizes = [-100_00, -150_00, -200_00, -250_00, -300_00];
        List<Payment> payments = [.. Enumerable.Range(0, 50).Select(i => new Payment(Guid.NewGuid(), Everyday, Today.AddDays((-14 * i) - 3), sizes[i % 5], "Any Market")), new(Guid.NewGuid(), Everyday, Today.AddDays(-30), -450_00, "A party")];
        var flow = new Prospera.Server.Forecasts.Signals.PaymentFlow("groceries", true, payments, new(Today.AddDays(-91), Today.AddDays(-1)), Today.AddDays(-728));

        Assert.Equal((1, 0, 1), (LeftOut(Usual.Home), LeftOut(With(ProsperaSettings.UnusualCaution, "OnlyWhatIsPlain")), LeftOut(With(ProsperaSettings.UnusualCaution, "More"))));

        int LeftOut(HomeChoices home) => Prospera.Server.Forecasts.Signals.SignalFinder.Find([flow], payments, PlanBuilder.CautionOf(home)).Flows[0].LeftOut.Count;
    }

    /// <summary>
    /// $50 of fuel a week, $650 over the weeks, and $900 for tyres last month. Four weeks of the rest are $200, so only the size decides whether the tyres are a one-off, to the cent.
    /// </summary>
    [Fact, Setting("prospera.one_off_size")]
    public void From_what_size_a_large_one_off_is_left_out_is_chosen()
    {
        Payment tyres = new(Guid.NewGuid(), Everyday, Today.AddDays(-30), -900_00, "Any Tyres");
        List<Payment> fuel = [.. Enumerable.Range(0, 104).Select(i => new Payment(Guid.NewGuid(), Everyday, Today.AddDays((-7 * i) - 3), -50_00, "Any Fuel"))];

        Assert.Equal((-1_550_00, -650_00, -1_550_00), (Goes(1_000, tyres), Goes(900, tyres), Goes(901, tyres)));
        // The same amount on the account a year ago, whatever it was for, is one like it: a yearly bill can change its name.
        Assert.Equal(-1_550_00, Goes(900, tyres, tyres with { Id = Guid.NewGuid(), On = Today.AddDays(-395), Text = "Any Garage" }));

        long Goes(int size, params Payment[] others)
        {
            List<Payment> all = [.. fuel, .. others];
            var flow = new Prospera.Server.Forecasts.Signals.PaymentFlow("car", true, all, new(Today.AddDays(-91), Today.AddDays(-1)), Today.AddDays(-728));
            return Prospera.Server.Forecasts.Signals.SignalFinder.Find([flow], [.. others], isOn: false, leastOnce: PlanBuilder.LeastOnceOf(With(ProsperaSettings.OneOffSize, size))).Flows[0].Goes.Cents;
        }
    }

    /// <summary>
    /// Four transfers of $900 in the year, two of them in these weeks. As large ones they count for as often as they came: $3,600 a year is $900 for 13 weeks of 52. Otherwise both count, $1,800.
    /// </summary>
    [Fact, Setting("prospera.one_off_size")]
    public void A_few_transfers_a_year_go_by_the_same_size()
    {
        List<Payment> moves = [.. new[] { 330, 200, 80, 20 }.Select(d => new Payment(Guid.NewGuid(), Everyday, Today.AddDays(-d), 900_00, ""))];
        var flow = new Prospera.Server.Forecasts.Signals.PaymentFlow("saved", false, moves, new(Today.AddDays(-91), Today.AddDays(-1)), Today.AddDays(-728), IsTransfer: true);

        Assert.Equal((1_800_00, 900_00), (Goes(1_000), Goes(500)));

        long Goes(int size) => Prospera.Server.Forecasts.Signals.SignalFinder.Find([flow], [], isOn: false, leastOnce: PlanBuilder.LeastOnceOf(With(ProsperaSettings.OneOffSize, size))).Flows[0].Goes.Cents;
    }

    [Fact, Setting("prospera.index_month"), Setting("prospera.index_day")]
    public void Prices_rise_on_the_day_chosen()
    {
        var home = Usual.Of(new Chosen().With(ProsperaSettings.IndexMonth, "2").With(ProsperaSettings.IndexDay, 15));
        Flow bill = Flow(FlowKind.Bill, 100_00, new(Frequency.Monthly, D(2027, 1, 20))) with { Index = Prospera.Forecasting.Indexation.Inflation };

        Assert.Equal([-100_00, -100_00, -100_00, -100_00, -100_00, -100_00, -110_00], Charged(Usual.Rises));
        Assert.Equal([-100_00, -110_00, -110_00, -110_00, -110_00, -110_00, -110_00], Charged(PlanBuilder.RisesOn(home)));

        long[] Charged(YearDay rises)
        {
            var result = Forecaster.Run(Forecasting.Sample.Of(D(2026, 12, 25), D(2027, 7, 31), Account(Cash, AccountType.Cash, 100_000_00)) with { Flows = [bill], Assumptions = new(rises, InflationBp: 1000) });
            AssertAddsUp(result);
            return [.. result.Amounts(EventKind.BillOut)];
        }
    }

    /// <summary>However the day is chosen, a year has one rise in it, and the figures add up from any start.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 28)]
    [InlineData(12, 28)]
    public void A_year_has_one_rise(int month, int day)
    {
        foreach (var start in new[] { D(2027, 1, 1), D(2027, 2, 28), D(2027, 7, 1), D(2027, 12, 28), D(2027, 12, 31) })
        {
            var plan = Forecasting.Sample.Of(start, start.AddYears(3), Account(Cash, AccountType.Cash, 100_000_00)) with
            {
                Flows = [Flow(FlowKind.Bill, 100_00, new(Frequency.Monthly, start.AddDays(3))) with { Index = Prospera.Forecasting.Indexation.Inflation }], Assumptions = new(new(month, day), InflationBp: 1000),
            };
            var result = Forecaster.Run(plan);

            AssertAddsUp(result);
            // One for each time the day has come since the start, which is not one itself.
            long[] after = [-100_00, -110_00, -121_00, -133_10];
            Assert.All(result.Events.Where(e => e.Kind == EventKind.BillOut), e => Assert.Equal(after[Enumerable.Range(start.Year, 5).Count(y => D(y, month, day) is var rise && rise > start && rise <= e.Date)], e.AmountCents));
        }
    }

    [Fact, Setting("prospera.what_if_rate"), Setting("prospera.loan_guess_car"), Setting("prospera.loan_guess_home"), Setting("prospera.what_if_car_months"), Setting("prospera.what_if_deposit"), Setting("prospera.what_if_costs")]
    public void A_what_if_starts_with_the_figures_chosen()
    {
        var home = Usual.Of(new Chosen().With(ProsperaSettings.WhatIfRate, "150").With(ProsperaSettings.CarLoanGuess, 9).With(ProsperaSettings.HomeLoanGuess, 7).With(ProsperaSettings.WhatIfCarMonths, 36)
            .With(ProsperaSettings.WhatIfDeposit, 10).With(ProsperaSettings.WhatIfCosts, 4));

        Assert.Equal(new WhatIfStarts(150, 900, 700, 36, 10, 4), WhatIfStarts.Of(home));
    }

    [Fact, Setting("prospera.forecasts_at_once")]
    public async Task No_more_forecasts_run_at_once_than_chosen_nor_than_there_are_processors()
    {
        var chosen = new Chosen().With(ProsperaSettings.ForecastsAtOnce, 1);
        var side = new SideBySide(Usual.Of(chosen));
        var (now, most) = (0, 0);
        var gate = new Lock();

        Assert.Equal(1, await MostAsync());
        // A change is in use from the next piece of work on.
        chosen.With(ProsperaSettings.ForecastsAtOnce, 8);
        Assert.InRange(await MostAsync(), 1, Math.Min(8, Environment.ProcessorCount));
        // What fails gives its turn back.
        chosen.With(ProsperaSettings.ForecastsAtOnce, 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => side.RunAsync<int>(() => throw new InvalidOperationException()));
        Assert.Equal(1, await MostAsync());

        async Task<int> MostAsync()
        {
            most = 0;
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => side.RunAsync(() =>
            {
                lock (gate) most = Math.Max(most, ++now);
                Thread.Sleep(5);
                lock (gate) now--;
                return 0;
            }))).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            return most;
        }
    }

    [Theory]
    [InlineData(7, "a week", "week", "1 week")]
    [InlineData(35, "five weeks", "five weeks", "5 weeks")]
    [InlineData(91, "13 weeks", "13 weeks", "13 weeks")]
    [InlineData(40, "40 days", "40 days", "40 days")]
    [InlineData(1, "1 day", "day", "1 day")]
    public void A_number_of_days_is_said_in_weeks_when_it_is_whole_ones(int days, string of, string next, string brief) =>
        Assert.Equal((of, next, brief), (SpanText.Of(days), SpanText.Next(days), SpanText.Short(days)));

    /// <summary>One that is added later is in it too, or this says so: an answer that is remembered would be shown after it changed.</summary>
    [Fact]
    public void Every_setting_is_part_of_what_remembered_answers_go_by()
    {
        var usual = Usual.Home.InForce();
        foreach (var setting in ProsperaSettings.All)
        {
            var other = new Changed(setting);
            Assert.True(usual != new HomeChoices(other).InForce(), $"{setting.Id} could change without anyone being shown it.");
            Assert.Equal(usual, new HomeChoices(new Chosen()).InForce());
        }
    }

    /// <summary>What two people can choose differently can't be read for the home, where what is worked out is for both.</summary>
    [Fact]
    public void What_can_be_a_persons_own_is_refused_where_answers_are_shared()
    {
        Assert.Throws<InvalidOperationException>(() => Usual.Home.Get(ProsperaSettings.EachPerson));
        Assert.Throws<InvalidOperationException>(() => Usual.Home.Get(ProsperaSettings.FirstGraph));
        Assert.Equal(35, Usual.Home.Get(ProsperaSettings.SafeWindow));
    }

    /// <summary>
    /// A remembered answer is worked out with nobody asking, and shown to everyone. Nothing that works one out may take the settings themselves, only <see cref="HomeChoices"/>, which refuses what
    /// can be a person's own. It starts from what the code that asks the memory gets for the work, and goes through all that those are made with.
    /// </summary>
    [Fact]
    public void Nothing_that_works_out_a_remembered_answer_reads_the_settings_another_way()
    {
        var code = typeof(HomeChoices).Assembly;
        var asks = Directory.EnumerateFiles(Path.Combine(Root(), "src", "Modules", "Prospera"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText).Where(t => t.Contains("memory.AskAsync<", StringComparison.Ordinal)).ToList();
        Type[] first = [.. asks.SelectMany(t => Regex.Matches(t, @"services\.GetRequiredService<(\w+)>").Select(m => m.Groups[1].Value)).Distinct().Select(n => code.GetTypes().Single(t => t.Name == n))];
        Assert.Contains(typeof(ForecastRunner), first);

        var seen = new HashSet<Type>();
        var next = new Queue<Type>(first);
        while (next.TryDequeue(out var type))
        {
            // These have been looked at: the memory goes by every setting in force, and only HomeChoices reads one.
            if (type == typeof(HomeChoices) || type == typeof(HouseholdMemory) || type.Assembly != code || !seen.Add(type)) continue;
            foreach (var needs in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
            {
                Assert.True(needs != typeof(ISettings) && needs != typeof(IServiceProvider), $"{type.Name} takes {needs.Name}, and works out answers that are remembered. Take HomeChoices.");
                next.Enqueue(needs);
            }
        }

        Assert.Contains(typeof(PlanBuilder), seen);
        Assert.Contains(typeof(RecurringOccurrences), seen);

        static string Root()
        {
            var at = new DirectoryInfo(AppContext.BaseDirectory);
            while (!Directory.Exists(Path.Combine(at!.FullName, "src", "Modules"))) at = at.Parent;
            return at.FullName;
        }
    }

    /// <summary>What is usual, but for one setting, of whatever kind.</summary>
    private sealed class Changed(Setting changed) : ISettings
    {
        private static readonly Chosen Rest = new();

        public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Id != changed.Id ? Rest.Get(setting, whom) : (T)(object)(Rest.Get(setting, whom) switch
        {
            bool b => !b,
            int i => i + 1,
            string s => s + "x",
            TimeSpan t => t + TimeSpan.FromMinutes(1),
            TimeOnly t => t.AddMinutes(1),
            DayOfWeek d => (DayOfWeek)(((int)d + 1) % 7),
            IReadOnlyList<int> many => (IReadOnlyList<int>)[.. many, 2],
            IReadOnlyList<string> many => (IReadOnlyList<string>)[.. many, "x"],
            _ => throw new InvalidOperationException($"Say here how {setting.Id} can differ."),
        });
    }
}
