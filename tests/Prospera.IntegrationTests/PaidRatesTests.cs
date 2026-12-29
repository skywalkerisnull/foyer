using System.Net;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Prospera.Contracts.V1;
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

        Assert.Equal([(Day(2026, 1, 1), 75), (Day(2026, 10, 1), 50)], await RatesAsync(savings));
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

    [Theory]
    [InlineData(AccountKind.Offset), InlineData(AccountKind.Transaction)]
    public async Task Another_account_that_is_paid_interest_is_told_and_has_nothing_to_use(AccountKind kind)
    {
        var account = await AddAsync(kind);
        await PayAsync(account, 150, 150, 150, 150, 150, 150);

        var seen = await ReadAsync(account);

        Assert.Equal((PaidRateState.OnlyTold, 150, false), (seen.State, seen.RateBp, seen.HasUseBp));
        Assert.DoesNotContain("/paid-rate/use", await browser.ReadPageAsync($"/prospera/accounts/{account.Id}"), StringComparison.Ordinal);
        await home.PostRawAsync(At(account) + ":use", new UsePaidRateRequest { Version = seen.Version, Offer = seen.Offer }).AssertRefusedAsync(StatusCode.FailedPrecondition);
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
