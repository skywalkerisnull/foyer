using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// Choices that could look better than they are. When two true readings exist, the headline takes the more cautious one. Today is
/// Monday 28 December 2026, and each test has a database of its own.
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class WhatIfCautionTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;
    private ProsperaApiClient api = null!;
    private Account everyday = null!, savings = null!, loan = null!;
    private Envelope housing = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// $20,000 in a joint account, $30,000 in savings at 4%, a loan of $500,000 at 6% until 2051, two pays, and an envelope of $1,000 a
    /// week that repays the loan.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        api = new(home.Client);
        everyday = await OpenAsync("Everyday", AccountKind.Transaction, 20_000_00);
        savings = await OpenAsync("Rainy day", AccountKind.Savings, 30_000_00);
        await api.SetAccountTermsAsync(new() { AccountId = savings.Id, Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 400 } } } }, Ct);
        loan = await OpenAsync("Home loan", AccountKind.Mortgage, -500_000_00);
        await api.SetAccountTermsAsync(new()
        {
            AccountId = loan.Id,
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly,
                FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1,
            },
        }, Ct);
        var earned = await home.AddCategoryAsync(CategoryKind.Income);
        await ItemAsync("Alex's pay", 6_000_00, earned, home.Alex);
        await ItemAsync("Sam's pay", 5_000_00, earned, home.Sam);
        await home.GetAsync<ListBudgetsResponse>("/v1/budgets");
        housing = await EnvelopeAsync(new() { Name = "Housing", Kind = EnvelopeKind.Spending, WeeklyCents = 1_000_00, AccountIds = { loan.Id } });
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<Account> OpenAsync(string name, AccountKind kind, long opening)
    {
        var request = home.NewJointAccount(kind, opening);
        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        return home.AddAsync(request);
    }

    private Task<RecurringItem> ItemAsync(string name, long cents, Category category, Person person) => api.CreateRecurringItemAsync(new()
    {
        Name = name, Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = person.Id, AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 15), MatchText = name, CategoryId = category.Id,
    }, Ct);

    private Task<Envelope> EnvelopeAsync(CreateEnvelopeRequest request) => home.PostAsync<Envelope>($"/v1/budgets/{Prospera.Server.Data.BudgetEntity.JointId}/envelopes", request);

    private async Task<Scenario> ScenarioAsync(string name, params ScenarioChange[] changes)
    {
        var scenario = await api.CreateScenarioAsync(new() { Name = name }, Ct);
        foreach (var change in changes) scenario = await api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, Ct);
        return scenario;
    }

    private async Task<ScenarioResult> CompareAsync(Scenario scenario, int years) =>
        (await api.CompareScenariosAsync(new() { Years = years, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct)).Combinations[0];

    private async Task<(string One, string All, string Row)> ReadAsync(Scenario scenario, int years)
    {
        var (one, all) = (await browser.ReadPageAsync($"/whatif/{scenario.Id}?years={years}"), await browser.ReadPageAsync($"/whatif?with={scenario.Id}&years={years}"));
        // The scenario's row in the table under the cash chart.
        var cash = Regex.Match(all, "aria-labelledby=\"cash\".*?</section>", RegexOptions.Singleline).Value;
        return (Words(Regex.Match(one, "aria-labelledby=\"answer\".*?</section>", RegexOptions.Singleline).Value), Words(all), Words(cash[cash.LastIndexOf("<th scope=\"row\"", StringComparison.Ordinal)..]));
    }

    private static string Words(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ");

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private ScenarioChange Bill(string name, long cents, Google.Type.Date first, Google.Type.Date? last = null) => new()
    {
        AddFlow = new() { Name = name, Kind = RecurringKind.Bill, AccountId = everyday.Id, AmountCents = cents, Frequency = Frequency.Weekly, First = first, Last = last },
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_an_envelope_gives_up_is_not_spare_money(bool rates)
    {
        var from = Day(2027, 1, 1);
        var scenario = await ScenarioAsync("Dearer", rates ? new ScenarioChange { ShiftRates = new() { Scope = RateScope.VariableLoans, From = from, DeltaBp = 100 } } : new() { SetRepayment = new() { LoanId = loan.Id, From = from, RepaymentCents = 5_000_00 } });

        var stretch = (await CompareAsync(scenario, 1)).Summary.WeekToWeek.Stretches[^1];
        var (one, all, row) = await ReadAsync(scenario, 1);

        // What the envelope no longer spends is taken off what is left over, for each person too.
        Assert.True(stretch.WeeklySparedCents > 50_00);
        Assert.Equal(stretch.DifferenceCents - stretch.SparedCents, stretch.ToUseCents);
        Assert.Equal(stretch.ToUseCents, stretch.People.Sum(p => p.ToUseCents));
        // Over 24 years a repayment of about $3,280 a month becomes $3,589 at 7%: $71 a week. What is left over changes by a few
        // dollars. Paying $5,000 is $397 a week more.
        Assert.InRange(stretch.WeeklyToUseCents, rates ? -67_00 : -399_00, rates ? -63_00 : -395_00);
        var headline = $"{MoneyText.Dollars(-stretch.WeeklyToUseCents)} less a week";
        Assert.StartsWith(headline, one[(one.IndexOf("today's plan", StringComparison.Ordinal) + "today's plan ".Length)..]);
        Assert.Contains(headline + " to spend or save", all);
        Assert.Contains(headline, row);
        Assert.Contains($"{MoneyText.Dollars(stretch.WeeklySparedCents)} a week less to spend from the Housing envelope, because the higher repayment comes out of it", one);
        Assert.DoesNotContain("more a week", row);
    }

    [Fact]
    public async Task A_worse_time_later_leads_and_the_table_has_it()
    {
        var contract = new ScenarioChange { OneOff = new() { On = Day(2027, 1, 20), ToAccountId = everyday.Id, AmountCents = 9_000_00, Name = "Contract" } };
        var weekly = new ScenarioChange { AddFlow = new() { Name = "Contract", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 3_000_00, Frequency = Frequency.Weekly, First = Day(2027, 1, 4), Last = Day(2027, 1, 22) } };
        foreach (var income in new[] { contract, weekly })
        {
            // 257 Mondays in 1,795 days.
            var (one, all, row) = await ReadAsync(await ScenarioAsync("Contract", income, Bill("Childcare", 700_00, Day(2027, 2, 1))), 5);

            Assert.StartsWith("$702 less a week From 1 Feb 2027 on.", one[(one.IndexOf("today's plan", StringComparison.Ordinal) + "today's plan ".Length)..]);
            Assert.Contains("$702 less a week to spend or save", all);
            Assert.Contains("$702 less a week", row);
            Assert.Contains("$9,000", one);
        }
    }

    [Fact]
    public async Task A_goal_that_is_lost_for_good_is_worse_even_when_it_falls_short_at_the_same_time()
    {
        await home.PostAsync<Goal>("/v1/goals", new CreateGoalRequest { Name = "Buffer", AccountId = savings.Id, TargetCents = 30_000_00 });
        await home.PostAsync<Goal>("/v1/goals", new CreateGoalRequest { Name = "Repairs", EnvelopeId = (await EnvelopeAsync(new() { Name = "Repairs", Kind = EnvelopeKind.SetAside, WeeklyCents = 50_00 })).Id, TargetCents = 1_000_00 });
        // Savings lose $5,000 each May either way, and get it back each July only on today's plan.
        var roof = await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest { Name = "Roof", Kind = RecurringKind.Transfer, AccountId = savings.Id, OtherAccountId = everyday.Id, AmountCents = -5_000_00, Frequency = Frequency.Yearly, FirstDue = Day(2027, 5, 10), MatchText = "ROOF" });
        var back = await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest { Name = "Refill", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = savings.Id, AmountCents = -5_000_00, Frequency = Frequency.Yearly, FirstDue = Day(2027, 7, 10), MatchText = "REFILL" });
        Assert.NotEqual(roof.Id, back.Id);
        var never = await ScenarioAsync("Never", new ScenarioChange { EndFlow = new() { FlowId = back.Id, On = Day(2027, 7, 1) } }, new ScenarioChange { SetRate = new() { AccountId = savings.Id, From = Day(2027, 1, 1), RateBp = 0 } });

        var (one, all, _) = await ReadAsync(never, 1);

        foreach (var words in new[] { one, all })
        {
            Assert.Contains("Out of reach Buffer: already there, but short again by the end of May 2027. It isn't there again within ten years. On today's plan it is short again by the end of May 2027, and there again by the end of July 2027.", words);
        }

        Assert.Contains("Not forecast Repairs: goals on envelopes can't be forecast here, so this doesn't say what the choice does to it.", one);
        // One that touches no goal the forecast has says nothing of the others.
        var bill = await ReadAsync(await ScenarioAsync("Bill", Bill("Gym", 10_00, Day(2027, 1, 4)), new ScenarioChange { ChangeSpending = new() { SpendingId = housing.Id, From = Day(2027, 1, 4), WeeklyCents = 900_00 } }), 1);
        Assert.Contains("It makes no difference to when Buffer is reached. Repairs can't be forecast here, so this doesn't say what the choice does to it.", bill.All);
        Assert.DoesNotContain("your goals are reached", bill.All);
    }

    [Fact]
    public async Task Interest_only_that_ends_after_the_period_warns_of_the_jump()
    {
        var scenario = await ScenarioAsync("Interest only", new ScenarioChange { SetRepaymentType = new() { LoanId = loan.Id, From = Day(2027, 7, 1), RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = Day(2032, 6, 30) } });

        var (one, all, _) = await ReadAsync(scenario, 5);

        foreach (var words in new[] { one, all }) Assert.Matches(@"Watch out After the period shown, on 30 Jun 2032, Home loan: repayments go from \$[0-9,.]+ to \$[0-9,.]+\.", words);
    }

    [Fact]
    public async Task A_change_after_the_period_says_when_it_starts()
    {
        var scenario = await ScenarioAsync("Later", Bill("Childcare", 700_00, Day(2028, 7, 1)));

        var html = await browser.ReadPageAsync($"/whatif/{scenario.Id}?years=1");
        var (one, all, row) = await ReadAsync(scenario, 1);

        foreach (var words in new[] { one, all, row }) Assert.Contains("This starts on 1 Jul 2028, after the period shown.", words);
        Assert.Contains("$700 less a week", one);
        Assert.Matches($"<a [^>]*href=\"/whatif/{scenario.Id}\\?years=5\"[^>]*>Look 5 years ahead</a>", html);
        Assert.DoesNotContain("As much", one);

        // One that starts well but gets worse after the period says that too.
        var mixed = await ReadAsync(await ScenarioAsync("Mixed", Bill("Gym", 20_00, Day(2027, 2, 1)), Bill("Childcare", 700_00, Day(2028, 7, 1))), 1);
        Assert.Contains("After the period shown it gets worse: from 1 Jul 2028 on, $720 less a week.", mixed.One);
        Assert.Contains("After the period shown it gets worse: from 1 Jul 2028 on, $720 less a week.", mixed.All);
    }

    [Fact]
    public async Task Less_deep_but_for_far_longer_is_not_better()
    {
        // Below zero by $500 for two days on today's plan. With $100 more at the start and nothing coming in, by $400 for the rest of the time.
        var bills = await OpenAsync("Bills", AccountKind.Transaction, 0);
        async Task<RecurringItem> OnceAsync(string name, long cents, int day) => await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Transfer, AccountId = cents < 0 ? bills.Id : everyday.Id, OtherAccountId = cents < 0 ? everyday.Id : bills.Id, AmountCents = -Math.Abs(cents), Frequency = Frequency.Yearly, FirstDue = Day(2027, 1, day), MatchText = name,
        });
        await OnceAsync("OUT", -500_00, 30);
        var refill = await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest { Name = "IN", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = bills.Id, AmountCents = -500_00, Frequency = Frequency.Yearly, FirstDue = Day(2027, 2, 1), MatchText = "IN" });
        var scenario = await ScenarioAsync("No refill", new ScenarioChange { OneOff = new() { On = Day(2027, 1, 5), FromAccountId = everyday.Id, ToAccountId = bills.Id, AmountCents = 100_00, Name = "A little" } }, new ScenarioChange { EndFlow = new() { FlowId = refill.Id, On = Day(2027, 1, 31) } });

        var (one, all, _) = await ReadAsync(scenario, 1);

        foreach (var words in new[] { one, all })
        {
            // 30 January to 31 December.
            Assert.Contains("Mixed Bills would go below zero from 30 Jan 2027, down to \u2212$400, not \u2212$500. It is below zero on 336 days. On today's plan it is on 2. It is less deep, but for longer.", words);
        }
    }

    [Fact]
    public async Task Interest_that_is_lost_is_told_from_the_day_the_money_goes()
    {
        var scenario = await ScenarioAsync("Boat", new ScenarioChange { OneOff = new() { On = Day(2030, 12, 1), FromAccountId = savings.Id, AmountCents = 25_000_00, Name = "Boat" } });

        var stretches = (await CompareAsync(scenario, 5)).Summary.WeekToWeek.Stretches;
        var (one, _, row) = await ReadAsync(scenario, 5);

        Assert.Equal([Day(2026, 12, 28), Day(2030, 12, 1)], stretches.Select(s => s.From));
        Assert.Equal(0, stretches[0].DifferenceCents);
        // 4% of $25,000, and of the interest on it, is about $19 a week.
        Assert.InRange(stretches[1].WeeklyDifferenceCents, -22_00, -17_00);
        Assert.Contains("$25,000 out of your cash, once On 1 Dec 2030: Boat.", one);
        Assert.Contains("From 1 Dec 2030 on: $", one);
        Assert.Contains("$25,000 out of your cash, once", row);
        Assert.DoesNotContain("From today", one);
    }

    [Fact]
    public async Task Spending_less_is_said_when_the_figure_counts_on_it()
    {
        var scenario = await ScenarioAsync("Tighter", new ScenarioChange { ChangeSpending = new() { SpendingId = housing.Id, From = Day(2027, 2, 1), WeeklyCents = 900_00 } });

        var (one, all, _) = await ReadAsync(scenario, 1);

        // $100 on each of 48 Mondays, in 334 days.
        foreach (var words in new[] { one, all }) Assert.Contains("This counts on spending $101 a week less than on today's plan.", words);
    }

    [Fact]
    public async Task What_costs_more_in_all_than_it_brings_does_not_lead_with_the_gain()
    {
        // $100 a week after $12,000.
        var gain = new ScenarioChange { AddFlow = new() { Name = "Solar", Kind = RecurringKind.Income, AccountId = everyday.Id, AmountCents = 100_00, Frequency = Frequency.Weekly, First = Day(2027, 2, 1) } };
        var scenario = await ScenarioAsync("Solar", new ScenarioChange { OneOff = new() { On = Day(2027, 1, 20), FromAccountId = everyday.Id, AmountCents = 12_000_00, Name = "Panels" } }, gain);

        var (one, _, row) = await ReadAsync(scenario, 1);

        // 48 Mondays from 1 February bring $4,800.
        Assert.Contains("$7,200 less in all By December 2027, with what moves once and tax time counted.", one);
        Assert.Contains("From 1 Feb 2027 on: $101 more a week.", one);
        Assert.Contains("$12,000 goes out once, on 20 Jan 2027: Panels.", one);
        Assert.Contains("$7,200 less in all", row);
        // Over five years it is a gain, but the cost stays beside it.
        Assert.Contains("$12,000 out of your cash, once", (await ReadAsync(scenario, 5)).Row);
    }
}
