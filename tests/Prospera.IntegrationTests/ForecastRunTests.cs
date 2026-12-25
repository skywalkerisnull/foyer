using Google.Type;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Contract = Prospera.Contracts.V1;
using Frequency = Prospera.Contracts.V1.Frequency;

namespace Prospera.IntegrationTests;

/// <summary>Forecasts from what is stored. Each test has its own database, because a forecast is of everything in it.</summary>
[Collection(ProsperaCollection.Name)]
public class ForecastRunTests(ProsperaFixture fixture)
{
    /// <summary>A Monday, so the last thirteen full weeks are 28 September to 27 December.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RunForecastResponse> RunAsync(Household home, int years = 1, string person = "") =>
        home.PostAsync<RunForecastResponse>("/v1/forecast:run", new RunForecastRequest { Years = years, PersonId = person });

    private static long[] BalancesOf(RunForecastResponse run, Account account)
    {
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(account.Id);
        return [.. run.Points.Select(p => p.BalancesCents[at])];
    }

    private static Task<Account> AddLoanAsync(Household home, long owed)
    {
        var request = home.NewAccount(AccountKind.Mortgage, -owed);
        request.Name = "Home loan";
        request.Source = BalanceSource.Transactions;
        return home.AddAsync(request);
    }

    private static async Task<RecurringItem> AddItemAsync(Household home, Account account, RecurringKind kind, long cents, string name, Date first, Frequency frequency = Frequency.Monthly,
        Person? person = null, Account? other = null, string category = "") =>
        await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = kind, AccountId = account.Id, OtherAccountId = other?.Id ?? "", PersonId = person?.Id ?? "", AmountCents = cents,
            CategoryId = kind == RecurringKind.Transfer ? "" : category.Length > 0 ? category : (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
            Frequency = frequency, FirstDue = first, MatchText = name,
        });

    private static Contract.LoanTerms LoanTerms(Account paidFrom, params Account[] offsets) => new()
    {
        Rates = { new Contract.RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = Contract.RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
        RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = paidFrom.Id, OffsetAccountIds = { offsets.Select(o => o.Id) }, ChargeDay = 1,
    };

    [Fact]
    public async Task No_envelopes_uses_13_week_average()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 1_000_000);
        var (loan, savings) = (await AddLoanAsync(home, 50_000_000), await home.AddAsync(AccountKind.Savings, 200_000));
        await home.SpendAsync(everyday, Day(2026, 9, 27), -999_999, "The day before the weeks start");
        // 1,300,000 in over 13 weeks is 100,000 a week. 650,001 out is 50,000 and a bit, which is rounded up.
        await home.SpendAsync(everyday, Day(2026, 9, 28), 1_300_000, "Employer");
        await home.SpendAsync(everyday, Day(2026, 11, 3), -700_001, "Corner store");
        await home.SpendAsync(everyday, Day(2026, 12, 27), 50_000, "Refund", (await home.AddCategoryAsync()).Id);
        // 260,000 to the loan is 20,000 a week.
        var paid = await home.SpendAsync(everyday, Day(2026, 10, 5), -260_000, "Loan");
        var received = await home.SpendAsync(loan, Day(2026, 10, 5), 260_000, "Repayment");
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        var run = await RunAsync(home);

        (string, ForecastGapKind, long)[] gaps = [.. run.Gaps.Select(g => (g.Name, g.Kind, g.WeeklyCents)).OrderBy(g => g.Kind)];
        Assert.Equal(
            [
                (loan.Name, ForecastGapKind.NoTerms, 0L), (savings.Name, ForecastGapKind.NoTerms, 0L), (home.Alex.DisplayName, ForecastGapKind.SpendingFromHistory, 50_001L),
                (home.Alex.DisplayName, ForecastGapKind.IncomeFromHistory, 100_000L), (loan.Name, ForecastGapKind.TransfersFromHistory, 20_000L),
            ],
            gaps.OrderBy(g => g.Item2).ThenBy(g => g.Item1 == loan.Name ? 0 : 1));
        Assert.All(run.Gaps, g => Assert.NotEmpty(g.Message));
        Assert.Contains("can't be projected", run.Gaps.Single(g => g.AccountId == loan.Id && g.Kind == ForecastGapKind.NoTerms).Message);
        var spending = run.Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal((Day(2026, 9, 28), Day(2026, 12, 27)), (spending.HistoryFrom, spending.HistoryTo));

        // Monday to Thursday is 50001 x 4 / 7. January has its other 31 days: 7 weeks' parts from Friday, less February's.
        const long Opening = 1_000_000 - 999_999 + 1_300_000 - 700_001 + 50_000 - 260_000;
        const long December = 50_001 * 4 / 7;
        // Friday 1 January to Sunday 31 January is the rest of the first week and four whole ones. Four Mondays are paid.
        const long January = 50_001 - December + 4 * 50_001;
        Assert.Equal([Opening, Opening - December, Opening - December - January + 4 * (100_000 - 20_000)], BalancesOf(run, everyday)[..3]);
        Assert.Equal((400_000, January + 80_000), (run.Points[2].MoneyInCents, run.Points[2].MoneyOutCents));
        Assert.All(BalancesOf(run, loan), b => Assert.Equal(-49_740_000, b));
        Assert.All(BalancesOf(run, savings), b => Assert.Equal(200_000, b));
        Assert.Equal((Day(2026, 12, 28), Day(2027, 12, 31)), (run.Start, run.End));
        Assert.Equal(run.End, run.Points[^1].Date);
    }

    [Fact]
    public async Task Loan_without_terms_is_a_gap_and_stays_flat()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 5_000_000);
        var loan = await AddLoanAsync(home, 50_000_000);
        await AddItemAsync(home, everyday, RecurringKind.Transfer, -323_600, "Loan repayment", Day(2027, 1, 15), other: loan);

        var run = await RunAsync(home);

        Assert.Contains(run.Gaps, g => g.Kind == ForecastGapKind.NoTerms && g.AccountId == loan.Id);
        Assert.All(BalancesOf(run, loan), b => Assert.Equal(-50_000_000, b));
        Assert.Equal(5_000_000 - 12 * 323_600, BalancesOf(run, everyday)[^1]);
        Assert.Equal(323_600, run.Points[2].MoneyOutCents);

        // With terms the loan is projected, and the transfer isn't paid as well.
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        run = await RunAsync(home);
        Assert.Equal([ForecastGapKind.RepaidByTerms], run.Gaps.Where(g => g.AccountId == loan.Id).Select(g => g.Kind));
        Assert.True(BalancesOf(run, loan)[^1] > -50_000_000);
        Assert.Equal(run.Points[3].LoanRepaymentsCents, run.Points[3].MoneyOutCents);
    }

    [Fact]
    public async Task Built_plan_matches_a_hand_built_plan()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var offset = await home.AddAsync(home.NewJointAccount(AccountKind.Offset, 4_000_000));
        var card = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard, -120_000));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday, offset) });
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{card.Id}/terms",
            new SetAccountTermsRequest { Card = new() { RateBp = 2099, StatementDay = 20, DueDay = 14, PaidInFull = true, PaidFromAccountId = everyday.Id } });
        var alexPay = await AddItemAsync(home, everyday, RecurringKind.Income, 345_077, "Alex pay", Day(2026, 7, 9), Frequency.Fortnightly, home.Alex);
        var samPay = await AddItemAsync(home, everyday, RecurringKind.Income, 500_000, "Sam pay", Day(2026, 7, 15), Frequency.Monthly, home.Sam);
        await home.PutAsync<PayDetail>($"/v1/recurring/{alexPay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, NetPerPayCents = 345_077 });
        await home.PutAsync<PayDetail>($"/v1/recurring/{samPay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 7_800_000 });
        var power = await AddItemAsync(home, card, RecurringKind.Bill, -30_000, "Power", Day(2026, 11, 10), Frequency.Quarterly);
        await home.GetAsync<ListBudgetsResponse>("/v1/budgets");
        var groceries = await home.PostAsync<Envelope>($"/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = "Groceries", Kind = EnvelopeKind.Spending, WeeklyCents = 25_000, CategoryIds = { (await home.AddCategoryAsync()).Id } });

        await using var scope = host.Services.CreateAsyncScope();
        var built = await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, new(2027, 12, 31), Ct);

        var (alex, sam) = (Guid.Parse(home.Alex.Id), Guid.Parse(home.Sam.Id));
        Owner[] both = [new(alex, 5000, 0), new(sam, 5000, 1)];
        PlanAccount[] accounts =
        [
            new(Guid.Parse(everyday.Id), everyday.Name, AccountType.Cash, 900_000, both),
            new(Guid.Parse(offset.Id), offset.Name, AccountType.Offset, 4_000_000, both),
            new(Guid.Parse(card.Id), card.Name, AccountType.Card, -120_000, both, new Forecasting.CardTerms(2099, 20, 14, true, 0, Guid.Parse(everyday.Id))),
            new(Guid.Parse(loan.Id), loan.Name, AccountType.Loan, -50_000_000, [new(alex, 10_000, 0)],
                new Forecasting.LoanTerms([new(new(2026, 1, 1), 600)], Forecasting.RepaymentType.PrincipalAndInterest, null, new(2051, 1, 1), new(Forecasting.Frequency.Monthly, new(2026, 2, 1)), 0,
                    Guid.Parse(everyday.Id), [Guid.Parse(offset.Id)], 1, null)),
        ];
        Assert.Equal((Today, new DateOnly(2027, 12, 31)), (built.Plan.Start, built.Plan.End));
        Assert.Equal(new[] { (alex, 0), (sam, 1) }, built.Plan.People.Select(p => (p.Id, p.CreatedOrder)));
        foreach (var expected in accounts)
        {
            var actual = built.Plan.Accounts.Single(a => a.Id == expected.Id);
            Assert.Equal((expected.Name, expected.Type, expected.OpeningCents), (actual.Name, actual.Type, actual.OpeningCents));
            Assert.Equal(expected.Owners.OrderBy(o => o.CreatedOrder), actual.Owners.OrderBy(o => o.CreatedOrder));
            Assert.Equal(expected.Terms?.GetType(), actual.Terms?.GetType());
            Assert.Equivalent(expected.Terms, actual.Terms, strict: true);
        }

        Assert.Equal(accounts.Length, built.Plan.Accounts.Count);
        Assert.Equal(
            [
                new(Guid.Parse(alexPay.Id), alex, "Alex pay", Guid.Parse(everyday.Id), 11_800_000, new(Forecasting.Frequency.Fortnightly, new(2026, 7, 9)), 345_077),
                new Pay(Guid.Parse(samPay.Id), sam, "Sam pay", Guid.Parse(everyday.Id), 7_800_000, new(Forecasting.Frequency.Monthly, new(2026, 7, 15)), null),
            ], built.Plan.Pays.OrderBy(p => p.Name));
        Assert.Equal([new Flow(Guid.Parse(power.Id), "Power", FlowKind.Bill, Guid.Parse(card.Id), null, 30_000, new(Forecasting.Frequency.Quarterly, new(2026, 11, 10)), Indexation.Inflation)], built.Plan.Flows);
        Assert.Equal([new SpendingLine(Guid.Parse(groceries.Id), "Groceries", Guid.Parse(everyday.Id), 25_000)], built.Plan.Spending);
        Assert.Empty(built.Gaps);
    }

    [Fact]
    public async Task Set_aside_envelope_is_reduced_by_its_bills()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var (bills, repairs) = ((await home.AddCategoryAsync()).Id, (await home.AddCategoryAsync()).Id);
        // 44,150 a month is 529,800 a year: 10,188.46 a week, so 10,189.
        await AddItemAsync(home, everyday, RecurringKind.Bill, -44_150, "Insurance", Day(2027, 1, 5), category: bills);
        await home.GetAsync<ListBudgetsResponse>("/v1/budgets");
        async Task<Envelope> AddAsync(string name, long weekly, string category) => await home.PostAsync<Envelope>($"/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = name, Kind = EnvelopeKind.SetAside, WeeklyCents = weekly, CategoryIds = { category } });
        await AddAsync("Bills", 10_189, bills);
        var other = await AddAsync("Repairs", 3_000, repairs);

        await using var scope = host.Services.CreateAsyncScope();
        var built = await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, new(2027, 12, 31), Ct);

        Assert.Equal([(Guid.Parse(other.Id), 3_000L)], built.Plan.Spending.Select(s => (s.Id, s.WeeklyCents)));
        Assert.Equal(["Insurance"], built.Plan.Flows.Select(f => f.Name));
    }

    [Fact]
    public async Task Events_total_the_month_figure()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var api = new ProsperaApiClient(home.Client);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_001));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        await AddItemAsync(home, everyday, RecurringKind.Income, 345_077, "Salary", Day(2027, 1, 7), Frequency.Fortnightly, home.Alex);
        await AddItemAsync(home, everyday, RecurringKind.Bill, -4_313, "Phone", Day(2027, 1, 9));

        foreach (var person in new[] { "", home.Alex.Id, home.Sam.Id })
        {
            var run = await api.RunForecastAsync(new() { Years = 1, PersonId = person }, Ct);
            var point = run.Points.Single(p => p.Date.Equals(Day(2027, 3, 31)));
            (ForecastFigure, long)[] figures =
            [
                (ForecastFigure.MoneyIn, point.MoneyInCents), (ForecastFigure.MoneyOut, -point.MoneyOutCents), (ForecastFigure.OneOff, point.OneOffCents),
                (ForecastFigure.InterestCharged, -point.InterestChargedCents), (ForecastFigure.InterestEarned, point.InterestEarnedCents),
            ];
            foreach (var (figure, cents) in figures)
            {
                var events = await api.ListForecastEventsAsync(new() { Years = 1, PersonId = person, Figure = figure, From = Day(2027, 3, 1), To = Day(2027, 3, 31) }, Ct);
                Assert.Equal((cents, cents), (events.TotalCents, events.Events.Sum(e => e.AmountCents)));
            }

            Assert.NotEqual(0, point.MoneyInCents);
        }

        // Pages follow on, and hold every event once.
        var (all, token) = (new List<ForecastEvent>(), "");
        long total;
        do
        {
            var page = await api.ListForecastEventsAsync(new() { Years = 10, PageToken = token, AccountId = everyday.Id }, Ct);
            Assert.InRange(page.Events.Count, 1, 200);
            all.AddRange(page.Events);
            (token, total) = (page.NextPageToken, page.TotalCents);
        }
        while (token.Length > 0);
        Assert.Equal(total, all.Sum(e => e.AmountCents));
        Assert.Equal(all.Select(e => e.Sequence).Distinct().Order(), all.Select(e => e.Sequence));
        Assert.True(all.Count > 200);
        Assert.Equal(ForecastEventKind.BillOut, Assert.Single((await api.ListForecastEventsAsync(new() { Years = 1, Kind = ForecastEventKind.BillOut, To = Day(2027, 1, 31) }, Ct)).Events).Kind);

        // Two people's shares make up the household's.
        var (household, alex, sam) = (await RunAsync(home), await RunAsync(home, person: home.Alex.Id), await RunAsync(home, person: home.Sam.Id));
        Assert.Equal(household.Points.Select(p => p.NetWorthCents), alex.Points.Zip(sam.Points, (a, s) => a.NetWorthCents + s.NetWorthCents));
        Assert.Equal(household.Points.Select(p => p.MoneyOutCents), alex.Points.Zip(sam.Points, (a, s) => a.MoneyOutCents + s.MoneyOutCents));
        Assert.DoesNotContain(sam.Accounts, a => a.Id == loan.Id);
    }

    [Fact]
    public async Task Thirty_years_runs_inside_two_seconds()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        for (var i = 0; i < 20; i++) await AddItemAsync(home, everyday, RecurringKind.Bill, -4_000 - i, $"Bill {i}", Day(2027, 1, 1 + i));
        await home.SpendAsync(everyday, Day(2026, 12, 20), -100_000);
        await RunAsync(home, 30);   // the first one pays for compiling

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var run = await RunAsync(home, 30);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
        Assert.Equal(Day(2056, 12, 31), run.End);
    }

    [Fact]
    public async Task Run_stores_nothing()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        await home.SpendAsync(await home.AddAsync(opening: 900_000), Day(2026, 12, 20), -100_000);
        Task<long> RowsAsync() => fixture.WithDatabaseAsync(db => db.Database.SqlQueryRaw<long>("""
            SELECT sum((xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM %I', tablename), false, true, '')))[1]::text::bigint)::bigint AS "Value"
            FROM pg_tables WHERE schemaname = 'public'
            """).SingleAsync(Ct), host);
        var before = await RowsAsync();

        await RunAsync(home, 5);
        await home.GetAsync<ListForecastEventsResponse>("/v1/forecast/events?years=5");

        Assert.Equal(before, await RowsAsync());
    }

    [Fact]
    public async Task What_cannot_be_run_is_refused_plainly()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        foreach (var wrong in new RunForecastRequest[] { new() { Years = 7 }, new() { PersonId = Guid.NewGuid().ToString() }, new() { ScenarioIds = { Guid.NewGuid().ToString() } } })
            await home.PostRawAsync("/v1/forecast:run", wrong).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal(Day(2031, 12, 31), (await RunAsync(home, 0)).End);

        var shares = await home.AddAsync(AccountKind.Shares);
        await home.RecordAsync(shares, Day(2026, 12, 1), 10_000_000_000_000);
        Assert.Equal(Day(2026, 12, 1), Assert.Single((await RunAsync(home)).Accounts).ValuedOn);
        await home.PutAsync<Contract.AccountTerms>($"/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 5000 } });
        await home.PostRawAsync("/v1/forecast:run", new RunForecastRequest { Years = 30 }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Theory]
    [InlineData("2026-01-01", "2026-12-27", "2026-09-28", "2026-12-27")]   // up to yesterday, a Sunday
    [InlineData("2026-01-01", "2026-12-24", "2026-09-21", "2026-12-20")]   // the latest week may be missing some
    [InlineData("2026-12-08", "2026-12-27", "2026-12-14", "2026-12-27")]   // records begin on a Tuesday
    [InlineData("2026-12-22", "2026-12-27", null, null)]                   // no full week yet
    public void The_weeks_averaged_are_full_ones(string begin, string latest, string? from, string? to)
    {
        var weeks = Weeks.Of(DateOnly.Parse(begin, null), DateOnly.Parse(latest, null), Today);
        Assert.Equal((from, to), (weeks?.From.ToString("yyyy-MM-dd", null), weeks?.To.ToString("yyyy-MM-dd", null)));
    }
}
