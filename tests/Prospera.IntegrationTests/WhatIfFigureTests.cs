using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Case = Prospera.Contracts.V1.ScenarioChange.ChangeOneofCase;

namespace Prospera.IntegrationTests;

/// <summary>
/// What the What if pages say of a change, what the forecast lists for it, and what it makes of net worth, side by side. Each test
/// has a database of its own.
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class WhatIfFigureTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;
    private ProsperaApiClient api = null!;
    private Account everyday = null!, savings = null!, loan = null!, shares = null!;
    private RecurringItem pay = null!, bill = null!, gym = null!;
    private Envelope groceries = null!, health = null!, housing = null!;

    private static readonly Google.Type.Date February = Day(2027, 2, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A loan of $500,000 at 6%, savings at 4% and shares; a salary, a bill of $100 a month, and a budget: $200 a week for
    /// groceries, $100 for health with a gym of $40 a week in it, and $800 for housing, which repays the loan.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        api = new(home.Client);
        var request = home.NewJointAccount(opening: 20_000_000);
        request.Name = "Everyday";
        everyday = await home.AddAsync(request);
        request = home.NewAccount(AccountKind.Savings, 5_000_000);
        request.Name = "Rainy day";
        savings = await home.AddAsync(request);
        await api.SetAccountTermsAsync(new() { AccountId = savings.Id, Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 400 } } } }, Ct);
        request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Home loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        await RepayAsync(0);
        request = home.NewAccount(AccountKind.Shares);
        request.Name = "Index fund";
        shares = await home.AddAsync(request);
        await home.RecordAsync(shares, Day(2026, 12, 1), 1_000_000);
        await api.SetAccountTermsAsync(new() { AccountId = shares.Id, Growth = new() { YearlyRateBp = 700 } }, Ct);

        var (food, fitness, other, earned) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        pay = await ItemAsync(RecurringKind.Income, 600_000, "Salary", Frequency.Monthly, earned, home.Alex.Id);
        await api.SetPayDetailAsync(new() { ItemId = pay.Id, GrossYearlyCents = 9_600_000, NetPerPayCents = 600_000 }, Ct);
        bill = await ItemAsync(RecurringKind.Bill, -10_000, "Internet", Frequency.Monthly, other);
        gym = await ItemAsync(RecurringKind.Bill, -4_000, "Gym", Frequency.Weekly, fitness);
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        groceries = await EnvelopeAsync(new() { Name = "Groceries", WeeklyCents = 20_000, CategoryIds = { food.Id } });
        health = await EnvelopeAsync(new() { Name = "Health", WeeklyCents = 10_000, CategoryIds = { fitness.Id } });
        housing = await EnvelopeAsync(new() { Name = "Housing", WeeklyCents = 80_000, AccountIds = { loan.Id } });
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private async Task RepayAsync(long set) => await api.SetAccountTermsAsync(new()
    {
        AccountId = loan.Id, Version = (await api.GetAccountTermsAsync(loan.Id, Ct)).Version,
        Loan = new()
        {
            Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly,
            FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1, SetRepaymentCents = set,
        },
    }, Ct);

    private Task<RecurringItem> ItemAsync(RecurringKind kind, long cents, string name, Frequency frequency, Category category, string person = "") => api.CreateRecurringItemAsync(new()
    {
        Name = name, Kind = kind, AccountId = everyday.Id, PersonId = person, AmountCents = cents, Frequency = frequency, FirstDue = frequency == Frequency.Weekly ? Day(2026, 12, 30) : Day(2027, 1, 10),
        MatchText = name, CategoryId = category.Id,
    }, Ct);

    private Task<Envelope> EnvelopeAsync(CreateEnvelopeRequest request)
    {
        request.Kind = EnvelopeKind.Spending;
        return home.PostAsync<Envelope>($"/prospera/v1/budgets/{Prospera.Server.Data.BudgetEntity.JointId}/envelopes", request);
    }

    private async Task<Scenario> ScenarioAsync(params ScenarioChange[] changes)
    {
        var scenario = await api.CreateScenarioAsync(new() { Name = "Trying" }, Ct);
        foreach (var change in changes) scenario = await api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, Ct);
        return scenario;
    }

    private async Task<IReadOnlyList<ForecastEvent>> EventsAsync(Scenario? scenario, int years = 1)
    {
        var (all, page) = (new List<ForecastEvent>(), "");
        do
        {
            var request = new ListForecastEventsRequest { Years = years, PageToken = page };
            if (scenario is not null) request.ScenarioIds.Add(scenario.Id);
            var some = await api.ListForecastEventsAsync(request, Ct);
            all.AddRange(some.Events);
            page = some.NextPageToken;
        }
        while (page.Length > 0);
        return all;
    }

    /// <summary>What a week from a Monday takes, by what it is for.</summary>
    private static long Week(IEnumerable<ForecastEvent> events, DateOnly monday, params string[] labels) =>
        -events.Where(e => labels.Contains(e.Label) && e.AccountId.Length > 0 && e.AmountCents < 0 && e.Date.ToDay() >= monday && e.Date.ToDay() <= monday.AddDays(6)).Sum(e => e.AmountCents);

    private static string Words(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ");

    /// <summary>What the page says each change does.</summary>
    private async Task<IReadOnlyList<string>> SaidAsync(Scenario scenario) =>
        [.. Steps().Matches(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1")).Select(m => Words(m.Groups[1].Value).Trim())];

    [GeneratedRegex("""<li id="change-[^>]*>(.*?)</li>""", RegexOptions.Singleline)] private static partial Regex Steps();
    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\$(\d{1,3}(?:,\d{3})*(?:\.\d\d)?)")] private static partial Regex Amounts();

    /// <summary>The amounts in some words, in cents.</summary>
    private static List<long> AmountsIn(string words) => [.. Amounts().Matches(words).Select(m => (long)(decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 100))];

    // Every kind of change: the words, what is listed and the difference.

    /// <param name="Amounts">The amounts in the words.</param>
    /// <param name="Own">The events that the change makes or alters.</param>
    /// <param name="Was">Today's plan's events from the day of the change on.</param>
    /// <param name="Difference">What the page's answer says: better off when it is more than nothing.</param>
    /// <param name="Spared">What an envelope spends less because more of it goes to the loan it repays.</param>
    private sealed record Told(string Words, List<long> Amounts, IReadOnlyList<ForecastEvent> Own, IReadOnlyList<ForecastEvent> Was, long Difference, long Spared)
    {
        public long Sum(ForecastEventKind kind) => Own.Where(e => e.Kind == kind).Sum(e => e.AmountCents);
        public long First(ForecastEventKind kind) => Own.First(e => e.Kind == kind).AmountCents;
        public ForecastEvent[] Before(ForecastEventKind kind, string label = "") => [.. Was.Where(e => e.Kind == kind && (label.Length == 0 || e.Label == label))];

        /// <summary>What is listed is all of the difference, once what it stands in for is taken off.</summary>
        public void IsAllOfIt(params ForecastEvent[] instead) => Assert.Equal(Own.Sum(e => e.AmountCents) - instead.Sum(e => e.AmountCents), Difference);
    }

    public static TheoryData<Case> Kinds => [.. Enum.GetValues<Case>().Where(c => c != Case.None)];

    [Theory, MemberData(nameof(Kinds))]
    public async Task The_words_the_list_and_the_difference_agree(Case kind)
    {
        var (change, better, check) = For(kind);
        Assert.Equal(kind, change.ChangeCase);
        var scenario = await ScenarioAsync(change);
        var (id, was) = (scenario.Changes[0].Id, await EventsAsync(null));
        var words = Assert.Single(await SaidAsync(scenario));
        var compared = await api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct);
        var difference = compared.Combinations[0].Summary.NetWorthDifferenceCents;
        var events = await EventsAsync(scenario);

        Assert.Empty(compared.Combinations[0].Forecast.LeftOut);
        Assert.Equal(better, Math.Sign(difference));
        Assert.Equal(difference, events.Sum(e => e.AmountCents) - was.Sum(e => e.AmountCents));
        Assert.Contains($"{MoneyText.Dollars(Math.Abs(difference))} {(better > 0 ? "better off" : "worse off")}", Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1")));
        // Nothing is different before its day.
        if (kind != Case.SetAssumption) Assert.Equal(was.Where(e => e.Date.ToDay() < new DateOnly(2027, 2, 1)), events.Where(e => e.Date.ToDay() < new DateOnly(2027, 2, 1)));
        check(new(words, AmountsIn(words), [.. events.Where(e => e.ChangeId == id)], [.. was.Where(e => kind == Case.SetAssumption || e.Date.ToDay() >= new DateOnly(2027, 2, 1))], difference,
            events.Where(e => e is { Kind: ForecastEventKind.Spending, Label: "Housing" }).Sum(e => e.AmountCents) - was.Where(e => e is { Kind: ForecastEventKind.Spending, Label: "Housing" }).Sum(e => e.AmountCents)));
    }

    private (ScenarioChange Change, int Better, Action<Told> Check) For(Case kind)
    {
        const ForecastEventKind Interest = ForecastEventKind.InterestCharged;
        AccountOwner[] both = [new() { PersonId = home.Alex.Id, BasisPoints = 5_000 }, new() { PersonId = home.Sam.Id, BasisPoints = 5_000 }];
        // From the second charge on, all of the month is at the new rate.
        static double Interests(Told told) => told.Own.Where(e => e.Kind == Interest).Skip(1).Sum(e => (double)e.AmountCents) / told.Before(Interest).Skip(1).Sum(e => (double)e.AmountCents);
        switch (kind)
        {
            case Case.SetRate:
                return (new() { SetRate = new() { AccountId = loan.Id, From = February, RateBp = 500 } }, 1, told =>
                {
                    Assert.Matches("^Home loan at 5%.*It is 6% now", told.Words);
                    Assert.InRange(Interests(told), 0.825, 0.84);
                });
            case Case.ShiftRates:
                return (new() { ShiftRates = new() { Scope = RateScope.VariableLoans, From = February, DeltaBp = 100 } }, -1, told =>
                {
                    Assert.Contains("Variable loan rates up 1 percentage points", told.Words);
                    Assert.InRange(Interests(told), 1.16, 1.175);
                });
            case Case.SetRepayment:
                return (new() { SetRepayment = new() { LoanId = loan.Id, From = February, RepaymentCents = 400_000 } }, 1, told =>
                {
                    Assert.Equal(400_000, told.Amounts[0]);
                    Assert.Equal(told.Before(ForecastEventKind.Repayment)[0].AmountCents, told.Amounts[1]);
                    Assert.All(told.Own.Where(e => e.Kind == ForecastEventKind.Repayment), e => Assert.Equal(400_000, e.AmountCents));
                    Assert.InRange(told.Spared, 1, long.MaxValue);
                    Assert.Equal(told.Difference - told.Spared, told.Sum(Interest) - told.Before(Interest).Sum(e => e.AmountCents));
                });
            case Case.SetRepaymentType:
                return (new() { SetRepaymentType = new() { LoanId = loan.Id, From = February, RepaymentType = RepaymentType.InterestOnly } }, -1, told =>
                {
                    Assert.Contains("Pay only the interest on Home loan", told.Words);
                    Assert.Equal(told.Own.Where(e => e.Kind == Interest).Select(e => -e.AmountCents), told.Own.Where(e => e.Kind == ForecastEventKind.Repayment).Select(e => e.AmountCents));
                    Assert.Equal(told.Difference, told.Sum(Interest) - told.Before(Interest).Sum(e => e.AmountCents));
                });
            case Case.Refinance:
                return (new() { Refinance = new() { LoanId = loan.Id, On = February, RateBp = 500, TermEnds = Day(2051, 1, 1), CostsCents = 50_000, CostsFromAccountId = everyday.Id } }, 1, told =>
                {
                    Assert.Matches("Refinance Home loan at 5%.*costing", told.Words);
                    Assert.Equal(-Assert.Single(told.Amounts), told.Sum(ForecastEventKind.BillOut));
                    Assert.Equal(told.Difference, told.Sum(Interest) - told.Before(Interest).Sum(e => e.AmountCents) - 50_000);
                });
            case Case.OneOff:
                return (new() { OneOff = new() { On = Day(2027, 3, 1), FromAccountId = everyday.Id, AmountCents = 350_000, Name = "Flights" } }, -1, told =>
                {
                    Assert.Equal(-Assert.Single(told.Amounts), Assert.Single(told.Own).AmountCents);
                    told.IsAllOfIt();
                });
            case Case.AddFlow:
                return (new() { AddFlow = new() { Name = "Piano", Kind = RecurringKind.Bill, AccountId = everyday.Id, AmountCents = 5_000, Frequency = Frequency.Weekly, First = February } }, -1, told =>
                {
                    Assert.All(told.Own, e => Assert.Equal(-told.Amounts.Single(), e.AmountCents));
                    // The Mondays from 1 February to 27 December.
                    Assert.Equal(48, told.Own.Count);
                    told.IsAllOfIt();
                });
            case Case.ChangeFlow:
                return (new() { ChangeFlow = new() { FlowId = bill.Id, From = February, PercentBp = 5_000 } }, 1, told =>
                {
                    Assert.Equal([10_000, 5_000], told.Amounts);
                    Assert.Equal(-5_000, told.First(ForecastEventKind.BillOut));
                    told.IsAllOfIt(told.Before(ForecastEventKind.BillOut, "Internet"));
                });
            case Case.EndFlow:
                return (new() { EndFlow = new() { FlowId = bill.Id, On = February } }, 1, told =>
                {
                    Assert.Equal(10_000, Assert.Single(told.Amounts));
                    Assert.Empty(told.Own);
                    told.IsAllOfIt(told.Before(ForecastEventKind.BillOut, "Internet"));
                });
            case Case.ChangeSpending:
                return (new() { ChangeSpending = new() { SpendingId = housing.Id, From = February, PercentBp = 5_000 } }, 1, told =>
                {
                    // 1 February is a Monday.
                    var weeks = new DateOnly(2027, 2, 7);
                    Assert.Equal([-told.Before(ForecastEventKind.Spending, "Housing").Where(e => e.Date.ToDay() <= weeks).Sum(e => e.AmountCents), 80_000], told.Amounts[..2]);
                    // To the cent that halves round to.
                    Assert.InRange(told.Amounts[2] + told.Own.Where(e => e.Date.ToDay() <= weeks).Sum(e => e.AmountCents), 0, 1);
                    told.IsAllOfIt(told.Before(ForecastEventKind.Spending, "Housing"));
                });
            case Case.ChangePay:
                return (new() { ChangePay = new() { PayId = pay.Id, From = February, PercentBp = 5_000 } }, -1, told =>
                {
                    Assert.Matches("Salary working 50% of it", told.Words);
                    Assert.Equal(9_600_000, Assert.Single(told.Amounts));
                    // Less than half is lost, because less tax is taken from it.
                    Assert.InRange((double)told.First(ForecastEventKind.PayIn) / told.Before(ForecastEventKind.PayIn)[0].AmountCents, 0.5, 0.65);
                });
            case Case.AddPay:
                return (new() { AddPay = new() { Name = "Weekend job", PersonId = home.Sam.Id, AccountId = everyday.Id, GrossYearlyCents = 5_200_000, Frequency = Frequency.Weekly, First = February } }, 1, told =>
                {
                    Assert.Equal(5_200_000, Assert.Single(told.Amounts));
                    Assert.All(told.Own, e => Assert.Equal(ForecastEventKind.PayIn, e.Kind));
                    Assert.Equal(48, told.Own.Count);
                    Assert.InRange(told.First(ForecastEventKind.PayIn), 80_000, 100_000);
                });
            case Case.BuyCar:
                return (new()
                {
                    BuyCar = new()
                    {
                        On = Day(2027, 3, 1), Name = "Wagon", PriceCents = 4_000_000, DepositCents = 1_000_000, DepositFromAccountId = everyday.Id, RateBp = 750, Months = 60, Frequency = Frequency.Monthly,
                        PaidFromAccountId = everyday.Id, DepreciationBp = 1500, Owners = { both },
                    },
                }, -1, told =>
                {
                    Assert.Equal([4_000_000, 1_000_000, 3_000_000], told.Amounts);
                    Assert.Equal([1_000_000, 3_000_000], told.Own.Where(e => e.Kind == ForecastEventKind.TransferIn).Select(e => e.AmountCents).Order());
                    Assert.Equal(told.Difference, told.Sum(Interest) + told.Sum(ForecastEventKind.Growth));
                });
            case Case.BuyProperty:
                return (new()
                {
                    BuyProperty = new()
                    {
                        On = Day(2027, 3, 1), Name = "Unit", PriceCents = 50_000_000, DepositCents = 10_000_000, DepositFromAccountId = everyday.Id, CostsCents = 2_500_000, RateBp = 640, Years = 30,
                        RepaymentType = RepaymentType.PrincipalAndInterest, PaidFromAccountId = everyday.Id, Owners = { both }, GrowthBp = 300, YearlyCostsCents = 600_000,
                    },
                }, -1, told =>
                {
                    Assert.Equal([50_000_000, 10_000_000, 40_000_000, 2_500_000], told.Amounts);
                    Assert.Equal([10_000_000, 40_000_000], told.Own.Where(e => e.Kind == ForecastEventKind.TransferIn).Select(e => e.AmountCents).Order());
                    Assert.Equal(-2_500_000, told.First(ForecastEventKind.BillOut));
                    Assert.Equal(told.Difference, told.Sum(Interest) + told.Sum(ForecastEventKind.Growth) + told.Sum(ForecastEventKind.BillOut));
                });
            default:
                return (new() { SetAssumption = new() { Assumption = AssumptionKey.SharesGrowth, ValueBp = 1_000 } }, 1, told =>
                {
                    Assert.Contains("Shares growth of 10% a year", told.Words);
                    Assert.InRange((double)told.Sum(ForecastEventKind.Growth) / told.Before(ForecastEventKind.Growth).Sum(e => e.AmountCents), 1.42, 1.46);
                    told.IsAllOfIt(told.Before(ForecastEventKind.Growth));
                });
        }
    }

    // An envelope set to an amount.

    [Fact]
    public async Task An_amount_set_for_an_envelope_is_all_of_it_once_its_bill_has_ended()
    {
        var set = new ScenarioChange { ChangeSpending = new() { SpendingId = health.Id, From = February, WeeklyCents = 8_000 } };
        var end = new ScenarioChange { EndFlow = new() { FlowId = gym.Id, On = February } };
        var net = new List<long>();
        foreach (ScenarioChange[] changes in (ScenarioChange[][])[[set, end], [end, set]])
        {
            var scenario = await ScenarioAsync(changes);
            var events = await EventsAsync(scenario);
            Assert.Equal((6_000L, 4_000L), (Week(events, new(2027, 1, 18), "Health"), Week(events, new(2027, 1, 18), "Gym")));
            Assert.Equal((8_000L, 0L), (Week(events, new(2027, 2, 1), "Health"), Week(events, new(2027, 2, 1), "Gym")));
            Assert.Equal(8_000, Week(events, new(2027, 6, 21), "Health"));
            net.Add((await api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct)).Combinations[0].Summary.NetWorthDifferenceCents);
        }

        // $20.00 for the 47 weeks and 5 days from 1 February to 31 December, and a little more from July.
        Assert.Equal(net[0], net[1]);
        Assert.InRange(net[0], 95_000, 98_000);
    }

    [Fact]
    public async Task Bills_that_a_change_takes_past_the_amount_are_paid_and_the_page_says_both()
    {
        var set = new ScenarioChange { ChangeSpending = new() { SpendingId = health.Id, From = February, WeeklyCents = 5_000 } };
        var raise = new ScenarioChange { ChangeFlow = new() { FlowId = gym.Id, From = February, AmountCents = 6_000 } };
        foreach (ScenarioChange[] changes in (ScenarioChange[][])[[set, raise], [raise, set]])
        {
            var scenario = await ScenarioAsync(changes);
            var events = await EventsAsync(scenario);
            Assert.Equal((0L, 6_000L), (Week(events, new(2027, 2, 1), "Health"), Week(events, new(2027, 2, 1), "Gym")));
            var words = Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1"));
            Assert.Contains("From 1 Feb 2027 the bills and repayments in Health come to $60.00 a week, more than the $50.00 you set for it. They are paid in full.", words);
            Assert.DoesNotContain(" Health. ", words);
        }
    }

    [Fact]
    public async Task An_amount_set_for_later_is_that_amount_then_and_rises_from_then()
    {
        var events = await EventsAsync(await ScenarioAsync(new ScenarioChange { ChangeSpending = new() { SpendingId = health.Id, From = Day(2029, 9, 3), WeeklyCents = 10_000 } }), 5);

        Assert.InRange(Week(events, new(2029, 9, 3), "Health", "Gym"), 9_999, 10_001);
        Assert.InRange(Week(events, new(2030, 7, 8), "Health", "Gym"), 10_248, 10_252);
    }

    [Fact]
    public async Task Setting_an_envelope_to_what_it_has_changes_nothing()
    {
        foreach (var (envelope, now) in new[] { (groceries, 20_000), (health, 10_000), (housing, 80_000) })
        {
            var scenario = await ScenarioAsync(new ScenarioChange { ChangeSpending = new() { SpendingId = envelope.Id, From = February, WeeklyCents = now } });
            var difference = (await api.CompareScenariosAsync(new() { Years = 5, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct)).Combinations[0].Summary.NetWorthDifferenceCents;
            Assert.InRange(difference, -1_000, 1_000);
        }
    }

    // What a percentage changes.

    [Fact]
    public async Task What_spending_becomes_is_said_from_what_the_forecast_spends()
    {
        var before = await EventsAsync(null);
        string[] all = ["Groceries", "Health", "Housing"];
        foreach (var (envelope, labels, whole) in new (Envelope?, string[], long)[] { (groceries, ["Groceries"], 0), (health, ["Health"], 10_000), (housing, ["Housing"], 80_000), (null, all, 110_000) })
        {
            var scenario = await ScenarioAsync(new ScenarioChange { ChangeSpending = new() { SpendingId = envelope?.Id ?? "", From = February, PercentBp = 5_000 } });
            var after = await EventsAsync(scenario);
            var (now, then) = (Week(before, new(2027, 1, 4), labels), Week(after, new(2027, 2, 1), labels));
            var said = Assert.Single(await SaidAsync(scenario));
            Assert.Contains(whole == 0 ? $"{MoneyText.Format(now)} a week becomes $" : $"{MoneyText.Format(now)} of the {MoneyText.Format(whole)} a week can change; it becomes $", said);
            // To the cent that halves round to.
            Assert.InRange(AmountsIn(said)[^1] - then, 0, 1);
        }
    }

    // What a repayment takes from the rest of its envelope.

    /// <summary>What an envelope's own spending comes to over the year.</summary>
    private async Task<long> SpentAsync(string envelope, Scenario? scenario) =>
        -(await EventsAsync(scenario)).Where(e => e.Kind == ForecastEventKind.Spending && e.Label == envelope).Sum(e => e.AmountCents);

    /// <summary>The answer on a what-if's own page, and what the page of all of them says of it.</summary>
    private async Task<(long Difference, string Page, string Together)> AnswerAsync(Scenario scenario)
    {
        var compared = await api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct);
        return (compared.Combinations[0].Summary.NetWorthDifferenceCents, Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1")), Words(await browser.ReadPageAsync($"/prospera/whatif?with={scenario.Id}&years=1")));
    }

    [Fact]
    public async Task A_higher_repayment_says_how_much_of_the_gain_is_its_envelope_spending_less()
    {
        var scenario = await ScenarioAsync(new ScenarioChange { SetRepayment = new() { LoanId = loan.Id, From = February, RepaymentCents = 400_000 } });

        var less = await SpentAsync("Housing", null) - await SpentAsync("Housing", scenario);
        var (difference, page, together) = await AnswerAsync(scenario);

        Assert.InRange(less, 10_000, difference);
        var said = $"{MoneyText.Dollars(less)} of this is spending less from the Housing envelope, because the higher repayment comes out of it.";
        Assert.Contains(said, page);
        Assert.Contains(said, together);
    }

    [Fact]
    public async Task A_loss_that_spending_less_hides_is_said_without_it()
    {
        var scenario = await ScenarioAsync(new ScenarioChange { ShiftRates = new() { Scope = RateScope.VariableLoans, From = February, DeltaBp = 100 } });

        var less = await SpentAsync("Housing", null) - await SpentAsync("Housing", scenario);
        var (difference, page, _) = await AnswerAsync(scenario);

        Assert.True(less >= 10_000 && difference < 0);
        Assert.Contains($"{MoneyText.Dollars(less)} less is spent from the Housing envelope, because the higher repayment comes out of it. Without that you'd be {MoneyText.Dollars(less - difference)} worse off.", page);
    }

    [Fact]
    public async Task A_lower_repayment_says_how_much_more_its_envelope_spends()
    {
        // Set to an amount, the envelope spends what the repayment no longer takes.
        var set = new ScenarioChange { ChangeSpending = new() { SpendingId = housing.Id, From = February, WeeklyCents = 80_000 } };
        var only = new ScenarioChange { SetRepaymentType = new() { LoanId = loan.Id, From = February, RepaymentType = RepaymentType.InterestOnly } };
        var (one, both) = (await ScenarioAsync(set), await ScenarioAsync(set, only));

        var more = await SpentAsync("Housing", both) - await SpentAsync("Housing", one);
        var (difference, page, _) = await AnswerAsync(both);

        Assert.InRange(more, 10_000, -difference);
        Assert.Contains($"{MoneyText.Dollars(more)} of this is spending more from the Housing envelope, because the lower repayment leaves more in it.", page);
    }

    [Fact]
    public async Task Only_what_a_repayment_takes_is_put_down_to_it()
    {
        var half = new ScenarioChange { ChangeSpending = new() { SpendingId = housing.Id, From = February, PercentBp = 5_000 } };
        var more = new ScenarioChange { SetRepayment = new() { LoanId = loan.Id, From = February, RepaymentCents = 400_000 } };
        var (one, both) = (await ScenarioAsync(half), await ScenarioAsync(half, more));

        // The half that was already gone isn't the repayment's.
        var less = await SpentAsync("Housing", one) - await SpentAsync("Housing", both);
        Assert.InRange(less, 10_000, 120_000);
        Assert.Contains($"{MoneyText.Dollars(less)} of this is spending less from the Housing envelope", (await AnswerAsync(both)).Page);
        // Nothing is said when no repayment changed. Less than $100 is told of the weeks, whose figure leaves it out, and not of net worth.
        var little = await ScenarioAsync(new ScenarioChange { SetRepayment = new() { LoanId = loan.Id, From = Day(2027, 12, 20), RepaymentCents = 400_000 } });
        var prices = await ScenarioAsync(new ScenarioChange { SetAssumption = new() { Assumption = AssumptionKey.Inflation, ValueBp = 2_000 } });
        Assert.DoesNotContain("of this is spending less", (await AnswerAsync(little)).Page);
        foreach (var quiet in new[] { one, prices }) Assert.DoesNotContain("the Housing envelope", (await AnswerAsync(quiet)).Page);
    }

    // Paying a loan off.

    [Fact]
    public async Task Paying_more_than_is_owed_says_when_the_loan_is_cleared_and_keeps_the_rest()
    {
        var scenario = await ScenarioAsync(
            new ScenarioChange { OneOff = new() { On = Day(2027, 3, 10), ToAccountId = everyday.Id, AmountCents = 60_000_000, Name = "Inheritance" } },
            new ScenarioChange { OneOff = new() { On = Day(2027, 3, 10), FromAccountId = everyday.Id, ToAccountId = loan.Id, AmountCents = 60_000_000, Name = "Onto the loan" } });

        var words = Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1"));

        Assert.Contains("Payments into Home loan stop in March 2027, when it is paid off. The rest of the money stays in the account it came from.", words);
        Assert.Contains("Home loan is paid off in March 2027", words);
        var events = (await EventsAsync(scenario)).Where(e => e.AccountId == loan.Id).ToList();
        Assert.Equal((new DateOnly(2027, 3, 10), 0L), (events[^1].Date.ToDay(), events[^1].BalanceAfterCents));
    }

    [Fact]
    public async Task Interest_only_says_that_the_larger_repayment_ends()
    {
        await RepayAsync(400_000);
        var scenario = await ScenarioAsync(new ScenarioChange { SetRepaymentType = new() { LoanId = loan.Id, From = February, RepaymentType = RepaymentType.InterestOnly } });

        Assert.EndsWith("The $4,000.00 you chose to repay each time ends then.", Assert.Single(await SaidAsync(scenario)));
        Assert.All((await EventsAsync(scenario)).Where(e => e.Kind == ForecastEventKind.Repayment && e.Date.Month > 1), e => Assert.InRange(e.AmountCents, 220_000, 260_000));
    }

    // Edits from an old page.

    [Fact]
    public async Task A_change_to_owners_alone_from_an_older_page_is_refused()
    {
        var scenario = await ScenarioAsync(new ScenarioChange
        {
            BuyCar = new()
            {
                On = Day(2027, 4, 1), Name = "Wagon", PriceCents = 4_000_000, DepositCents = 4_000_000, DepositFromAccountId = everyday.Id, RateBp = 750, Months = 60, Frequency = Frequency.Monthly,
                PaidFromAccountId = everyday.Id, DepreciationBp = 1500, Owners = { new AccountOwner { PersonId = home.Alex.Id, BasisPoints = 10_000 } },
            },
        });
        ScenarioChange Shared(int alex)
        {
            var change = scenario.Changes[0].Clone();
            change.BuyCar.Owners.Clear();
            change.BuyCar.Owners.Add([new AccountOwner { PersonId = home.Alex.Id, BasisPoints = alex }, new AccountOwner { PersonId = home.Sam.Id, BasisPoints = 10_000 - alex }]);
            return change;
        }

        await api.UpdateChangeAsync(new() { ScenarioId = scenario.Id, Id = scenario.Changes[0].Id, Change = Shared(6_000) }, Ct);
        using var second = await home.PutRawAsync($"/prospera/v1/scenarios/{scenario.Id}/changes/{scenario.Changes[0].Id}", new UpdateChangeRequest { Change = Shared(3_000) });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(6_000, (await api.GetScenarioAsync(scenario.Id, Ct)).Changes[0].BuyCar.Owners.Single(o => o.PersonId == home.Alex.Id).BasisPoints);
    }
}
