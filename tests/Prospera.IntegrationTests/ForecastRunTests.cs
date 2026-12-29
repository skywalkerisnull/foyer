using System.Globalization;
using Google.Type;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Forecast;
using static Prospera.IntegrationTests.Household;
using Contract = Prospera.Contracts.V1;
using Frequency = Prospera.Contracts.V1.Frequency;
using Indexation = Prospera.Forecasting.Indexation;

namespace Prospera.IntegrationTests;

/// <summary>Forecasts from what is stored. Each test has its own database, because a forecast is of everything in it.</summary>
public class ForecastRunTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the last thirteen full weeks are 28 September to 27 December.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);

    /// <summary>The sums here are of thirteen weeks. <see cref="ForecastTrendTests"/> has the usual year.</summary>
    private static readonly (string, string) Quarter = ("Prospera:ForecastLearns", "13");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RunForecastResponse> RunAsync(Household home, int years = 1, string person = "") =>
        home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = years, PersonId = person });

    private static long[] BalancesOf(RunForecastResponse run, Account account)
    {
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(account.Id);
        return [.. run.Points.Select(p => p.BalancesCents[at])];
    }

    /// <summary>Moves a cent out of an account yesterday, so that every week up to today is known to be complete.</summary>
    private static async Task ImportedToYesterdayAsync(Household home, Account account)
    {
        var (paid, saved) = (await home.SpendAsync(account, Day(2026, 12, 27), -1), await home.SpendAsync(await home.AddAsync(AccountKind.Savings), Day(2026, 12, 27), 1));
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = saved.Id });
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
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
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

    /// <summary>$2,600.00 leaves for the joint account and arrives the day after. Over 13 weeks that is $200.00 a week.</summary>
    [Fact]
    public async Task A_transfer_marked_on_both_accounts_is_in_the_average_once()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, joint) = (await home.AddAsync(opening: 1_000_000), await home.AddAsync(home.NewJointAccount()));
        await home.SpendAsync(everyday, Day(2026, 9, 28), 1_300_000, "Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1_300, "Corner store");
        var api = new Server.Web.ProsperaApiClient(home.Client);
        // They had a category when they were marked, so Prospera left them for a person instead of linking them.
        var category = (await home.AddCategoryAsync()).Id;
        foreach (var (account, on, cents, other) in new[] { (everyday, Day(2026, 10, 5), -260_000L, joint), (joint, Day(2026, 10, 6), 260_000L, everyday) })
        {
            await api.MarkTransferToAccountAsync(new() { TransactionId = (await home.SpendAsync(account, on, cents, "Moved", category)).Id, AccountId = other.Id }, TestContext.Current.CancellationToken);
        }

        Assert.Equal(20_000, (await RunAsync(home)).Gaps.Single(g => g.Kind == ForecastGapKind.TransfersFromHistory).WeeklyCents);
    }

    [Fact]
    public async Task No_envelopes_uses_13_week_average()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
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
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        var run = await RunAsync(home);

        (string, ForecastGapKind, long)[] gaps = [.. run.Gaps.Select(g => (g.Name, g.Kind, g.WeeklyCents)).OrderBy(g => g.Kind)];
        Assert.Equal(
            [
                (loan.Name, ForecastGapKind.NoTerms, 20_000L), (savings.Name, ForecastGapKind.NoTerms, 0L), (home.Alex.DisplayName, ForecastGapKind.SpendingFromHistory, 50_001L),
                (home.Alex.DisplayName, ForecastGapKind.IncomeFromHistory, 100_000L), (loan.Name, ForecastGapKind.TransfersFromHistory, 20_000L),
                (loan.Name, ForecastGapKind.OldRecords, 0L),
            ],
            gaps.OrderBy(g => g.Item2).ThenBy(g => g.Item1 == loan.Name ? 0 : 1));
        Assert.All(run.Gaps, g => Assert.NotEmpty(g.Message));
        Assert.Contains("can't be projected", run.Gaps.Single(g => g.AccountId == loan.Id && g.Kind == ForecastGapKind.NoTerms).Message);
        var spending = run.Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal((Day(2026, 9, 28), Day(2026, 12, 27)), (spending.HistoryFrom, spending.HistoryTo));

        // Monday to Thursday is 50001 x 4 / 7. The average weeks' other money moves on each Monday, today included.
        const long Opening = 1_000_000 - 999_999 + 1_300_000 - 700_001 + 50_000 - 260_000;
        const long December = 50_001 * 4 / 7;
        // Friday 1 January to Sunday 31 January is the rest of the first week and four whole ones, with four Mondays.
        const long January = 50_001 - December + 4 * 50_001;
        Assert.Equal([Opening, Opening - December + 80_000, Opening - December - January + 5 * 80_000], BalancesOf(run, everyday)[..3]);
        Assert.Equal((400_000, January + 80_000), (run.Points[2].MoneyInCents, run.Points[2].MoneyOutCents));
        // The loan was charged nothing, so all of the 20,000 comes off it.
        Assert.Equal([-49_740_000, -49_720_000, -49_640_000], BalancesOf(run, loan)[..3]);
        Assert.All(BalancesOf(run, savings), b => Assert.Equal(200_000, b));
        Assert.Equal((Day(2026, 12, 28), Day(2027, 12, 31)), (run.Start, run.End));
        Assert.Equal(run.End, run.Points[^1].Date);
    }

    [Fact]
    public async Task Loan_without_terms_is_a_gap_and_stays_flat()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 5_000_000);
        var loan = await AddLoanAsync(home, 50_000_000);
        await AddItemAsync(home, everyday, RecurringKind.Transfer, -323_600, "Loan repayment", Day(2027, 1, 15), other: loan);

        var run = await RunAsync(home);

        Assert.Contains(run.Gaps, g => g.Kind == ForecastGapKind.NoTerms && g.AccountId == loan.Id);
        Assert.All(BalancesOf(run, loan), b => Assert.Equal(-50_000_000, b));
        // Taking the repayments out of cash alone would have net worth fall by all of them.
        Assert.All(BalancesOf(run, everyday), b => Assert.Equal(5_000_000, b));
        Assert.Contains("repayments are left out", run.Gaps.Single(g => g.Kind == ForecastGapKind.NoTerms).Message);

        // With terms the loan is projected, and the transfer isn't paid as well.
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        run = await RunAsync(home);
        Assert.Equal([ForecastGapKind.RepaidByTerms], run.Gaps.Where(g => g.AccountId == loan.Id).Select(g => g.Kind));
        Assert.True(BalancesOf(run, loan)[^1] > -50_000_000);
        Assert.Equal(run.Points[3].LoanRepaymentsCents, run.Points[3].MoneyOutCents);
    }

    [Fact]
    public async Task Loan_without_terms_goes_by_its_own_history()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 90_000_000);
        var (loan, drawn) = (await AddLoanAsync(home, 1_390_000), await AddLoanAsync(home, 50_000_000));
        foreach (var month in new[] { 10, 11, 12 })
        {
            // 91,000 a month less 26,000 of interest: 273,000 less 78,000 over the 13 weeks is 15,000 a week.
            await home.SpendAsync(loan, Day(2026, month, 1), -26_000, "Interest");
            await PayAsync(month, loan, 91_000);
        }

        await ImportedToYesterdayAsync(home, everyday);
        // More was drawn than repaid, so this one's average would say it is growing.
        await home.SpendAsync(drawn, Day(2026, 10, 6), -5_000_000, "Redraw");
        await PayAsync(10, drawn, 100_000);

        var run = await RunAsync(home, 5);

        var gap = run.Gaps.Single(g => g.Kind == ForecastGapKind.NoTerms && g.AccountId == loan.Id);
        Assert.Equal((15_000, Day(2026, 9, 28)), (gap.WeeklyCents, gap.HistoryFrom));
        // 1,195,000 is owed. Today's Monday, then 4 in January.
        var owed = BalancesOf(run, loan);
        Assert.Equal([-1_195_000, -1_180_000, -1_120_000], owed[..3]);
        // 273,000 a quarter is 21,000 a week from the everyday account, so 6,000 a week is what the loan costs.
        Assert.Equal(-6_000 * 4, run.Points[2].NetWorthCents - run.Points[1].NetWorthCents);
        // 79 weeks of 15,000 and one of 10,000 clear it, on 3 July 2028. Nothing is paid after that.
        var ends = run.Points.Select(p => p.Date).ToList();
        Assert.Equal((-10_000, 0, 0), (owed[ends.IndexOf(Day(2028, 6, 30))], owed[ends.IndexOf(Day(2028, 7, 31))], owed[^1]));
        Assert.Equal((21_000, 0), (run.Points[ends.IndexOf(Day(2028, 7, 31))].MoneyOutCents, run.Points[^1].MoneyOutCents));
        Assert.All(BalancesOf(run, drawn), b => Assert.Equal(-54_900_000, b));

        async Task PayAsync(int month, Account to, long cents)
        {
            var (paid, received) = (await home.SpendAsync(everyday, Day(2026, month, 2), -cents, "Loan"), await home.SpendAsync(to, Day(2026, month, 2), cents, "Repayment"));
            await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
        }
    }

    [Theory]
    [InlineData(RecurringKind.Income)]
    [InlineData(RecurringKind.Bill)]
    [InlineData(RecurringKind.Transfer)]
    public async Task Adding_a_suggested_item_does_not_count_it_twice(RecurringKind kind)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 9_000_000);
        var joint = await home.AddAsync(home.NewJointAccount());
        for (var day = new DateOnly(2026, 9, 28); day < Today; day = day.AddDays(7))
        {
            var on = Day(day.Year, day.Month, day.Day);
            await home.SpendAsync(everyday, on, kind == RecurringKind.Income ? 100_000 : -100_000, "Weekly thing");
            if (kind != RecurringKind.Transfer) continue;
            await home.SpendAsync(joint, on, 100_000, "From Alex");
        }

        await home.SpendAsync(everyday, Day(2026, 12, 27), -1_300, "Corner store");
        // Money moved to the joint account isn't linked, so only a person can say it is a transfer.
        var found = (await home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions")).Suggestions.Single(s => s.AccountId == everyday.Id);
        var before = await RunAsync(home);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Weekly thing", Kind = kind, AccountId = everyday.Id, OtherAccountId = kind == RecurringKind.Transfer ? joint.Id : "", AmountCents = found.AmountCents, Varies = found.Varies,
            PersonId = kind == RecurringKind.Income ? home.Alex.Id : "", Frequency = found.Frequency, FirstDue = found.NextDue, MatchText = found.MatchText,
            CategoryId = kind == RecurringKind.Transfer ? "" : (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
        });
        Assert.Equal(Day(2026, 12, 28), found.NextDue);

        var after = await RunAsync(home);

        Assert.True(after.Points.Sum(p => p.MoneyInCents) <= before.Points.Sum(p => p.MoneyInCents));
        // An average is spent by the day and a bill on its day, so the last bill may fall in the run with only some of its week.
        Assert.True(after.Points.Sum(p => p.MoneyOutCents) <= before.Points.Sum(p => p.MoneyOutCents) + (kind == RecurringKind.Bill ? 100_000 : 0));
        // Only the corner store is left in the average.
        Assert.Equal(100, after.Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory && g.Name == home.Alex.DisplayName).WeeklyCents);
        Assert.DoesNotContain(after.Gaps, g => g.Kind is ForecastGapKind.IncomeFromHistory or ForecastGapKind.TransfersFromHistory);
        Assert.Equal(kind == RecurringKind.Income ? 400_000 : 0, after.Points[2].MoneyInCents);
    }

    [Fact]
    public async Task Repayments_that_are_not_linked_are_taken_as_transfers_and_said()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 9_000_000);
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        foreach (var month in new[] { 8, 10, 11, 12 })   // August is before the weeks averaged
        {
            await home.SpendAsync(everyday, Day(2026, month, 2), -323_600 - month, "Loan");
            await home.SpendAsync(loan, Day(2026, month, 2), 323_600 + month, "Repayment");
        }

        await ImportedToYesterdayAsync(home, everyday);
        var gap = (await RunAsync(home)).Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory);
        // They can be nothing else, so they aren't spent as well as repaid by the loan's terms.
        Assert.Equal((3, 0), (gap.TransferSuggestions, gap.WeeklyCents));
        Assert.Contains("3 payments that look like transfers", gap.Message);

        await home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        gap = (await RunAsync(home)).Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory);
        Assert.Equal((0, 0), (gap.TransferSuggestions, gap.WeeklyCents));
    }

    [Fact]
    public async Task Built_plan_matches_a_hand_built_plan()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var offset = await home.AddAsync(home.NewJointAccount(AccountKind.Offset, 4_000_000));
        var card = await home.AddAsync(home.NewJointAccount(AccountKind.CreditCard, -120_000));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday, offset) });
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{card.Id}/terms",
            new SetAccountTermsRequest { Card = new() { RateBp = 2099, StatementDay = 20, DueDay = 14, PaidInFull = true, PaidFromAccountId = everyday.Id } });
        var alexPay = await AddItemAsync(home, everyday, RecurringKind.Income, 345_077, "Alex pay", Day(2026, 7, 9), Frequency.Fortnightly, home.Alex);
        var samPay = await AddItemAsync(home, everyday, RecurringKind.Income, 500_000, "Sam pay", Day(2026, 7, 15), Frequency.Monthly, home.Sam);
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{alexPay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, NetPerPayCents = 345_077 });
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{samPay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 7_800_000 });
        var power = await AddItemAsync(home, card, RecurringKind.Bill, -30_000, "Power", Day(2026, 11, 10), Frequency.Quarterly);
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        var groceries = await home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = "Groceries", Kind = EnvelopeKind.Spending, WeeklyCents = 25_000, CategoryIds = { (await home.AddCategoryAsync()).Id } });

        await using var scope = host.Services.CreateAsyncScope();
        var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, Ct)).Until(new(2027, 12, 31));

        var (alex, sam) = (Guid.Parse(home.Alex.Id), Guid.Parse(home.Sam.Id));
        Owner[] both = [new(alex, 5000, 0), new(sam, 5000, 1)];
        PlanAccount[] accounts =
        [
            new(Guid.Parse(everyday.Id), everyday.Name, AccountType.Cash, 900_000, both),
            new(Guid.Parse(offset.Id), offset.Name, AccountType.Offset, 4_000_000, both),
            new(Guid.Parse(card.Id), card.Name, AccountType.Card, -120_000, both, new Forecasting.CardTerms(2099, 20, 14, true, 0, Guid.Parse(everyday.Id))),
            new(Guid.Parse(loan.Id), loan.Name, AccountType.Loan, -50_000_000, [new(alex, 10_000, 0)],
                new Forecasting.LoanTerms([new(new(2026, 1, 1), 600)], Forecasting.RepaymentType.PrincipalAndInterest, null, new(2051, 1, 1), new(Forecasting.Frequency.Monthly, new(2026, 2, 1)), 0,
                    Guid.Parse(everyday.Id), [Guid.Parse(offset.Id)], 1, null, OffsetDays: [new(Guid.Parse(offset.Id), Forecasting.DaySpan.Always)])),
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

    private static Task<RecurringItem> RaiseAsync(Household home, RecurringItem item, long cents, Date from, Date? last = null) =>
        home.PutAsync<RecurringItem>($"/prospera/v1/recurring/{item.Id}", new UpdateRecurringItemRequest
        {
            Name = item.Name, Kind = item.Kind, AccountId = item.AccountId, OtherAccountId = item.OtherAccountId, PersonId = item.PersonId, CategoryId = item.CategoryId, AmountCents = cents, AmountFrom = from,
            Frequency = item.Frequency, FirstDue = item.FirstDue, LastDue = last, MatchText = item.MatchText, TimeZone = item.TimeZone, Version = item.Version,
        });

    /// <summary>
    /// $118,000 a year paid fortnightly, on 2 July and each 14 days after it, first entered for 31 December. The refunds are from
    /// "FF" of the figures script: 26 pays in the year, 17 from 5 November, and 13 from 31 December.
    /// </summary>
    [Theory]
    [InlineData("2026-06-04", "2026-06-04", 26, 31_995, false)]     // entered late, with the whole history
    [InlineData("2026-06-04", "2026-11-05", 17, 360_150, false)]    // a job that really started in November
    [InlineData("2026-06-04", null, 13, 518_998, false)]            // the account shows that it wasn't paid
    [InlineData(null, null, 26, 31_995, true)]                      // nothing to go by
    [InlineData("2026-10-01", "2026-10-08", 26, 31_995, true)]      // there from the start of a history that begins part-way
    [InlineData("2026-09-14", "2026-11-05", 17, 360_150, false)]    // not there at the start of one
    public async Task The_first_tax_year_has_the_pays_from_before_the_item(string? history, string? paidFrom, int pays, long refund, bool assumed)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        if (history is not null) await home.SpendAsync(everyday, DayOf(history), -1_300, "Corner store");
        if (paidFrom is not null)
        {
            // The pay was less before November. Its amount doesn't matter to telling it.
            for (var day = DateOnly.Parse(paidFrom, CultureInfo.InvariantCulture); day < Today; day = day.AddDays(14))
                await home.SpendAsync(everyday, DayOf($"{day:yyyy-MM-dd}"), day.Month < 11 ? 300_000 : 345_077, "Halcyon payroll");
        }

        var item = await AddItemAsync(home, everyday, RecurringKind.Income, 345_077, "Halcyon payroll", Day(2026, 12, 31), Frequency.Fortnightly, home.Alex);
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{item.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, NetPerPayCents = 345_077 });

        var year = (await RunAsync(home)).TaxYears.Single(y => y.EndsIn == 2027);

        Assert.Equal((pays * 453_846L, -refund), (year.Lines.Single(l => l.Kind == ForecastTaxLineKind.Pay).Cents, year.SettledCents));
        Assert.Equal(assumed ? ["Halcyon payroll"] : [], year.AssumedSinceJuly);

        static Date DayOf(string day) => DateOnly.Parse(day, CultureInfo.InvariantCulture) is var d ? Day(d.Year, d.Month, d.Day) : default!;
    }

    [Fact]
    public async Task A_job_that_starts_further_ahead_has_no_pays_before_it()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var item = await AddItemAsync(home, await home.AddAsync(opening: 900_000), RecurringKind.Income, 345_077, "Halcyon payroll", Day(2027, 1, 14), Frequency.Fortnightly, home.Alex);
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{item.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, NetPerPayCents = 345_077 });

        var year = (await RunAsync(home)).TaxYears.Single(y => y.EndsIn == 2027);

        // 14 January to 17 June.
        Assert.Equal(12 * 453_846L, year.Lines.Single(l => l.Kind == ForecastTaxLineKind.Pay).Cents);
    }

    [Fact]
    public async Task A_rents_months_before_the_item_count_too()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        var unit = await home.AddAsync(AccountKind.Property);
        await home.RecordAsync(unit, Day(2026, 12, 1), 50_000_000);
        var rent = await AddItemAsync(home, everyday, RecurringKind.Income, 200_000, "Rent", Day(2027, 1, 10));
        var rates = await AddItemAsync(home, everyday, RecurringKind.Bill, -50_000, "Rates", Day(2027, 2, 10), Frequency.Quarterly);
        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { ItemIds = { rent.Id, rates.Id }, LossesReduceOtherIncome = true });

        var year = (await RunAsync(home)).TaxYears.First(y => y.EndsIn == 2027);

        // Twelve rents, and the rates of August, November, February and May.
        Assert.Equal(12 * 200_000 - 4 * 50_000, year.Lines.Single(l => l.Kind == ForecastTaxLineKind.NetRent).Cents);
        Assert.Equal(["Rates", "Rent"], year.AssumedSinceJuly.Order());
    }

    [Fact]
    public async Task A_new_amount_that_pay_details_leave_unused_is_said()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var item = await AddItemAsync(home, await home.AddAsync(opening: 900_000), RecurringKind.Income, 345_077, "Salary", Day(2026, 12, 31), Frequency.Fortnightly, home.Alex);
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{item.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, NetPerPayCents = 345_077 });
        Assert.DoesNotContain((await RunAsync(home)).Gaps, g => g.Kind == ForecastGapKind.PayAmountNotUsed);

        item = await RaiseAsync(home, item, 360_000, Day(2027, 1, 28));

        var gap = (await RunAsync(home)).Gaps.Single(g => g.Kind == ForecastGapKind.PayAmountNotUsed);
        Assert.Equal((item.Id, "Salary"), (gap.ItemId, gap.Name));
        Assert.Equal("The forecast uses the pay details, so the new amount from 28 January 2027 isn't used. To see it now, add a pay change under What if. Once it starts, change the pay before tax and after tax in its pay details.", gap.Message);
    }

    /// <summary>Pay lands in the everyday account, goes on to one that holds it for the loan, and from there to the loan.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]     // the holding account is counted in the budget, and the envelope names the loan instead of it
    public async Task A_loan_paid_two_steps_from_the_pay_is_money_out_once(bool counted)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var api = new ProsperaApiClient(home.Client);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        var holding = await home.AddAsync(home.NewJointAccount(AccountKind.Savings, opening: 1_000_000));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(holding) });
        await AddItemAsync(home, everyday, RecurringKind.Transfer, -350_000, "To loan holding", Day(2027, 1, 1), other: holding);
        await api.ListBudgetsAsync(Ct);
        if (counted) await api.SetBudgetAccountAsync(new() { AccountId = holding.Id, InBudget = true }, Ct);
        // Less than the repayment, so nothing is left over in it.
        await api.CreateEnvelopeAsync(new() { BudgetId = $"{BudgetEntity.JointId}", Name = "Home loan", Kind = EnvelopeKind.SetAside, WeeklyCents = 50_000, AccountIds = { (counted ? loan : holding).Id } }, Ct);

        var run = await RunAsync(home);

        // The twelve month ends of 2027: nothing is due before then.
        var months = run.Points.Skip(2).Take(12).ToList();
        Assert.Equal((Day(2027, 1, 31), Day(2027, 12, 31)), (months[0].Date, months[^1].Date));
        Assert.All(months, m => Assert.InRange(m.LoanRepaymentsCents, 300_000, 350_000));
        Assert.Equal(months.Select(m => m.LoanRepaymentsCents), months.Select(m => m.MoneyOutCents));
        // What left the everyday account each month is the transfer and nothing else.
        var balances = BalancesOf(run, everyday);
        Assert.All(balances.Skip(1).Zip(balances.Skip(2)), b => Assert.Equal(-350_000, b.Second - b.First));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]     // paid by a person's own account: the joint envelope pays nothing of it
    public async Task An_envelope_pays_the_repayments_it_covers_once(bool transfer, bool paidElsewhere)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        var own = await home.AddAsync(opening: 9_000_000);
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(paidElsewhere ? own : joint) });
        if (transfer) await AddItemAsync(home, joint, RecurringKind.Transfer, -300_000, "Home loan", Day(2027, 1, 1), other: loan);
        var insurance = (await home.AddCategoryAsync()).Id;
        await AddItemAsync(home, joint, RecurringKind.Bill, -10_000, "Insurance", Day(2027, 1, 4), Frequency.Weekly, category: insurance);
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = "Home", Kind = EnvelopeKind.SetAside, WeeklyCents = 110_000, CategoryIds = { insurance }, AccountIds = { loan.Id } });

        await using var scope = host.Services.CreateAsyncScope();
        var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, Ct)).Until(new(2027, 12, 31));

        // The bill is taken off here, and the repayment as the forecast goes.
        var line = Assert.Single(built.Plan.Spending);
        Assert.Equal(100_000, line.WeeklyCents);
        Assert.Equal(paidElsewhere ? null : [Guid.Parse(loan.Id)], line.Repays?.Accounts);

        var (from, to) = (Day(2027, 1, 4), Day(2027, 1, 10));
        var spent = await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, From = from, To = to, Kind = ForecastEventKind.Spending }, Ct);
        var repaid = (await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, From = Day(2027, 1, 1), To = Day(2027, 1, 1), AccountId = (paidElsewhere ? own : joint).Id }, Ct)).Events
            .Single(e => e.Kind == ForecastEventKind.TransferOut).AmountCents;
        // What a month's repayment comes to a week, rounded up to a cent.
        Assert.Equal(paidElsewhere ? -100_000 : -(100_000 + Math.Floor(repaid * 12 / 52m)), (decimal)spent.Events.Sum(e => e.AmountCents));
    }

    private static Task<Envelope> EnvelopeAsync(Household home, string name, EnvelopeKind kind, long weekly, string[]? categories = null, params Account[] accounts) =>
        home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = name, Kind = kind, WeeklyCents = weekly, CategoryIds = { categories ?? [] }, AccountIds = { accounts.Select(a => a.Id) } });

    private static async Task<BuiltPlan> BuiltAsync(ProsperaFactory host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, Ct)).Until(new(2027, 12, 31));
    }

    [Fact]
    public async Task Spending_outside_every_envelope_goes_on()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        var (food, other) = ((await home.AddCategoryAsync()).Id, (await home.AddCategoryAsync()).Id);
        await home.SpendAsync(joint, Day(2026, 10, 5), -13_000, "Dentist", other);
        await home.SpendAsync(joint, Day(2026, 11, 2), -13_000, "Dentist", other);
        await home.SpendAsync(joint, Day(2026, 12, 1), -99_900, "Grocer", food);
        await home.SpendAsync(joint, Day(2026, 12, 27), -1_300, "Not sorted yet");
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await EnvelopeAsync(home, "Groceries", EnvelopeKind.Spending, 25_000, [food]);

        var built = await BuiltAsync(host);

        // 26,000 over 13 weeks. The groceries are the envelope's, and what isn't sorted may be too: 1,300 over 13 weeks.
        Assert.Equal([("Groceries", 25_000L), ("Spending outside the envelopes", 2_000L)], built.Plan.Spending.Select(s => (s.Name, s.WeeklyCents)));
        var gap = Assert.Single(built.Gaps, g => g.Kind == ForecastGapKind.SpendingOutsideEnvelopes);
        Assert.Equal(("Joint", 2_000L), (gap.Name, gap.WeeklyCents));
        var unsorted = Assert.Single(built.Gaps, g => g.Kind == ForecastGapKind.UnsortedSpending);
        Assert.Equal((100L, 0), (unsorted.WeeklyCents, unsorted.TransferSuggestions));
    }

    [Fact]
    public async Task An_envelope_that_covers_an_account_puts_its_money_there()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        var (shares, savings) = (await home.AddAsync(AccountKind.Shares), await home.AddAsync(AccountKind.Savings));
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 0 } });
        // 67,600 over 13 weeks is 5,200 a week to savings.
        var (paid, saved) = (await home.SpendAsync(joint, Day(2026, 12, 27), -67_600), await home.SpendAsync(savings, Day(2026, 12, 27), 67_600));
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = saved.Id });
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await EnvelopeAsync(home, "Investing", EnvelopeKind.SetAside, 11_600, null, shares);
        await EnvelopeAsync(home, "Travel", EnvelopeKind.SetAside, 11_600, [(await home.AddCategoryAsync()).Id], savings);

        var built = await BuiltAsync(host);
        var run = await RunAsync(home);

        Assert.Equal([("Investing", 11_600L, Guid.Parse(shares.Id)), ("Travel", 5_200L, Guid.Parse(savings.Id)), ("Travel", 6_400L, (Guid?)null)],
            built.Plan.Spending.Select(s => (s.Name, s.WeeklyCents, s.ToAccount)));
        Assert.Equal([(shares.Name, 11_600L), (savings.Name, 5_200L)], run.Gaps.Where(g => g.Kind == ForecastGapKind.EnvelopeTransfer).Select(g => (g.Name, g.WeeklyCents)));
        var set = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SetAsideSpent);
        Assert.Contains("set aside in Travel counts as spent", set.Message);
        Assert.Equal(6_400, set.WeeklyCents);
        // 1 February to 30 April 2027 is 12 weeks and 5 days, Monday to Friday: 5/7 of 11,600 is 8,285.
        Assert.Equal(12 * 11_600 + 8_285, At(shares, 4) - At(shares, 1));

        // With a transfer of its own, nothing more is said, and what is left still goes there.
        await AddItemAsync(home, joint, RecurringKind.Transfer, -50_000, "Index funds", Day(2027, 1, 5), other: shares);
        built = await BuiltAsync(host);
        // 50,000 a month is 11,538.5 a week, so 11,539.
        Assert.Equal((61, Guid.Parse(shares.Id)), built.Plan.Spending.Where(s => s.Name == "Investing").Select(s => (s.WeeklyCents, s.ToAccount!.Value)).Single());
        Assert.DoesNotContain(built.Gaps, g => g.Kind == ForecastGapKind.EnvelopeTransfer && g.AccountId == Guid.Parse(shares.Id));

        long At(Account account, int month) => BalancesOf(run, account)[run.Points.Select(p => p.Date).ToList().FindIndex(d => d.Year == 2027 && d.Month == month)];
    }

    [Theory]
    [InlineData("INTEREST CHARGED", "Repayment", 2_160_000, ForecastGapKind.RentalInterestFromHistory)]
    [InlineData(null, "Unit loan interest", 2_160_000, ForecastGapKind.RentalInterestFromHistory)]
    [InlineData(null, "Repayment", 0, ForecastGapKind.RentalInterestLeftOut)]
    public async Task Interest_of_a_rental_loan_without_terms_is_deducted_when_it_can_be_told(string? charged, string item, long interest, ForecastGapKind said)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 90_000_000);
        var unit = await home.AddAsync(AccountKind.Property);
        await home.RecordAsync(unit, Day(2026, 12, 1), 50_000_000);
        var loan = await AddLoanAsync(home, 40_000_000);
        if (charged is not null) for (var month = 1; month <= 12; month++) await home.SpendAsync(loan, Day(2026, month, 1), -180_000, charged);
        await AddItemAsync(home, everyday, RecurringKind.Transfer, -180_000, item, Day(2027, 1, 1), other: loan);
        var rent = await AddItemAsync(home, everyday, RecurringKind.Income, 200_000, "Rent", Day(2027, 1, 10));
        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { ItemIds = { rent.Id }, LoanAccountId = loan.Id, LossesReduceOtherIncome = true });

        var run = await RunAsync(home);

        // $1,800.00 a month.
        Assert.Equal(interest, Assert.Single((await BuiltAsync(host)).Plan.Rentals).InterestYearlyCents);
        Assert.Equal(loan.Name, Assert.Single(run.Gaps, g => g.Kind == said).Name);
    }

    [Fact]
    public async Task Unsorted_spending_that_looks_like_a_transfer_says_so()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 9_000_000));
        var savings = await home.AddAsync(AccountKind.Savings);
        await home.SpendAsync(joint, Day(2026, 12, 20), -52_000, "Moved to savings");
        await home.SpendAsync(savings, Day(2026, 12, 20), 52_000, "From joint");
        // One of the two went to savings, and nothing says which.
        await home.SpendAsync(joint, Day(2026, 12, 20), -52_000, "Moved again");
        await home.SpendAsync(joint, Day(2026, 12, 27), -13_000, "Hardware");
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await EnvelopeAsync(home, "Groceries", EnvelopeKind.Spending, 25_000, [(await home.AddCategoryAsync()).Id]);

        // The other and the hardware: 65,000 over 13 weeks.
        var run = await RunAsync(home);
        var gap = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.UnsortedSpending);
        Assert.Equal((5_000L, 1), (gap.WeeklyCents, gap.TransferSuggestions));
        Assert.Contains("may be a transfer to your own account", gap.Message);
        // From $50 a week it is among the next steps, and below that among the assumptions.
        var names = await HouseholdNames.LoadAsync(new ProsperaApiClient(home.Client), Ct);
        Assert.Contains(gap, NextSteps.Steps(run.Gaps, names));
        gap.WeeklyCents = 4_999;
        Assert.DoesNotContain(gap, NextSteps.Steps(run.Gaps, names));
    }

    [Fact]
    public async Task What_is_late_is_paid_on_the_first_day_and_late_income_is_not_counted()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1_300, "Up to date");
        await AddItemAsync(home, everyday, RecurringKind.Bill, -215_000, "Home insurance", Day(2026, 12, 23), Frequency.Yearly);
        await AddItemAsync(home, everyday, RecurringKind.Income, 40_000, "Rent from Kit", Day(2026, 12, 22));
        // Missed, not late: 15 days ago.
        await AddItemAsync(home, everyday, RecurringKind.Bill, -7_000, "Gym", Day(2026, 12, 13), Frequency.Yearly);

        var built = await BuiltAsync(host);
        var events = await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, To = Day(2027, 1, 31) }, Ct);

        Assert.Equal([("Home insurance", Day(2026, 12, 28), -215_000L), ("Rent from Kit", Day(2027, 1, 22), 40_000L)],
            events.Events.Where(e => e.Kind is ForecastEventKind.BillOut or ForecastEventKind.IncomeIn).Select(e => (e.Label, e.Date, e.AmountCents)));
        Assert.Equal(["Home insurance"], built.Gaps.Where(g => g.Kind == ForecastGapKind.LatePaidFirst).Select(g => g.Name));
        var late = Assert.Single(built.Gaps, g => g.Kind == ForecastGapKind.LateIncome);
        Assert.Contains("$400.00 was due on 22 December 2026 and hasn't arrived", late.Message);
        Assert.DoesNotContain(built.Gaps, g => g.Kind == ForecastGapKind.OldRecords);
    }

    [Fact]
    public async Task Old_records_are_said_and_what_was_due_since_then_is_counted_once()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        var savings = await home.AddAsync(AccountKind.Savings, 100_000);
        // Every other day until 10 December, so 18 days without any is unusual.
        for (var day = 2; day <= 10; day += 2) await home.SpendAsync(everyday, Day(2026, 12, day), -1_000, "Shop");
        // Savings has shown its side of the transfer, and is up to date.
        await home.SpendAsync(savings, Day(2026, 12, 15), 20_000, "To savings");
        await home.SpendAsync(savings, Day(2026, 12, 27), 5, "Rounding");
        await AddItemAsync(home, everyday, RecurringKind.Income, 300_000, "Employer", Day(2026, 12, 11), Frequency.Fortnightly);
        await AddItemAsync(home, everyday, RecurringKind.Bill, -9_000, "Internet", Day(2026, 12, 9));
        await AddItemAsync(home, everyday, RecurringKind.Bill, -4_000, "Phone", Day(2026, 12, 12));
        await AddItemAsync(home, everyday, RecurringKind.Transfer, -20_000, "To savings", Day(2026, 12, 15), other: savings);

        var built = await BuiltAsync(host);
        var events = await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, To = Day(2026, 12, 28) }, Ct);

        // Pays on 11 and 25 December, the phone, and everyday's side of the transfer. Internet was due before the records end, and is 19 days late.
        Assert.Equal([("Employer", 300_000L), ("Employer", 300_000L), ("Phone", -4_000L), ("To savings", -20_000L)],
            events.Events.Where(e => e.AccountId == everyday.Id && e.Kind != ForecastEventKind.Spending).Select(e => (e.Label, e.AmountCents)).Order());
        Assert.DoesNotContain(events.Events, e => e.AccountId == savings.Id);
        var gap = Assert.Single(built.Gaps, g => g.Kind == ForecastGapKind.OldRecords);
        Assert.Equal(everyday.Name, gap.Name);
        Assert.Contains("Its latest transaction is from 10 December 2026. The regular bills, pays and transfers due since then are counted", gap.Message);
    }

    [Fact]
    public async Task Super_and_dividends_that_went_to_a_closed_account_are_said()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, other) = (await home.AddAsync(opening: 900_000), await home.AddAsync());
        var (super, shares) = (await home.AddAsync(AccountKind.Super), await home.AddAsync(AccountKind.Shares));
        var pay = await AddItemAsync(home, everyday, RecurringKind.Income, 345_077, "Employer", Day(2027, 1, 7), Frequency.Fortnightly, home.Alex);
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11_800_000, SuperAccountId = super.Id });
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 400, IncomeYieldBp = 250, IncomePaidToAccountId = other.Id } });
        ForecastGapKind[] kinds = [ForecastGapKind.SuperLeftOut, ForecastGapKind.DividendsReinvested];
        Assert.DoesNotContain((await BuiltAsync(host)).Gaps, g => kinds.Contains(g.Kind));

        await home.CloseAsync(await home.AccountAsync(super.Id));
        await home.CloseAsync(await home.AccountAsync(other.Id));

        Assert.Equal([(pay.Name, kinds[0]), (shares.Name, kinds[1])], (await BuiltAsync(host)).Gaps.Where(g => kinds.Contains(g.Kind)).Select(g => (g.Name, g.Kind)).OrderBy(g => g.Kind));
    }

    [Fact]
    public async Task Interest_and_dividends_since_July_are_in_the_first_years_tax()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        var savings = await home.AddAsync(AccountKind.Savings, 100_000);
        var shares = await home.AddAsync(AccountKind.Shares);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 0, IncomeYieldBp = 250, IncomePaidToAccountId = everyday.Id } });
        await home.SpendAsync(savings, Day(2026, 6, 30), 900, "CREDIT INTEREST");
        await home.SpendAsync(savings, Day(2026, 7, 31), 1_100, "CREDIT INTEREST");
        await home.SpendAsync(savings, Day(2026, 8, 31), 1_200, "CREDIT INTEREST");
        await home.SpendAsync(everyday, Day(2026, 9, 24), 64_000, "TALLOW DISTRIBUTION");

        var earned = (await BuiltAsync(host)).Plan.RunBack!.Earned!;

        Assert.Equal([(Guid.Parse(savings.Id), false, 2_300L), (Guid.Parse(shares.Id), true, 64_000L)], earned.OrderBy(e => e.Dividends).Select(e => (e.Account, e.Dividends, e.Cents)));
    }

    [Fact]
    public async Task Details_of_an_accounts_old_kind_are_not_used()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, offset, shares) = (await home.AddAsync(opening: 900_000), await home.AddAsync(AccountKind.Offset, 5_000_000), await home.AddAsync(AccountKind.Shares));
        var loan = await AddLoanAsync(home, 40_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday, offset) });
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 400, IncomeYieldBp = 250 } });
        Assert.Equal((1, 250), Used((await BuiltAsync(host)).Plan));

        foreach (var (account, kind) in new[] { (offset, AccountKind.Savings), (shares, AccountKind.Property) })
        {
            var edit = Household.Edit(await home.AccountAsync(account.Id));
            edit.Kind = kind;
            await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
        }

        Assert.Equal((0, 0), Used((await BuiltAsync(host)).Plan));

        static (int, int) Used(Prospera.Forecasting.Plan plan) => (plan.Accounts.Select(a => a.Terms).OfType<Prospera.Forecasting.LoanTerms>().Single().Offsets.Count,
            plan.Accounts.Select(a => a.Terms).OfType<Prospera.Forecasting.GrowthTerms>().Sum(g => g.IncomeYieldBp));
    }

    [Fact]
    public async Task A_later_amount_starts_on_its_date()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var category = (await home.AddCategoryAsync()).Id;
        var item = await AddItemAsync(home, everyday, RecurringKind.Bill, -8_900, "Internet", Day(2027, 1, 12), category: category);
        await RaiseAsync(home, item, -9_500, Day(2027, 2, 12), last: Day(2027, 5, 12));
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        await home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = "Bills", Kind = EnvelopeKind.Spending, WeeklyCents = 3_000, CategoryIds = { category } });

        var events = await new ProsperaApiClient(home.Client).ListForecastEventsAsync(new() { Years = 1, From = Day(2027, 1, 1), To = Day(2027, 6, 30) }, Ct);
        await using var scope = host.Services.CreateAsyncScope();
        var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, Ct)).Until(new(2027, 12, 31));

        Assert.Equal([(Day(2027, 1, 12), -8_900), (Day(2027, 2, 12), -9_500), (Day(2027, 3, 12), -9_500), (Day(2027, 4, 12), -9_500), (Day(2027, 5, 12), -9_500)],
            events.Events.Where(e => e.Label == "Internet").Select(e => (e.Date, e.AmountCents)));
        // 8,900 a month is 2,053.8 a week, so 2,054; 9,500 is 2,192.3, so 2,193. After the last one its money is freed.
        Assert.Equal([(946, null, new DateOnly(2027, 2, 11)), (807, new DateOnly(2027, 2, 12), (DateOnly?)null)],
            built.Plan.Spending.Select(s => (s.WeeklyCents, s.From, s.To)));
        Assert.Equal(("Bills", 2_193L), built.Gaps.Where(g => g.Kind == ForecastGapKind.EnvelopeFreed).Select(g => (g.Name, g.WeeklyCents)).Single());

        // With records that show no other spending in it, nothing is spent from it after the last one.
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1_300, "Not sorted yet");
        built = await BuiltAsync(host);
        Assert.Equal([(946, null, new DateOnly(2027, 2, 11)), (807, new DateOnly(2027, 2, 12), new DateOnly(2027, 5, 12))],
            built.Plan.Spending.Select(s => (s.WeeklyCents, s.From, s.To!.Value)));
        var freed = Assert.Single(built.Gaps, g => g.Kind == ForecastGapKind.EnvelopeFreed);
        Assert.Equal(3_000, freed.WeeklyCents);
        Assert.StartsWith("$30.00 a week is freed once Internet ends in May 2027", freed.Message);
    }

    [Fact]
    public async Task Payments_from_before_a_price_rise_stay_out_of_the_average()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(opening: 900_000);
        for (var day = new DateOnly(2026, 9, 28); day < Today; day = day.AddDays(7))
            await home.SpendAsync(everyday, Day(day.Year, day.Month, day.Day), day < new DateOnly(2026, 11, 30) ? -10_000 : -12_000, "Lessons");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1_300, "Corner store");
        var item = await AddItemAsync(home, everyday, RecurringKind.Bill, -10_000, "Lessons", Day(2026, 9, 28), Frequency.Weekly);
        await RaiseAsync(home, item, -12_000, Day(2026, 11, 30));

        var run = await RunAsync(home);

        // 1,300 over 13 weeks: only the corner store.
        Assert.Equal(100, run.Gaps.Single(g => g.Kind == ForecastGapKind.SpendingFromHistory && g.Name == home.Alex.DisplayName).WeeklyCents);
    }

    [Theory]
    [InlineData(EnvelopeKind.SetAside)]
    [InlineData(EnvelopeKind.Spending)]
    public async Task An_envelope_is_reduced_by_its_bills(EnvelopeKind kind)
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var (bills, repairs, food) = ((await home.AddCategoryAsync()).Id, (await home.AddCategoryAsync()).Id, (await home.AddCategoryAsync()).Id);
        // 44,150 a month is 529,800 a year: 10,188.46 a week, so 10,189.
        await AddItemAsync(home, everyday, RecurringKind.Bill, -44_150, "Insurance", Day(2027, 1, 5), category: bills);
        await AddItemAsync(home, everyday, RecurringKind.Bill, -1_000, "Garden", Day(2027, 1, 4), Frequency.Weekly, category: repairs);
        // More than its envelope has, which then adds nothing.
        await AddItemAsync(home, everyday, RecurringKind.Bill, -5_000, "Meal kit", Day(2027, 1, 4), Frequency.Weekly, category: food);
        await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets");
        async Task<Envelope> AddAsync(string name, long weekly, string category) => await home.PostAsync<Envelope>($"/prospera/v1/budgets/{BudgetEntity.JointId}/envelopes",
            new CreateEnvelopeRequest { Name = name, Kind = kind, WeeklyCents = weekly, CategoryIds = { category } });
        await AddAsync("Bills", 10_189, bills);
        await AddAsync("Food", 4_000, food);
        var other = await AddAsync("Repairs", 3_000, repairs);

        await using var scope = host.Services.CreateAsyncScope();
        var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Today, Ct)).Until(new(2027, 12, 31));

        Assert.Equal([(Guid.Parse(other.Id), 2_000L)], built.Plan.Spending.Where(s => s.WeeklyCents > 0).Select(s => (s.Id, s.WeeklyCents)));
        // The others are there for a scenario to set, with what their bills come to.
        Assert.Equal([("Bills", 10_189L), ("Food", 5_000L), ("Repairs", 1_000L)], built.Plan.Spending.Select(s => (s.Name, s.Kept!.BillsWeekly)).Order());
        Assert.Equal(["Garden", "Insurance", "Meal kit"], built.Plan.Flows.Select(f => f.Name).Order());
    }

    [Fact]
    public async Task Events_total_the_month_figure()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var api = new ProsperaApiClient(home.Client);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_001));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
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
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 900_000));
        var loan = await AddLoanAsync(home, 50_000_000);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = LoanTerms(everyday) });
        for (var i = 0; i < 20; i++) await AddItemAsync(home, everyday, RecurringKind.Bill, -4_000 - i, $"Bill {i}", Day(2027, 1, 1 + i));
        await home.SpendAsync(everyday, Day(2026, 12, 20), -100_000);
        await RunAsync(home, 30);   // the first one pays for compiling

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var run = await RunAsync(home, 30);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
        Assert.Equal(Day(2056, 12, 31), run.End);
    }

    [Fact]
    public async Task One_run_gives_each_persons_part_too()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        var (everyday, alexs) = (await home.AddAsync(home.NewJointAccount(opening: 900_001)), await home.AddAsync(opening: 5_000));
        await AddItemAsync(home, everyday, RecurringKind.Bill, -4_001, "Bill", Day(2027, 1, 1));
        await AddItemAsync(home, alexs, RecurringKind.Transfer, -101, "Share", Day(2027, 1, 2), other: everyday);

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, ByPerson = true });

        Assert.Equal([home.Alex.Id, home.Sam.Id], run.People.Select(p => p.PersonId));
        foreach (var (at, point) in run.Points.Index())
        {
            Assert.Equal(point.BalancesCents, point.BalancesCents.Select((_, i) => run.People.Sum(p => p.Points[at].BalancesCents[i])));
            Assert.Equal((point.MoneyInCents, point.MoneyOutCents, point.NetWorthCents), (run.People.Sum(p => p.Points[at].MoneyInCents), run.People.Sum(p => p.Points[at].MoneyOutCents), run.People.Sum(p => p.Points[at].NetWorthCents)));
        }

        // The same as each person's own forecast.
        foreach (var part in run.People)
        {
            var own = await RunAsync(home, 1, part.PersonId);
            Assert.Equal(own.Points.Select(p => (p.Date, p.MoneyInCents, p.MoneyOutCents, p.NetWorthCents)), part.Points.Select(p => (p.Date, p.MoneyInCents, p.MoneyOutCents, p.NetWorthCents)));
        }

        Assert.Empty((await RunAsync(home)).People);
        await home.PostRawAsync("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, ByPerson = true, PersonId = home.Sam.Id }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Run_stores_nothing()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        await home.SpendAsync(await home.AddAsync(opening: 900_000), Day(2026, 12, 20), -100_000);
        Task<long> RowsAsync() => fixture.WithDatabaseAsync(db => db.Database.SqlQueryRaw<long>("""
            SELECT sum((xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM %I', tablename), false, true, '')))[1]::text::bigint)::bigint AS "Value"
            FROM pg_tables WHERE schemaname = 'prospera'
            """).SingleAsync(Ct), host);
        var before = await RowsAsync();

        await RunAsync(home, 5);
        await home.GetAsync<ListForecastEventsResponse>("/prospera/v1/forecast/events?years=5");

        Assert.Equal(before, await RowsAsync());
    }

    [Fact]
    public async Task What_cannot_be_run_is_refused_plainly()
    {
        await using var host = fixture.OnNewDatabase(Today, chosen: Quarter);
        using var home = await CreateAsync(fixture, host);
        foreach (var wrong in new RunForecastRequest[] { new() { Years = 7 }, new() { PersonId = Guid.NewGuid().ToString() }, new() { ScenarioIds = { Guid.NewGuid().ToString() } } })
            await home.PostRawAsync("/prospera/v1/forecast:run", wrong).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Equal(Day(2031, 12, 31), (await RunAsync(home, 0)).End);

        var shares = await home.AddAsync(AccountKind.Shares);
        await home.RecordAsync(shares, Day(2026, 12, 1), 10_000_000_000_000);
        Assert.Equal(Day(2026, 12, 1), Assert.Single((await RunAsync(home)).Accounts).ValuedOn);
        await home.PutAsync<Contract.AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 5000 } });
        await home.PostRawAsync("/prospera/v1/forecast:run", new RunForecastRequest { Years = 30 }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Theory]
    [InlineData("2026-01-01", "2026-12-27", "2026-09-28", "2026-12-27")]   // up to yesterday, a Sunday
    [InlineData("2026-01-01", "2026-12-24", "2026-09-21", "2026-12-20")]   // the latest week may be missing some
    [InlineData("2026-12-08", "2026-12-27", "2026-12-14", "2026-12-27")]   // records begin on a Tuesday
    [InlineData("2026-12-22", "2026-12-27", null, null)]                   // no full week yet
    public void The_weeks_averaged_are_full_ones(string begin, string latest, string? from, string? to)
    {
        var weeks = Weeks.Of(DateOnly.Parse(begin, null), DateOnly.Parse(latest, null), Today, 13);
        Assert.Equal((from, to), (weeks?.From.ToString("yyyy-MM-dd", null), weeks?.To.ToString("yyyy-MM-dd", null)));
    }
}
