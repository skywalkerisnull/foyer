using System.Net;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// The rate that a savings account's interest shows, on 5 December 2026: offered, used, undone and dismissed. $20,000 from 1 January 2026, paid on each 1st from
/// July for the month before, with a finished statement on the last. Every figure is invented.
/// </summary>
public sealed class PaidRatesTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const long Opening = 20_000_00;
    private const string NoLongerFits = "the rate you entered no longer fits its interest";

    private readonly ProsperaFactory host = fixture.OnNewDatabase(new(2026, 12, 5));
    private Household home = null!;
    private HttpClient browser = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private async Task<Account> AddAsync(AccountKind kind = AccountKind.Savings, long opening = Opening)
    {
        var request = home.NewAccount(kind, opening);
        (request.Name, request.Source) = ("Rainy day", BalanceSource.Transactions);
        return await home.AddAsync(request);
    }

    /// <summary>Interest on each 1st, from July to December, each for the month before at its own rate.</summary>
    private async Task PayAsync(Account account, params int[] rates) => await ReconcileAsync(account, await PayAloneAsync(account, rates));

    /// <summary>A finished statement of 1 December with all there is on it.</summary>
    private async Task ReconcileAsync(Account account, long cents)
    {
        var address = $"/prospera/v1/accounts/{account.Id}/reconciliation";
        var open = await home.PostAsync<Reconciliation>(address, new StartReconciliationRequest { StatementDate = Day(2026, 12, 1), ClosingCents = cents });
        var lines = (await home.GetAsync<AccountReconciliation>(address)).Lines.Select(l => l.TransactionId);
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { lines } });
        var version = (await home.GetAsync<AccountReconciliation>(address)).Open.Version;
        await home.PostAsync<FinishReconciliationResponse>($"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest { Version = version });
    }

    /// <returns>What it holds then, from an opening of $20,000.</returns>
    private async Task<long> PayAloneAsync(Account account, params int[] rates)
    {
        var balance = Opening;
        foreach (var (i, bp) in rates.Index())
        {
            var on = new DateOnly(2026, 12, 1).AddMonths(i + 1 - rates.Length);
            var cents = (long)decimal.Round((decimal)balance * bp * DateTime.DaysInMonth(on.AddDays(-1).Year, on.AddDays(-1).Month) / 3_650_000, MidpointRounding.AwayFromZero);
            await home.SpendAsync(account, Day(on.Year, on.Month, on.Day), cents, "Interest paid");
            balance += cents;
        }

        return balance;
    }

    private Task<AccountTerms> EnterAsync(Account account, uint version, int bp, int bonus = 0, BonusRule rule = BonusRule.Never) =>
        home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms", new SetAccountTermsRequest { Version = version, Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = bp } }, BonusBp = bonus, BonusRule = rule } });

    private static string At(Account account) => $"/prospera/v1/accounts/{account.Id}/paidRate";
    private Task<PaidRate> ReadAsync(Account account) => home.GetAsync<PaidRate>(At(account));
    private Task<PaidRate> UseAsync(Account account, PaidRate seen) => home.PostAsync<PaidRate>(At(account) + ":use", new UsePaidRateRequest { Version = seen.Version, Offer = seen.Offer });
    private Task<PaidRate> UndoAsync(Account account, PaidRate seen) => home.PostAsync<PaidRate>(At(account) + ":undo", new UndoPaidRateRequest { Version = seen.Version });
    private Task<PaidRate> DismissAsync(Account account, PaidRate seen) => home.PostAsync<PaidRate>(At(account) + ":dismiss", new DismissPaidRateRequest { Offer = seen.Offer });
    private async Task<(Google.Type.Date, int)[]> RatesAsync(Account account) => [.. ((await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms")).Savings?.Rates ?? []).Select(r => (r.From, r.RateBp))];
    private async Task<int> ListedAsync() => (await home.GetAsync<ListPaidRatesResponse>("/prospera/v1/paidRates")).Rates.Count;

    [Fact]
    public async Task Without_a_rate_it_is_offered_used_and_undone_and_changes_nothing_until_then()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 475, 475, 475);

        var seen = await ReadAsync(savings);

        Assert.Equal((PaidRateState.Offered, 475, 475, 5, false), (seen.State, seen.RateBp, seen.UseBp, seen.Agreeing, seen.HasEnteredBp));
        Assert.Equal((Day(2026, 7, 1), Day(2026, 11, 30)), (seen.From, seen.Through));
        Assert.Empty(await RatesAsync(savings));
        // Only a rate that was entered can stop fitting.
        Assert.Equal(0, await ListedAsync());

        var used = await UseAsync(savings, seen);
        Assert.Equal((PaidRateState.Fits, 475), (used.State, used.EnteredBp));
        Assert.Equal([(Day(2026, 7, 1), 475)], await RatesAsync(savings));

        var undone = await UndoAsync(savings, used);
        Assert.Equal((PaidRateState.Dismissed, null), (undone.State, undone.Undo));
        Assert.Empty(await RatesAsync(savings));
        // It can still be used.
        Assert.Equal(PaidRateState.Fits, (await UseAsync(savings, undone)).State);
        await home.PostRawAsync(At(savings) + ":use", new UsePaidRateRequest { Version = undone.Version, Offer = undone.Offer }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task One_entered_that_no_longer_fits_is_said_once_until_another_is_paid()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 500, 500, 500, 475, 475, 475);
        await EnterAsync(savings, 0, 500);

        var seen = await ReadAsync(savings);
        Assert.Equal((PaidRateState.Differs, 475, 500, 1), (seen.State, seen.RateBp, seen.EnteredBp, await ListedAsync()));
        Assert.Equal([(Day(2026, 7, 1), 500)], seen.Earlier.Select(e => (e.From, e.RateBp)));
        Assert.Contains(NoLongerFits, await browser.GetStringAsync("/prospera/_parts/attention", TestContext.Current.CancellationToken), StringComparison.Ordinal);

        Assert.Equal(PaidRateState.Dismissed, (await DismissAsync(savings, seen)).State);

        Assert.Equal((0, PaidRateState.Dismissed), (await ListedAsync(), (await ReadAsync(savings)).State));
        Assert.DoesNotContain(NoLongerFits, await browser.GetStringAsync("/prospera/_parts/attention", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal([(Day(2026, 1, 1), 500)], await RatesAsync(savings));
        await home.PostRawAsync(At(savings) + ":dismiss", new DismissPaidRateRequest { Offer = "475-20200101" }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task Used_the_rates_from_before_and_the_bonus_stay_and_undone_both_are_as_they_were()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 500, 500, 500, 475, 475, 475);
        await EnterAsync(savings, 0, 75, 425, BonusRule.Always);

        var used = await UseAsync(savings, await ReadAsync(savings));

        Assert.Equal([(Day(2026, 1, 1), 75), (Day(2026, 9, 1), 50)], await RatesAsync(savings));
        Assert.Equal((PaidRateState.Fits, 475, 425), (used.State, used.EnteredBp, used.BonusBp));
        await UndoAsync(savings, used);
        Assert.Equal([(Day(2026, 1, 1), 75)], await RatesAsync(savings));
        Assert.Equal(425, (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{savings.Id}/terms")).Savings.BonusBp);
    }

    [Fact]
    public async Task Months_without_the_bonus_are_said_and_not_averaged()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 50, 475, 475);

        var seen = await ReadAsync(savings);

        Assert.Equal((475, 4, 1), (seen.RateBp, seen.Agreeing, seen.Less));
        Assert.Contains("1 of those 5 payments was much less", await browser.ReadPageAsync($"/prospera/accounts/{savings.Id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Until_a_finished_statement_agrees_it_only_says_how_to_see_the_rate()
    {
        var savings = await AddAsync();
        var held = await PayAloneAsync(savings, 500, 500, 500, 475, 475, 475);
        await EnterAsync(savings, 0, 500);
        // A balance that somebody typed is no statement.
        await home.RecordAsync(savings, Day(2026, 12, 1), held);

        var seen = await ReadAsync(savings);
        Assert.Equal((PaidRateState.Unproven, 0, "", 0), (seen.State, seen.RateBp, seen.Offer, await ListedAsync()));
        Assert.Empty(seen.Months);
        var page = await browser.ReadPageAsync($"/prospera/accounts/{savings.Id}");
        Assert.Contains("reconcile a statement</a>, to see what it pays.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/paid-rate/use", page, StringComparison.Ordinal);

        await ReconcileAsync(savings, held);
        Assert.Equal((PaidRateState.Differs, 475, 1), ((await ReadAsync(savings)).State, (await ReadAsync(savings)).RateBp, await ListedAsync()));
    }

    /// <summary>Interest at 4.75% on each 1st from July, as a bank's file gives it with what the account held after it.</summary>
    private static string InterestFile(long? balance)
    {
        var (held, text) = (Opening, "Date,Amount,Description,Balance\n");
        for (var on = new DateOnly(2026, 7, 1); on.Year == 2026; on = on.AddMonths(1))
        {
            var cents = (long)decimal.Round((decimal)held * 475 * on.AddDays(-1).Day / 3_650_000, MidpointRounding.AwayFromZero);
            held += cents;
            text += FormattableString.Invariant($"{on:dd/MM/yyyy},{cents / 100m:0.00},Interest paid,{(balance is null ? "" : $"{(held + balance.Value) / 100m:0.00}")}\n");
        }

        return text;
    }

    private async Task<Import> ImportAsync(Account account, string text, string name)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = name, Content = ByteString.CopyFromUtf8(text) });
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        return await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
    }

    [Fact]
    public async Task A_files_own_balance_bears_the_rate_out_for_as_long_as_the_account_agrees_and_the_import_is_there()
    {
        var savings = await AddAsync();
        await ImportAsync(savings, InterestFile(balance: null), "without.csv");
        Assert.Equal(PaidRateState.Unproven, (await ReadAsync(savings)).State);

        // It brings nothing new, but says what the bank has.
        var same = await ImportAsync(savings, InterestFile(balance: 0), "with.csv");
        Assert.Equal((0, 6), (same.Result.Saved, same.Result.AlreadyImported));
        Assert.Equal((PaidRateState.Offered, 475), ((await ReadAsync(savings)).State, (await ReadAsync(savings)).RateBp));

        // A correction since takes that away by itself, and back again.
        var now = await home.AccountAsync(savings.Id);
        var corrected = Edit(now);
        corrected.OpeningBalanceCents = Opening + 2_000_00;
        now = await home.PutAsync<Account>($"/prospera/v1/accounts/{savings.Id}", corrected);
        Assert.Equal(PaidRateState.Unproven, (await ReadAsync(savings)).State);
        corrected = Edit(now);
        corrected.OpeningBalanceCents = Opening;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{savings.Id}", corrected);
        Assert.Equal(PaidRateState.Offered, (await ReadAsync(savings)).State);

        // So does removing the import that said it. The rows are the other's, and stay.
        await home.RemoveImportAsync(same);
        Assert.Equal(6, (await home.TransactionsAsync(savings)).Count);
        Assert.Equal(PaidRateState.Unproven, (await ReadAsync(savings)).State);
    }

    /// <summary>A file is rarely fetched on the day interest is paid.</summary>
    [Fact]
    public async Task A_files_balance_from_weeks_after_the_last_interest_bears_the_rate_out_too()
    {
        var savings = await AddAsync();
        // Fetched before December's interest, with the last paid on 1 November.
        var rows = InterestFile(balance: 0).TrimEnd().Split('\n')[..^1];
        var held = decimal.Parse(rows[^1].Split(',')[^1], System.Globalization.CultureInfo.InvariantCulture);
        string With(decimal balance) => string.Join('\n', [.. rows, FormattableString.Invariant($"20/11/2026,100.00,Deposit,{balance:0.00}")]) + "\n";

        await ImportAsync(savings, With(held + 90), "differs.csv");
        Assert.Equal(PaidRateState.Unproven, (await ReadAsync(savings)).State);

        await ImportAsync(savings, With(held + 100), "agrees.csv");
        Assert.Equal((PaidRateState.Offered, 475), ((await ReadAsync(savings)).State, (await ReadAsync(savings)).RateBp));
    }

    [Fact]
    public async Task A_files_balance_that_differs_bears_nothing_out()
    {
        var savings = await AddAsync();

        await ImportAsync(savings, InterestFile(balance: 1_500_00), "differs.csv");

        Assert.Equal((PaidRateState.Unproven, 0), ((await ReadAsync(savings)).State, (await ReadAsync(savings)).RateBp));
    }

    [Fact]
    public async Task While_the_rate_moves_the_last_months_is_offered_as_that()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 450, 450, 450, 465, 478, 490);
        await EnterAsync(savings, 0, 450);

        var seen = await ReadAsync(savings);
        Assert.Equal((PaidRateState.Differs, 490, Day(2026, 11, 1), 1), (seen.State, seen.RateBp, seen.From, await ListedAsync()));
        Assert.Equal([(465, true), (478, true), (490, false)], seen.Moving.TakeLast(3).Select(m => (m.RateBp, m.IsBetween)));
        Assert.Contains("The rate has been moving: about 4.65%, about 4.78%, 4.9%.", await browser.ReadPageAsync($"/prospera/accounts/{savings.Id}"), StringComparison.Ordinal);

        await UseAsync(savings, seen);
        Assert.Equal([(Day(2026, 1, 1), 450), (Day(2026, 11, 1), 490)], await RatesAsync(savings));
        Assert.Equal(0, await ListedAsync());
    }

    [Theory]
    [InlineData("Withholding tax", -30_00)]
    [InlineData("Interest adjustment", 1_00)]
    public async Task With_tax_taken_out_or_interest_corrected_each_month_nothing_is_offered(string text, long cents)
    {
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 475, 475, 475);
        foreach (var month in new[] { 7, 8, 9, 10, 11, 12 }) await home.SpendAsync(savings, Day(2026, month, 1), cents, text);

        await NothingAsync(savings);
    }

    [Fact]
    public async Task An_opening_nobody_gave_a_missing_month_or_a_statement_that_differs_offers_nothing()
    {
        var unknown = await AddAsync(opening: 0);
        await PayAloneAsync(unknown, 475, 475, 475, 475, 475, 475);
        await NothingAsync(unknown);

        var differs = await AddAsync();
        await PayAsync(differs, 475, 475, 475, 475, 475, 475);
        Assert.Equal(PaidRateState.Offered, (await ReadAsync(differs)).State);
        await home.RecordAsync(differs, Day(2026, 11, 30), 12_345_00);
        await NothingAsync(differs);

        var missing = await AddAsync();
        await PayAsync(missing, 475, 475, 475, 475, 475, 475);
        var september = (await home.TransactionsAsync(missing)).Single(t => t.Date.Month == 9);
        (await home.DeleteRawAsync($"/prospera/v1/transactions/{september.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(5, (await home.TransactionsAsync(missing)).Count);
        await NothingAsync(missing);
    }

    [Fact]
    public async Task Interest_that_goes_to_another_account_and_an_offset_paid_nothing_have_no_rate()
    {
        var (savings, offset) = (await AddAsync(), await AddAsync(AccountKind.Offset));
        await home.SpendAsync(savings, Day(2026, 11, 2), 50_00, "Deposit");
        await home.SpendAsync(offset, Day(2026, 11, 2), 50_00, "Deposit");

        await NothingAsync(savings);
        await NothingAsync(offset);
        // It isn't said to be 0% either.
        Assert.DoesNotContain("paid-rate", await browser.ReadPageAsync($"/prospera/accounts/{offset.Id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_everyday_account_that_is_paid_interest_is_told_and_has_nothing_to_use()
    {
        var account = await AddAsync(AccountKind.Transaction);
        await PayAsync(account, 150, 150, 150, 150, 150, 150);

        var seen = await ReadAsync(account);

        Assert.Equal((PaidRateState.OnlyTold, 150, false), (seen.State, seen.RateBp, seen.HasUseBp));
        Assert.DoesNotContain("/paid-rate/use", await browser.ReadPageAsync($"/prospera/accounts/{account.Id}"), StringComparison.Ordinal);
        await home.PostRawAsync(At(account) + ":use", new UsePaidRateRequest { Version = seen.Version, Offer = seen.Offer }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    /// <summary>Links the account to a new home loan for a time.</summary>
    private async Task LinkAsync(Account account, Google.Type.Date? from = null, Google.Type.Date? to = null)
    {
        var (loan, everyday) = (home.NewAccount(AccountKind.Mortgage, -500_000_00), await home.AddAsync(opening: 90_000_00));
        (loan.Name, loan.Source) = ("Home loan", BalanceSource.Transactions);
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{(await home.AddAsync(loan)).Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2053, 1, 1), RepaymentFrequency = Frequency.Monthly,
                FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1, OffsetPeriods = new() { Periods = { new OffsetPeriod { AccountId = account.Id, From = from, To = to } } },
            },
        });
    }

    /// <summary>What the forecast goes by for the account, and the gaps that name it.</summary>
    private async Task<(Forecasting.SavingsTerms? Terms, int Gaps)> PlannedAsync(Account account)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var plan = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(new(2026, 12, 5), TestContext.Current.CancellationToken)).Until(new(2027, 12, 31));
        return (plan.Plan.Accounts.Single(a => a.Id == Guid.Parse(account.Id)).Terms as Forecasting.SavingsTerms, await GapsAsync(account));
    }

    private async Task<int> GapsAsync(Account account) =>
        (await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 })).Gaps.Count(g => g.Kind == ForecastGapKind.NoTerms && g.AccountId == account.Id);

    /// <summary>The version before goes on running for a moment beside this one, and knows nothing of the column.</summary>
    [Fact]
    public async Task An_account_that_the_version_before_adds_may_be_paid_interest()
    {
        var id = Guid.CreateVersion7();
        Assert.Equal(1, await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync(
            $"INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents) VALUES ({id}, 'Added before', 'Bank', 'Savings', '', 'Transactions', '2026-01-01', 100000)",
            TestContext.Current.CancellationToken), host));

        Assert.False(await fixture.WithDatabaseAsync(db => db.Accounts.Where(a => a.Id == id).Select(a => a.NoInterest).SingleAsync(TestContext.Current.CancellationToken), host));
    }

    [Fact]
    public async Task One_linked_to_a_loan_is_paid_none_and_is_asked_for_nothing()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 500, 500, 500, 475, 475, 475);
        Assert.Equal(1, (await PlannedAsync(savings)).Gaps);
        await EnterAsync(savings, 0, 500);
        Assert.Equal((500, 1), ((await PlannedAsync(savings)).Terms!.BaseRates[0].RateBp, await ListedAsync()));

        // The interest of 1 December is for the time before, so it is no sign that it goes on.
        await LinkAsync(savings, from: Day(2026, 11, 28));

        var seen = await ReadAsync(savings);
        Assert.Equal((PaidRateState.NoInterest, 0, "", null, 0), (seen.State, seen.RateBp, seen.Offer, seen.StillPaidOn, await ListedAsync()));
        Assert.Equal((null, 0), await PlannedAsync(savings));
        var page = await browser.ReadPageAsync($"/prospera/accounts/{savings.Id}");
        Assert.Contains("Pays no interest: it takes it off Home loan instead.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("interest rate", page, StringComparison.Ordinal);
        Assert.DoesNotContain("But it was paid interest", page, StringComparison.Ordinal);
        Assert.Equal([(Day(2026, 1, 1), 500)], await RatesAsync(savings));
    }

    [Fact]
    public async Task One_linked_for_a_time_goes_back_by_itself()
    {
        var (until, over, later) = (await AddAsync(), await AddAsync(), await AddAsync());
        foreach (var account in new[] { until, over }) await EnterAsync(account, 0, 475);

        await LinkAsync(until, from: Day(2026, 11, 1), to: Day(2027, 1, 31));
        await LinkAsync(over, to: Day(2026, 8, 31));
        await LinkAsync(later, from: Day(2027, 3, 1));

        Assert.Equal(PaidRateState.NoInterest, (await ReadAsync(until)).State);
        var terms = (await PlannedAsync(until)).Terms!;
        Assert.Equal((475, false, true), (terms.BaseRates[0].RateBp, terms.IsPaidFor(new(2027, 1, 31)), terms.IsPaidFor(new(2027, 2, 1))));
        Assert.True((await PlannedAsync(over)).Terms!.IsPaidFor(new(2026, 12, 5)));
        Assert.NotEqual(PaidRateState.NoInterest, (await ReadAsync(over)).State);
        Assert.Equal(PaidRateState.Unspecified, (await ReadAsync(later)).State);
    }

    [Fact]
    public async Task Somebody_can_say_that_it_is_paid_none_and_take_it_back()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 500, 500, 500, 475, 475, 475);
        await EnterAsync(savings, 0, 500);
        var address = $"/prospera/accounts/{savings.Id}";

        using var said = await browser.SendFormAsync(address, $"{address}/interest");
        Assert.Equal(HttpStatusCode.Redirect, said.StatusCode);

        Assert.Equal((true, PaidRateState.NoInterest, 0), ((await home.AccountAsync(savings.Id)).NoInterest, (await ReadAsync(savings)).State, await ListedAsync()));
        Assert.Equal((null, 0), await PlannedAsync(savings));
        var page = await browser.ReadPageAsync(address);
        Assert.Contains("No interest.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("interest rate", page, StringComparison.Ordinal);
        // Another change to the account leaves it.
        var renamed = Edit(await home.AccountAsync(savings.Id));
        renamed.Name = "Holidays";
        Assert.True((await home.PutAsync<Account>($"/prospera/v1/accounts/{savings.Id}", renamed)).NoInterest);

        using var back = await browser.SendFormAsync(address, $"{address}/interest");
        Assert.Equal((false, PaidRateState.Differs), ((await home.AccountAsync(savings.Id)).NoInterest, (await ReadAsync(savings)).State));
        Assert.Equal(500, (await PlannedAsync(savings)).Terms!.BaseRates[0].RateBp);
        Assert.Equal(2, (await home.ChangesAsync(savings.Id)).Count(c => c.Fields.Any(f => f.Field == "no_interest")));

        var card = Edit(await AddAsync(AccountKind.CreditCard, -1_000_00));
        card.NoInterest = true;
        await home.PutRawAsync($"/prospera/v1/accounts/{card.Id}", card).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Interest_that_goes_on_coming_is_said_on_the_page_once_and_turns_nothing_back()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 475, 475, 475);
        await LinkAsync(savings, from: Day(2026, 10, 15));

        var seen = await ReadAsync(savings);
        Assert.Equal((PaidRateState.NoInterest, Day(2026, 12, 1), 0), (seen.State, seen.StillPaidOn, await ListedAsync()));
        var address = $"/prospera/accounts/{savings.Id}";
        Assert.Contains("But it was paid interest on 1 Dec 2026.", await browser.ReadPageAsync(address), StringComparison.Ordinal);

        using var right = await browser.SendFormAsync(address, $"{address}/paid-rate/dismiss");
        Assert.Equal((PaidRateState.NoInterest, null), ((await ReadAsync(savings)).State, (await ReadAsync(savings)).StillPaidOn));
        Assert.DoesNotContain("But it was paid interest", await browser.ReadPageAsync(address), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_whose_imports_are_from_before_balances_were_kept_shows_no_figure()
    {
        var savings = await AddAsync();
        await ImportAsync(savings, InterestFile(balance: 0), "before.csv");
        Assert.Equal(PaidRateState.Offered, (await ReadAsync(savings)).State);
        var id = Guid.Parse(savings.Id);
        await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.AccountId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.BankBalanceCents, (long?)null).SetProperty(i => i.BankBalanceOn, (DateOnly?)null)), host);

        var seen = await ReadAsync(savings);

        Assert.Equal(6, (await home.TransactionsAsync(savings)).Count);
        Assert.Equal((PaidRateState.Unproven, 0, "", 0), (seen.State, seen.RateBp, seen.Offer, await ListedAsync()));
        Assert.Empty(seen.Months);
        var page = await browser.ReadPageAsync($"/prospera/accounts/{savings.Id}");
        Assert.Contains("Import a newer file</a>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("% a year", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_offset_account_linked_to_nothing_can_use_what_it_has_paid()
    {
        var offset = await AddAsync(AccountKind.Offset);
        await PayAsync(offset, 150, 150, 150, 150, 150, 150);
        Assert.Equal((null, 0), await PlannedAsync(offset));

        var used = await UseAsync(offset, await ReadAsync(offset));

        Assert.Equal((PaidRateState.Fits, 150), (used.State, (await PlannedAsync(offset)).Terms!.BaseRates[0].RateBp));
    }

    [Fact]
    public async Task A_loan_or_a_card_has_none()
    {
        foreach (var kind in new[] { AccountKind.CreditCard, AccountKind.Mortgage })
        {
            using var answer = await home.Client.GetAsync(At(await AddAsync(kind, -1_000_00)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        }
    }

    [Fact]
    public async Task On_the_page_one_tap_uses_it_and_another_takes_it_back()
    {
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 475, 475, 475);
        var address = $"/prospera/accounts/{savings.Id}";
        Assert.Contains("Has paid about 4.75% a year since July 2026.", await browser.ReadPageAsync(address), StringComparison.Ordinal);

        using var used = await browser.SendFormAsync(address, $"{address}/paid-rate/use");
        Assert.Equal(HttpStatusCode.Redirect, used.StatusCode);
        Assert.Equal([(Day(2026, 7, 1), 475)], await RatesAsync(savings));
        Assert.Contains("The forecast goes by this now.", await browser.ReadPageAsync(address + "?paid=used"), StringComparison.Ordinal);

        using var undone = await browser.SendFormAsync(address, $"{address}/paid-rate/undo");
        Assert.Empty(await RatesAsync(savings));
        var said = (await home.ChangesAsync(savings.Id)).Select(c => c.Action).ToList();
        Assert.Contains("paid_rate_used", said);
        Assert.Contains("paid_rate_undone", said);
    }

    [Fact, Setting("prospera.paid_rate_fits")]
    public async Task How_far_out_is_too_far_is_what_the_home_says()
    {
        await using var wide = host.WithWebHostBuilder(b => b.UseSetting("Prospera:PaidRateFits", "50"));
        var savings = await AddAsync();
        await PayAsync(savings, 475, 475, 475, 475, 475, 475);
        await EnterAsync(savings, 0, 500);
        using var other = await CreateAsync(fixture, wide);

        Assert.Equal((PaidRateState.Differs, PaidRateState.Fits), ((await ReadAsync(savings)).State, (await other.GetAsync<PaidRate>(At(savings))).State));
    }

    private async Task NothingAsync(Account account)
    {
        var seen = await ReadAsync(account);
        Assert.Equal((PaidRateState.Unspecified, 0, ""), (seen.State, seen.RateBp, seen.Offer));
        Assert.Empty(seen.Months);
    }
}
