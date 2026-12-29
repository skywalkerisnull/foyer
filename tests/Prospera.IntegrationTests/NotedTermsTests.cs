using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The rates and offset accounts in a bank's notes on a loan: offered, accepted, undone and dismissed, on 5 December 2026. Every number, date and rate is invented.</summary>
public sealed class NotedTermsTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const string Notes = "2026-02-03,0.00,PLEASE NOTE FROM 09 Feb 2026 YOUR DEBIT INT RATE IS 5.35%\n2026-05-20,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS 4.85%\n"
        + "2026-09-07,0.00,PLEASE NOTE FROM 07 Sep 2026 YOUR DEBIT INT RATE IS 5.10%\n2026-10-01,0.00,ACCOUNT #1234 ADDED AS OFFSET ACCOUNT\n2026-11-30,-1000.00,INTEREST CHARGED\n";

    private static readonly (Google.Type.Date, int)[] Typed = [(Day(2026, 10, 15), 510)];
    private static readonly (Google.Type.Date, int)[] Banks = [(Day(2026, 2, 9), 535), (Day(2026, 6, 1), 485), (Day(2026, 9, 7), 510)];

    private readonly ProsperaFactory host = fixture.OnNewDatabase(new(2026, 12, 5));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!, loan = null!;

    private string Page => $"/prospera/accounts/{loan.Id}";
    private string Address => $"/prospera/v1/accounts/{loan.Id}/notedTerms";

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        everyday = await home.AddAsync(opening: 10_000_000);
        loan = await AddLoanAsync(home);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    internal static Task<Account> AddLoanAsync(Household home, AccountKind kind = AccountKind.Mortgage)
    {
        var request = home.NewAccount(kind, -40_000_000);
        (request.Name, request.Source) = ("Home loan", BalanceSource.Transactions);
        return home.AddAsync(request);
    }

    internal static async Task<Import> ImportAsync(Household home, Account account, string rows = Notes)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "loan.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n" + rows) });
        return await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    internal static Task<AccountTerms> EnterAsync(Household home, Account loan, Account from, uint version, params (Google.Type.Date From, int Bp)[] rates) =>
        home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
        {
            Version = version,
            Loan = new()
            {
                RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 12, 15), PaidFromAccountId = from.Id, ChargeDay = 1,
                Rates = { rates.Select(r => new RateStep { From = r.From, RateBp = r.Bp }) },
            },
        });

    private Task<NotedTerms> ReadAsync() => home.GetAsync<NotedTerms>(Address);

    private Task<NotedTerms> UseAsync(NotedTerms seen, params int[] lines) => home.PostAsync<NotedTerms>(Address + ":use", new UseNotedTermsRequest { Version = seen.Version, Offer = seen.Offer, Lines = { lines.Length > 0 ? lines : seen.Lines } });

    private Task<NotedTerms> UndoAsync(NotedTerms seen) => home.PostAsync<NotedTerms>(Address + ":undo", new UndoNotedTermsRequest { Version = seen.Version });

    private Task<NotedTerms> DismissAsync(NotedTerms seen) => home.PostAsync<NotedTerms>(Address + ":dismiss", new DismissNotedTermsRequest { Offer = seen.Offer });

    private async Task<(Google.Type.Date, int)[]> RatesAsync() => [.. (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Loan.Rates.Select(r => (r.From, r.RateBp))];

    private async Task<int> OfferedAsync() => (await home.GetAsync<ListNotedTermsResponse>("/prospera/v1/notedTerms")).Loans.Count;

    [Fact]
    public async Task Accepted_they_join_the_terms_and_undone_the_terms_are_as_they_were()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        var seen = await ReadAsync();
        Assert.Equal((NotedTermsState.Offered, true, 510), (seen.State, seen.HasTerms, seen.NotedNowBp));
        Assert.Equal([NotedEffect.Added, NotedEffect.Added, NotedEffect.Added, NotedEffect.Joined], seen.Rates.Select(r => r.Effect));
        Assert.Equal(Banks, seen.Result.Rates.Select(r => (r.From, r.RateBp)));
        Assert.Equal([1, 2, 3], seen.Lines);
        Assert.Null(seen.Undo);
        Assert.Equal(1, await OfferedAsync());

        var used = await UseAsync(seen);

        Assert.Equal(Banks, await RatesAsync());
        Assert.Equal((NotedTermsState.Unspecified, ""), (used.State, used.Offer));
        Assert.Equal(Typed, used.Undo.Rates.Select(r => (r.From, r.RateBp)));
        Assert.Equal(0, await OfferedAsync());

        var undone = await UndoAsync(used);

        Assert.Equal(Typed, await RatesAsync());
        Assert.Equal(NotedTermsState.Dismissed, undone.State);
        Assert.Null(undone.Undo);
        Assert.Equal(0, await OfferedAsync());
        await home.PostRawAsync(Address + ":undo", new UndoNotedTermsRequest { Version = undone.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        // Dismissed or undone, they can still be used.
        Assert.Equal(Typed, (await UseAsync(undone, 1, 2, 3)).Undo.Rates.Select(r => (r.From, r.RateBp)));
    }

    /// <summary>$400,000 for the 30 nights of November at 5.10% is $1,676.71.</summary>
    [Theory]
    [InlineData(AccountKind.CarLoan), InlineData(AccountKind.OtherLoan)]
    public async Task A_car_or_any_other_loan_has_its_banks_rates_and_its_interest_checked_too(AccountKind kind)
    {
        var car = await AddLoanAsync(home, kind);
        await ImportAsync(home, car, "2026-09-07,0.00,PLEASE NOTE FROM 07 Sep 2026 YOUR DEBIT INT RATE IS 5.10%\n2026-11-01,-1732.60,INTEREST CHARGED\n2026-11-01,1732.60,REPAYMENT\n2026-12-01,-1676.71,INTEREST CHARGED\n");
        await EnterAsync(home, car, everyday, 0, (Day(2026, 1, 1), 610));

        var seen = await home.GetAsync<NotedTerms>($"/prospera/v1/accounts/{car.Id}/notedTerms");
        Assert.Equal((NotedTermsState.Offered, 510), (seen.State, seen.NotedNowBp));
        await home.PostAsync<NotedTerms>($"/prospera/v1/accounts/{car.Id}/notedTerms:use", new UseNotedTermsRequest { Version = seen.Version, Offer = seen.Offer, Lines = { seen.Lines } });

        var check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{car.Id}/interestCheck");
        Assert.Equal([InterestChargeState.Right, InterestChargeState.Right], check.Charges.Select(c => c.State));
    }

    [Fact]
    public async Task Undoing_is_offered_only_while_the_rates_are_as_accepting_left_them()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        var used = await UseAsync(await ReadAsync());

        // Something else about the loan stays as it is now.
        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms");
        terms.Loan.ChargeDay = 12;
        var changed = await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Version = terms.Version, Loan = terms.Loan });
        await home.PostRawAsync(Address + ":undo", new UndoNotedTermsRequest { Version = used.Version }).AssertRefusedAsync(StatusCode.Aborted);
        await UndoAsync(await ReadAsync());
        Assert.Equal(12, (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Loan.ChargeDay);

        // A rate changed and changed back is still a change of somebody's.
        used = await UseAsync(await ReadAsync(), 1, 2, 3);
        changed = await EnterAsync(home, loan, everyday, used.Version, [.. Banks, (Day(2026, 12, 1), 499)]);
        Assert.Null((await ReadAsync()).Undo);
        changed = await EnterAsync(home, loan, everyday, changed.Version, Banks);
        Assert.Null((await ReadAsync()).Undo);
        await home.PostRawAsync(Address + ":undo", new UndoNotedTermsRequest { Version = changed.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task A_typed_rate_that_differs_stays_unless_the_banks_is_chosen()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, (Day(2026, 6, 1), 475), (Day(2026, 9, 7), 510));
        var seen = await ReadAsync();
        Assert.Equal([NotedEffect.Added, NotedEffect.Differs, NotedEffect.Same], seen.Rates.Select(r => r.Effect));

        // It opens unticked.
        Assert.Equal([1], seen.Lines);

        var kept = await UseAsync(seen);

        Assert.Equal([Banks[0], (Day(2026, 6, 1), 475), Banks[2]], await RatesAsync());
        // It was answered, so it isn't asked again.
        Assert.Equal(NotedTermsState.Dismissed, kept.State);
        await UseAsync(kept, Assert.Single(kept.Rates, r => r.Effect == NotedEffect.Differs).Line);
        Assert.Equal(Banks, await RatesAsync());
    }

    [Fact]
    public async Task Dismissed_they_are_not_offered_again_until_the_bank_tells_of_another()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        var seen = await ReadAsync();

        Assert.Equal(NotedTermsState.Dismissed, (await DismissAsync(seen)).State);
        Assert.Equal(NotedTermsState.Dismissed, (await DismissAsync(seen)).State);
        Assert.Single(await home.ChangesAsync(loan.Id), c => c.Action == "noted_terms_dismissed");
        Assert.Equal(Typed, await RatesAsync());
        Assert.Equal(0, await OfferedAsync());

        await ImportAsync(home, loan, "2026-12-01,0.00,PLEASE NOTE FROM 04 Dec 2026 YOUR DEBIT INT RATE IS 5.35%\n");
        Assert.Equal(NotedTermsState.Offered, (await ReadAsync()).State);
        Assert.Equal(1, await OfferedAsync());
        await home.PostRawAsync(Address + ":dismiss", new DismissNotedTermsRequest { Offer = seen.Offer }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task An_older_version_or_offer_is_refused_and_so_is_a_loan_without_terms_or_what_is_no_loan()
    {
        await ImportAsync(home, loan);
        var bare = await ReadAsync();
        Assert.Equal((NotedTermsState.Offered, false), (bare.State, bare.HasTerms));
        Assert.All(bare.Rates, r => Assert.False(r.HasCurrentBp));
        Task<System.Text.Json.JsonElement> RefusedAsync(uint version, string offer, StatusCode code) => home.PostRawAsync(Address + ":use", new UseNotedTermsRequest { Version = version, Offer = offer, Lines = { 1 } }).AssertRefusedAsync(code);
        await RefusedAsync(0, bare.Offer, StatusCode.FailedPrecondition);

        await EnterAsync(home, loan, everyday, 0, Typed);
        var seen = await ReadAsync();
        await EnterAsync(home, loan, everyday, seen.Version, (Day(2026, 10, 16), 510));
        await RefusedAsync(seen.Version, seen.Offer, StatusCode.Aborted);
        await RefusedAsync((await ReadAsync()).Version, "another", StatusCode.Aborted);
        Assert.Equal([(Day(2026, 10, 16), 510)], await RatesAsync());

        await ImportAsync(home, everyday);
        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/accounts/{everyday.Id}/notedTerms").AssertRefusedAsync(StatusCode.NotFound);
        Assert.Equal(1, await OfferedAsync());
    }

    [Fact]
    public async Task Removing_the_import_takes_the_offer_and_leaves_what_was_accepted()
    {
        var import = await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        Assert.DoesNotContain("offset accounts you took", await browser.ReadPageAsync($"/prospera/import/{import.Id}/undo"), StringComparison.Ordinal);
        await home.RemoveImportAsync(import);
        var gone = await ReadAsync();
        Assert.Equal((NotedTermsState.Unspecified, 0), (gone.State, gone.Rates.Count));

        import = await ImportAsync(home, loan);
        await UseAsync(await ReadAsync());
        Assert.Contains("Rates and offset accounts you took from the bank's notes stay", await browser.ReadPageAsync($"/prospera/import/{import.Id}/undo"), StringComparison.Ordinal);
        await home.RemoveImportAsync(import);

        Assert.Equal(Banks, await RatesAsync());
        Assert.Equal(Typed, (await ReadAsync()).Undo.Rates.Select(r => (r.From, r.RateBp)));
    }

    [Fact]
    public async Task Older_rates_leave_the_forecast_the_same()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        async Task<string> ForecastAsync() => (await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 10 })).ToString();
        var before = await ForecastAsync();

        await UseAsync(await ReadAsync());

        Assert.Equal(Banks, await RatesAsync());
        Assert.Equal(before, await ForecastAsync());
    }

    [Fact]
    public async Task The_pages_offer_them_say_what_was_done_and_undo_it()
    {
        var import = await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Typed);
        Assert.Contains("The bank's notes give 3 rates for Home loan", await browser.ReadPageAsync($"/prospera/import/{import.Id}"), StringComparison.Ordinal);
        Assert.Contains("notes give 3 rates you don", await browser.GetStringAsync("/prospera/_parts/attention", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var page = Pages.Words(await browser.ReadPageAsync(Page));
        Assert.Contains("Your bank's notes give this loan 3 rates you don't have.", page, StringComparison.Ordinal);
        Assert.Contains("Your 5.1% from 15 Oct 2026 is the bank's from 7 Sep 2026, so that entry goes.", page, StringComparison.Ordinal);

        Assert.Contains("The bank also names an offset account ending 1234, and no account here ends in that.", page, StringComparison.Ordinal);

        async Task<string> SendAsync(string from, string action, params int[] lines)
        {
            using var sent = await browser.SendFormAsync(from, $"{Page}/bank-notes/{action}", [.. lines.Select(l => ("lines", $"{l}"))]);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            return await browser.ReadPageAsync(sent.Headers.Location!.ToString());
        }

        var used = await SendAsync(Page, "use", 1, 2, 3);
        Assert.Contains("3 rates added from your bank's notes. The rate is 5.1% now", used, StringComparison.Ordinal);
        Assert.Equal(Banks, await RatesAsync());
        // Later, undoing is with what the forecast goes by.
        Assert.Contains("Undo what the bank's notes gave", await browser.ReadPageAsync(Page), StringComparison.Ordinal);
        Assert.Contains("are as they were", await SendAsync($"{Page}?notes=used", "undo"), StringComparison.Ordinal);
        Assert.Equal(Typed, await RatesAsync());

        var changes = Pages.Words(await browser.ReadPageAsync($"/prospera/changes?record_id={loan.Id}"));
        Assert.Contains("took what the bank's notes give for Home loan", changes, StringComparison.Ordinal);
        Assert.Contains("put back the rates and offset accounts Home loan had before the bank's notes were used", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("PLEASE NOTE", changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dismissing_on_the_page_ends_the_offer_and_only_differing_rates_need_no_look()
    {
        await ImportAsync(home, loan);
        await EnterAsync(home, loan, everyday, 0, Banks[0], (Day(2026, 6, 1), 475), Banks[2]);
        Assert.DoesNotContain("notes give", await browser.GetStringAsync("/prospera/_parts/attention", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("Your bank's notes give 4.85% on 1 Jun 2026, where you have 4.75%.", await browser.ReadPageAsync(Page), StringComparison.Ordinal);

        using var sent = await browser.SendFormAsync(Page, $"{Page}/bank-notes/dismiss");

        Assert.Equal($"{Page}?notes=dismissed", sent.Headers.Location!.ToString());
        Assert.Contains("You won't be offered these again", await browser.ReadPageAsync($"{Page}?notes=dismissed"), StringComparison.Ordinal);
        Assert.DoesNotContain("bank-notes/dismiss", await browser.ReadPageAsync(Page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_form_for_a_loans_first_terms_starts_with_the_banks_rate_and_saves_them_all()
    {
        await ImportAsync(home, loan);
        var form = await browser.ReadPageAsync($"{Page}/terms");
        Assert.Contains("The rate is from your bank's notes", form, StringComparison.Ordinal);
        Assert.Matches("<input[^>]*name=\"rates\"[^>]*value=\"5.1\"|<input[^>]*value=\"5.1\"[^>]*name=\"rates\"", form);

        using var saved = await browser.SendFormAsync(Page, $"{Page}/terms", ("rates", "5.1"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2051-01-01"),
            ("repayment_frequency", "Monthly"), ("first_repayment", "2026-12-15"), ("paid_from_account_id", everyday.Id));

        Assert.True((int)saved.StatusCode < 400, $"{saved.StatusCode}");
        Assert.Equal(Banks, await RatesAsync());
        Assert.Equal(NotedTermsState.Unspecified, (await ReadAsync()).State);
    }

    private const string Named = "2026-08-12,0.00,ACCOUNT #99-000-7301 ADDED AS OFFSET ACCOUNT\n2026-08-12,0.00,ACCOUNT #99-000-7302 ADDED AS OFFSET ACCOUNT\n";

    /// <summary>An account that ends in these digits, with a row about itself or none.</summary>
    private async Task<Account> AddOffsetAsync(AccountKind kind, string name, string digits, string? note = null, long opening = 0)
    {
        var request = home.NewAccount(kind, opening);
        (request.Name, request.LastFour) = (name, digits);
        var added = await home.AddAsync(request);
        if (note is not null) await ImportAsync(home, added, $"2026-08-13,0.00,\"{note}\"\n");
        return added;
    }

    private async Task<OffsetPeriod[]> OffsetsAsync() => [.. (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Loan.OffsetPeriods.Periods];

    private static OffsetPeriod Since(Account account, int month, int day) => new() { AccountId = account.Id, From = Day(2026, month, day) };

    /// <summary>One is an everyday account, whose own note has another first night than the loan's row, and one a savings account without a note.</summary>
    private async Task<(Account Pay, Account Saver)> OffsetsNamedAsync()
    {
        var pay = await AddOffsetAsync(AccountKind.Transaction, "Pay account", "7301", "AS FROM 11 Aug 2026, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT", 20_000_00);
        var saver = await AddOffsetAsync(AccountKind.Savings, "Rainy day", "7302", opening: 5_000_00);
        await ImportAsync(home, loan, Notes + Named);
        await EnterAsync(home, loan, everyday, 0, Typed);
        return (pay, saver);
    }

    [Fact]
    public async Task Rates_and_offsets_are_accepted_and_undone_together()
    {
        var (pay, saver) = await OffsetsNamedAsync();
        var seen = await ReadAsync();
        Assert.Equal([1, 2, 3, 4, 5], seen.Lines);
        Assert.Equal([(4, pay.Id, Day(2026, 8, 11), NotedEffect.Added), (5, saver.Id, Day(2026, 8, 12), NotedEffect.Added), (0, "", Day(2026, 10, 1), NotedEffect.NotOffered)],
            seen.Offsets.Select(o => (o.Line, o.AccountId, o.From, o.Effect)));

        var used = await UseAsync(seen);

        Assert.Equal(Banks, await RatesAsync());
        Assert.Equal(new[] { Since(pay, 8, 11), Since(saver, 8, 12) }.OrderBy(p => p.AccountId, StringComparer.Ordinal), (await OffsetsAsync()).OrderBy(p => p.AccountId, StringComparer.Ordinal));
        // Only the savings account changes kind.
        Assert.Equal((AccountKind.Transaction, AccountKind.Offset), ((await home.AccountAsync(pay.Id)).Kind, (await home.AccountAsync(saver.Id)).Kind));
        Assert.Empty(used.Undo.Offsets);
        Assert.Single(await home.ChangesAsync(loan.Id), c => c.Action == "noted_terms_used");

        await UndoAsync(used);

        Assert.Equal(Typed, await RatesAsync());
        Assert.Empty(await OffsetsAsync());
        Assert.Equal((AccountKind.Transaction, AccountKind.Savings), ((await home.AccountAsync(pay.Id)).Kind, (await home.AccountAsync(saver.Id)).Kind));
        Assert.Equal(0, await OfferedAsync());
    }

    [Fact]
    public async Task Any_line_can_be_left_out_and_one_that_is_not_there_is_refused()
    {
        var (pay, _) = await OffsetsNamedAsync();
        var seen = await ReadAsync();
        async Task RefusedAsync(params int[] lines) =>
            await home.PostRawAsync(Address + ":use", new UseNotedTermsRequest { Version = seen.Version, Offer = seen.Offer, Lines = { lines } }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await RefusedAsync();
        await RefusedAsync(6);
        await RefusedAsync(0);

        var used = await UseAsync(seen, 4);

        Assert.Equal(Typed, await RatesAsync());
        Assert.Equal([Since(pay, 8, 11)], await OffsetsAsync());
        // What was left out is answered too.
        Assert.Equal(NotedTermsState.Dismissed, used.State);
        Assert.Equal(0, await OfferedAsync());
    }

    [Fact]
    public async Task Undoing_ends_when_either_the_rates_or_the_offsets_were_changed()
    {
        var (pay, _) = await OffsetsNamedAsync();
        await UseAsync(await ReadAsync());

        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms");
        terms.Loan.OffsetPeriods.Periods.Single(p => p.AccountId == pay.Id).From = Day(2026, 9, 1);
        var changed = await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Version = terms.Version, Loan = terms.Loan });

        Assert.Null((await ReadAsync()).Undo);
        await home.PostRawAsync(Address + ":undo", new UndoNotedTermsRequest { Version = changed.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        // What somebody entered stays, and the bank's isn't ticked.
        Assert.Equal((NotedEffect.Differs, false), ((await ReadAsync()).Offsets.Single(o => o.AccountId == pay.Id).Effect, (await ReadAsync()).Lines.Count > 0));
    }

    [Fact]
    public async Task A_closed_account_and_another_loans_offset_are_named_and_not_offered()
    {
        var (closed, moved) = (await AddOffsetAsync(AccountKind.Offset, "Old offset", "7301"), await AddOffsetAsync(AccountKind.Offset, "Moved offset", "7302"));
        var other = await AddLoanAsync(home);
        await EnterAsync(home, other, everyday, 0, Typed);
        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{other.Id}/terms");
        terms.Loan.OffsetPeriods = new() { Periods = { Since(moved, 10, 20) } };
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{other.Id}/terms", new SetAccountTermsRequest { Version = terms.Version, Loan = terms.Loan });
        await home.PostAsync<Account>($"/prospera/v1/accounts/{closed.Id}:close", new CloseAccountRequest { Version = (await home.AccountAsync(closed.Id)).Version, ClosedOn = Day(2026, 12, 4) });
        await ImportAsync(home, loan, Named);
        await EnterAsync(home, loan, everyday, 0, Typed);

        var seen = await ReadAsync();

        Assert.Equal([(closed.Id, 0, NotedOffsetReason.Closed), (moved.Id, 0, NotedOffsetReason.OtherLoan)], seen.Offsets.OrderBy(o => o.LastFour, StringComparer.Ordinal).Select(o => (o.AccountId, o.Line, o.Reason)));
        Assert.Equal((NotedTermsState.Unspecified, 0), (seen.State, await OfferedAsync()));
    }

    /// <summary>$500,000 at 6%, repaid each 1st by what was charged, with $40,000 in offset from 14 March: each charge was worked out by hand as so many nights of $82.1918 and of $75.6164.</summary>
    [Fact]
    public async Task How_many_past_charges_agree_is_worked_out_for_the_chosen_lines()
    {
        var request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Unit loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        await ChargeAsync();

        var offset = await AddOffsetAsync(AccountKind.Transaction, "Pay account", "7301", opening: 4_000_000);
        await ImportAsync(home, loan, "2026-03-14,0.00,ACCOUNT #99-000-7301 ADDED AS OFFSET ACCOUNT\n");
        await EnterAsync(home, loan, everyday, 0, (Day(2026, 1, 1), 600));

        var seen = await ReadAsync();
        var without = await home.GetAsync<NotedTerms>($"{Address}?offer={seen.Offer}");

        Assert.Equal((11, 11), (seen.Result.Interest.Charges, seen.Result.Interest.Agreeing));
        Assert.Empty(without.Lines);
        // January and February were before it.
        Assert.Equal((11, 2), (without.Result.Interest.Charges, without.Result.Interest.Agreeing));
        // The loan's own interest check says the same of it, before and after.
        Assert.Equal((11, 2), await CheckedAsync());
        Assert.Contains("and all 11 past charges agree.", Pages.Words(await browser.ReadPageAsync(Page)), StringComparison.Ordinal);
        // Without scripts: the ticks go by post, and the page says what they come to.
        using var looked = await browser.SendAsync(Relook(await browser.ReadPageAsync(Page)), TestContext.Current.CancellationToken);
        Assert.Contains("Nothing is ticked, so nothing would change.", await browser.ReadPageAsync(looked.Headers.Location!.ToString()), StringComparison.Ordinal);
        Assert.Empty(await OffsetsAsync());

        var used = await UseAsync(seen);

        Assert.Equal([Since(offset, 3, 14)], await OffsetsAsync());
        Assert.Equal((11, 11), (used.Result.Interest.Charges, used.Result.Interest.Agreeing));
        Assert.Equal((11, 11), await CheckedAsync());
        Assert.Contains("all 11 past charges agree.", Pages.Words(await browser.ReadPageAsync($"{Page}?notes=used")), StringComparison.Ordinal);
        await home.Client.CallRawAsync(HttpMethod.Get, $"{Address}?offer={seen.Offer}").AssertRefusedAsync(StatusCode.Aborted);

        async Task<(int, int)> CheckedAsync()
        {
            var charges = (await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck")).Charges;
            return (charges.Count, charges.Count(c => c.State is InterestChargeState.Right or InterestChargeState.Timing));
        }

        // Its second button sends the same form to another address.
        HttpRequestMessage Relook(string html)
        {
            var sent = Pages.FormRequest(html, $"{Page}/bank-notes/use");
            sent.RequestUri = new($"{Page}/bank-notes/look", UriKind.Relative);
            return sent;
        }
    }

    /// <summary>The same loan, whose offsets somebody linked in the ordinary form without saying since when.</summary>
    [Fact]
    public async Task Offsets_linked_without_a_date_are_given_the_banks_and_undone_have_none_again()
    {
        var request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Unit loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        await ChargeAsync();
        var (pay, saver) = (await AddOffsetAsync(AccountKind.Transaction, "Pay account", "7301", opening: 3_000_000), await AddOffsetAsync(AccountKind.Offset, "Rainy day", "7302", opening: 1_000_000));
        await EnterAsync(home, loan, everyday, 0, (Day(2026, 12, 1), 600));
        using var linked = await browser.SendFormAsync($"{Page}/terms", $"{Page}/terms", ("rates", "6"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2051-01-01"),
            ("repayment_frequency", "Monthly"), ("first_repayment", "2026-12-15"), ("paid_from_account_id", everyday.Id), ("offset_account_ids", pay.Id), ("offset_account_ids", saver.Id));
        Assert.True((int)linked.StatusCode < 400, $"{linked.StatusCode}");
        var undated = await OffsetsAsync();
        Assert.Equal([(pay.Id, true), (saver.Id, true)], undated.Select(o => (o.AccountId, o.From is null && o.To is null)).OrderBy(o => o.AccountId != pay.Id));
        await ImportAsync(home, loan, "2026-01-01,0.00,PLEASE NOTE FROM 01 Jan 2026 YOUR DEBIT INT RATE IS 6.00%\n2026-03-14,0.00,ACCOUNT #99-000-7301 ADDED AS OFFSET ACCOUNT\n2026-03-14,0.00,ACCOUNT #99-000-7302 ADDED AS OFFSET ACCOUNT\n");

        var seen = await ReadAsync();
        Assert.Equal([1, 2, 3], seen.Lines);
        Assert.All(seen.Offsets, o => Assert.Equal((NotedEffect.Differs, true), (o.Effect, o.FirstDate)));
        // The nights until 14 March were too many.
        Assert.Equal((11, 8), Agreeing(await home.GetAsync<NotedTerms>($"{Address}?offer={seen.Offer}")));
        var page = Pages.Words(await browser.ReadPageAsync(Page));
        Assert.Contains("Your bank's notes give this loan 1 rate you don't have, and the first dates of 2 offset accounts: Pay account and Rainy day.", page, StringComparison.Ordinal);
        Assert.Contains("You gave no first date", page, StringComparison.Ordinal);

        // The button, with what the page has ticked.
        using var sent = await browser.SendFormAsync(Page, $"{Page}/bank-notes/use", [.. seen.Lines.Select(l => ("lines", $"{l}"))]);
        Assert.True((int)sent.StatusCode < 400, $"{sent.StatusCode}");

        Assert.Equal([(pay.Id, Day(2026, 3, 14)), (saver.Id, Day(2026, 3, 14))], (await OffsetsAsync()).Select(o => (o.AccountId, o.From)).OrderBy(o => o.AccountId != pay.Id));
        var used = await ReadAsync();
        Assert.Equal((NotedTermsState.Unspecified, (11, 11)), (used.State, Agreeing(used)));

        await UndoAsync(used);

        Assert.Equal(undated, await OffsetsAsync());
        Assert.Equal([(Day(2026, 12, 1), 600)], await RatesAsync());

        static (int, int) Agreeing(NotedTerms noted) => (noted.Result.Interest.Charges, noted.Result.Interest.Agreeing);
    }

    private async Task ChargeAsync()
    {
        long[] charged = [254_795, 230_137, 242_959, 226_849, 234_411, 226_849, 234_411, 234_411, 226_849, 234_411, 226_849];
        foreach (var (i, cents) in charged.Index())
        {
            await home.SpendAsync(loan, Day(2026, i + 2, 1), -cents, "Interest charged");
            await home.SpendAsync(loan, Day(2026, i + 2, 1), cents, "Repayment");
        }
    }

    /// <summary>After a refinance the old loan is closed, and nobody can change its terms. It gives the account up, and has it again when that is undone.</summary>
    [Fact]
    public async Task An_offset_that_a_closed_loan_still_has_is_taken_over_and_given_back()
    {
        var saver = await AddOffsetAsync(AccountKind.Offset, "Rainy day", "7302", opening: 4_000_000);
        var request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Old loan", BalanceSource.Transactions);
        var old = await home.AddAsync(request);
        // $82.1918 a night until 14 March, then $75.6164, and the last 19 nights on the day it closed.
        foreach (var (day, cents) in new[] { (Day(2026, 2, 1), 254_795), (Day(2026, 3, 1), 230_137), (Day(2026, 4, 1), 242_959), (Day(2026, 5, 1), 226_849), (Day(2026, 6, 1), 234_411), (Day(2026, 7, 1), 226_849), (Day(2026, 8, 1), 234_411), (Day(2026, 8, 20), 143_671) })
        {
            await home.SpendAsync(old, day, -cents, "Interest charged");
            await home.SpendAsync(old, day, cents, "Repayment");
        }

        await home.SpendAsync(old, Day(2026, 8, 20), 50_000_000, "Paid out");
        await home.SpendAsync(saver, Day(2026, 12, 2), 1_00, "Interest paid");
        await EnterAsync(home, old, everyday, 0, (Day(2026, 1, 1), 600));
        var terms = await home.GetAsync<AccountTerms>(OldTerms());
        terms.Loan.OffsetPeriods = new() { Periods = { Since(saver, 3, 14) } };
        await home.PutAsync<AccountTerms>(OldTerms(), new SetAccountTermsRequest { Version = terms.Version, Loan = terms.Loan });
        await ImportAsync(home, loan, "2026-08-12,0.00,ACCOUNT #99-000-7302 ADDED AS OFFSET ACCOUNT\n");
        await EnterAsync(home, loan, everyday, 0, Typed);
        // While it is open, it keeps it.
        Assert.Equal(NotedOffsetReason.OtherLoan, Assert.Single((await ReadAsync()).Offsets).Reason);

        await home.PostAsync<Account>($"/prospera/v1/accounts/{old.Id}:close", new CloseAccountRequest { Version = (await home.AccountAsync(old.Id)).Version, ClosedOn = Day(2026, 8, 20) });
        var seen = await ReadAsync();
        Assert.Equal((NotedEffect.Added, 1), (Assert.Single(seen.Offsets).Effect, await OfferedAsync()));
        // It has the nights before it closed, though the bank named the account on the new loan sooner.
        Assert.Equal((old.Id, Day(2026, 8, 20)), (Assert.Single(seen.Offsets[0].GivenUpBy), seen.Offsets[0].From));
        Assert.Contains("Old loan, which is closed, gives up Rainy day from 20 Aug 2026.", Pages.Words(await browser.ReadPageAsync(Page)), StringComparison.Ordinal);
        var before = await OldChargesAsync();
        Assert.Equal((8, 8), (before.Count, before.Count(c => c.State is InterestChargeState.Right or InterestChargeState.Timing)));

        var used = await UseAsync(seen);

        Assert.Equal([Since(saver, 8, 20)], await OffsetsAsync());
        Assert.Equal(before, await OldChargesAsync());
        Assert.Equal(NotedTermsState.Unspecified, (await ReadAsync()).State);
        var kept = Since(saver, 3, 14);
        kept.To = Day(2026, 8, 19);
        Assert.Equal([kept], await OldOffsetsAsync());

        await UndoAsync(used);

        Assert.Empty(await OffsetsAsync());
        Assert.Equal([Since(saver, 3, 14)], await OldOffsetsAsync());
        Assert.Equal(before, await OldChargesAsync());
        Assert.Contains("gave the offset account Rainy day back to Old loan, which is closed, from Home loan", Pages.Words(await browser.ReadPageAsync($"/prospera/changes?record_id={old.Id}")), StringComparison.Ordinal);
        // Reopened, it has all that it had, so nothing is said to be missing.
        await home.PostAsync<Account>($"/prospera/v1/accounts/{old.Id}:reopen", new ReopenAccountRequest { Version = (await home.AccountAsync(old.Id)).Version });
        Assert.DoesNotContain("without its offset account", await browser.ReadPageAsync($"/prospera/changes?record_id={old.Id}"), StringComparison.Ordinal);

        string OldTerms() => $"/prospera/v1/accounts/{old.Id}/terms";
        async Task<List<InterestCharge>> OldChargesAsync() => [.. (await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{old.Id}/interestCheck")).Charges];
        async Task<OffsetPeriod[]> OldOffsetsAsync() => [.. (await home.GetAsync<AccountTerms>(OldTerms())).Loan.OffsetPeriods.Periods];
    }

    [Fact]
    public async Task Of_two_rates_from_one_day_neither_is_ticked_and_only_one_can_be_taken()
    {
        await ImportAsync(home, loan, "2026-05-20,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS 4.85%\n2026-05-20,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS 4.75%\n");
        await EnterAsync(home, loan, everyday, 0, (Day(2026, 1, 1), 535));
        var seen = await ReadAsync();
        Assert.Equal([(1, 475, true), (2, 485, true)], seen.Rates.Select(r => (r.Line, r.NotedBp, r.Undecided)));
        Assert.Equal((0, 0), (seen.Lines.Count, seen.NotedNowBp));
        var page = Pages.Words(await browser.ReadPageAsync(Page));
        Assert.Contains("There are notes of 4.75% and 4.85% for 1 Jun 2026, and nothing says which came last. Tick the one that holds.", page, StringComparison.Ordinal);
        await home.PostRawAsync(Address + ":use", new UseNotedTermsRequest { Version = seen.Version, Offer = seen.Offer, Lines = { 1, 2 } }).AssertRefusedAsync(StatusCode.InvalidArgument);

        await UseAsync(seen, 2);

        Assert.Equal([(Day(2026, 1, 1), 535), (Day(2026, 6, 1), 485)], await RatesAsync());
        Assert.Equal(NotedTermsState.Unspecified, (await ReadAsync()).State);
    }

    [Theory]
    [InlineData("4.75%")]
    [InlineData("4.85%")]
    public async Task A_later_note_that_says_which_of_two_rates_it_was_is_offered_again(string later)
    {
        await ImportAsync(home, loan, "2026-05-20,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS 4.85%\n2026-05-20,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS 4.75%\n");
        await EnterAsync(home, loan, everyday, 0, (Day(2026, 1, 1), 535));
        var seen = await ReadAsync();
        await DismissAsync(seen);
        seen = await ReadAsync();
        Assert.Equal(NotedTermsState.Dismissed, seen.State);
        // What is asked of a dismissed offer is answered where it is shown.
        var form = Pages.FormRequest(await browser.ReadPageAsync(Page), $"{Page}/bank-notes/use");
        form.RequestUri = new($"{Page}/bank-notes/look", UriKind.Relative);
        using var looked = await browser.SendAsync(form, TestContext.Current.CancellationToken);
        Assert.EndsWith("#forecast", looked.Headers.Location!.ToString(), StringComparison.Ordinal);

        await ImportAsync(home, loan, $"2026-05-25,0.00,PLEASE NOTE FROM 01 Jun 2026 YOUR DEBIT INT RATE IS {later}\n");

        Assert.Equal(NotedTermsState.Offered, (await ReadAsync()).State);
    }

    /// <summary>Savings aren't in a budget, and neither is the offset account that they become.</summary>
    [Fact]
    public async Task A_savings_account_that_becomes_an_offset_changes_no_budget_and_nothing_that_is_safe_to_spend()
    {
        await AddOffsetAsync(AccountKind.Savings, "Rainy day", "7302", opening: 5_000_00);
        foreach (var month in new[] { 9, 10, 11 }) await home.SpendAsync(everyday, Day(2026, month, 5), 6_130_00, "Some employer");
        await ImportAsync(home, loan, Named);
        await EnterAsync(home, loan, everyday, 0, Typed);
        var before = await BudgetsAsync();
        Assert.Contains("Rainy day becomes an offset account.", Pages.Words(await browser.ReadPageAsync(Page)), StringComparison.Ordinal);

        var used = await UseAsync(await ReadAsync());
        Assert.Equal(before, await BudgetsAsync());

        await UndoAsync(used);
        Assert.Equal(before, await BudgetsAsync());

        async Task<string> BudgetsAsync()
        {
            var budgets = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets;
            var safe = new List<SafeToSpend>();
            foreach (var budget in budgets) safe.Add(await home.GetAsync<SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend"));
            return $"{budgets} {string.Join(' ', safe)}";
        }
    }

    [Fact]
    public async Task Offsets_that_count_today_lower_the_interest_in_the_forecast()
    {
        await OffsetsNamedAsync();
        async Task<long> OwedAsync()
        {
            var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 5 });
            return run.Points[^1].BalancesCents[run.Accounts.Index().Single(a => a.Item.Id == loan.Id).Index];
        }

        // What is repaid is fixed, so less interest leaves less owed.
        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms");
        terms.Loan.SetRepaymentCents = 3_500_00;
        await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Version = terms.Version, Loan = terms.Loan });
        var before = await OwedAsync();
        await UseAsync(await ReadAsync());

        Assert.True(await OwedAsync() > before, "Less interest leaves less owed.");
    }

    [Fact]
    public async Task The_form_for_first_terms_starts_with_the_offsets_too()
    {
        var pay = await AddOffsetAsync(AccountKind.Transaction, "Pay account", "7301", "AS FROM 11 Aug 2026, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT", 20_000_00);
        await ImportAsync(home, loan, Notes + Named);

        var form = await browser.ReadPageAsync($"{Page}/terms");

        Assert.Contains("The rate and offset accounts are from your bank's notes", form, StringComparison.Ordinal);
        Assert.Contains("value=\"2026-08-11\"", form, StringComparison.Ordinal);
        using var saved = await browser.SendFormAsync(Page, $"{Page}/terms", ("rates", "5.1"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2051-01-01"),
            ("repayment_frequency", "Monthly"), ("first_repayment", "2026-12-15"), ("paid_from_account_id", everyday.Id), ("offset_account_ids", pay.Id), ($"offset_from_{pay.Id}", "2026-08-11"));
        Assert.True((int)saved.StatusCode < 400, $"{saved.StatusCode}");
        Assert.Equal([Since(pay, 8, 11)], await OffsetsAsync());
        Assert.Equal(Banks, await RatesAsync());
    }
}
