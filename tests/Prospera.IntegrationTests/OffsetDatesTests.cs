using System.Net;
using System.Text.Json;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>When an account is a loan's offset, through the API and on the pages, on 5 December 2026.</summary>
public sealed class OffsetDatesTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new(2026, 12, 5));
    private Household home = null!;
    private HttpClient browser = null!;
    private Account everyday = null!, offset = null!, loan = null!, other = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        everyday = await home.AddAsync(opening: 10_000_000);
        offset = await AddAsync(AccountKind.Offset, "Rainy day", 4_000_000);
        loan = await AddAsync(AccountKind.Mortgage, "Home loan", -50_000_000);
        other = await AddAsync(AccountKind.Mortgage, "Unit loan", -30_000_000);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private async Task<Account> AddAsync(AccountKind kind, string name, long opening)
    {
        var request = home.NewAccount(kind, opening);
        (request.Name, request.Source) = (name, BalanceSource.Transactions);
        return await home.AddAsync(request);
    }

    private static OffsetPeriod Time(Account account, Google.Type.Date? from = null, Google.Type.Date? to = null) => new() { AccountId = account.Id, From = from, To = to };

    private LoanTerms Loan(OffsetPeriod[]? periods, params Account[] named) => new()
    {
        Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2053, 1, 1),
        RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2026, 2, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1,
        OffsetAccountIds = { named.Select(a => a.Id) }, OffsetPeriods = periods is null ? null : new() { Periods = { periods } },
    };

    private static string Url(Account account) => $"/prospera/v1/accounts/{account.Id}/terms";

    private async Task<HttpResponseMessage> SendAsync(Account to, LoanTerms terms) =>
        await home.PutRawAsync(Url(to), new SetAccountTermsRequest { Version = (await home.GetAsync<AccountTerms>(Url(to))).Version, Loan = terms });

    private async Task<LoanTerms> SetAsync(Account to, LoanTerms terms) =>
        (await home.PutAsync<AccountTerms>(Url(to), new SetAccountTermsRequest { Version = (await home.GetAsync<AccountTerms>(Url(to))).Version, Loan = terms })).Loan;

    private async Task<string[]> RefusedAsync(Account to, LoanTerms terms) => WrongFields(await SendAsync(to, terms).AssertRefusedAsync(StatusCode.InvalidArgument));

    private static string[] WrongFields(JsonElement refusal) =>
        [.. refusal.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()!)];

    private const string First = "offset_periods.periods[0].", Next = "offset_periods.periods[1].";

    [Fact]
    public async Task Times_are_kept_and_today_is_what_the_old_field_says()
    {
        var saved = await SetAsync(loan, Loan([Time(offset, Day(2026, 10, 1)), Time(offset, null, Day(2026, 3, 13))]));

        Assert.Equal([Time(offset, null, Day(2026, 3, 13)), Time(offset, Day(2026, 10, 1))], saved.OffsetPeriods.Periods);
        Assert.Equal([offset.Id], saved.OffsetAccountIds);
        Assert.Empty((await SetAsync(loan, Loan([Time(offset, Day(2026, 12, 6))]))).OffsetAccountIds);
        Assert.Equal([offset.Id], (await SetAsync(loan, Loan([Time(offset, Day(2026, 12, 5), Day(2026, 12, 5))]))).OffsetAccountIds);
        Assert.Empty((await SetAsync(loan, Loan([]))).OffsetPeriods.Periods);
        Assert.Equal(["Rainy day from 5 Dec 2026 to 5 Dec 2026", "Rainy day since 6 Dec 2026", "Rainy day until 13 Mar 2026, Rainy day since 1 Oct 2026"],
            (await home.ChangesAsync(loan.Id)).SelectMany(c => c.Fields).Where(f => f.Field == "offset_accounts" && f.HasOldValue).Select(f => f.OldValue));
    }

    [Fact]
    public async Task Two_times_never_share_a_night()
    {
        Assert.Equal([First + "to"], await RefusedAsync(loan, Loan([Time(offset, Day(2026, 3, 2), Day(2026, 3, 1))])));
        Assert.Equal([Next + "from"], await RefusedAsync(loan, Loan([Time(offset, null, Day(2026, 3, 1)), Time(offset, Day(2026, 3, 1))])));

        await SetAsync(loan, Loan([Time(offset, null, Day(2026, 3, 1))]));
        Assert.Equal([First + "from"], await RefusedAsync(other, Loan([Time(offset, Day(2026, 3, 1))])));
        // The next night it can be the other loan's, and so it is when no day is given.
        Assert.Equal([Time(offset, Day(2026, 3, 2))], (await SetAsync(other, Loan([Time(offset)]))).OffsetPeriods.Periods);
        Assert.Equal([First + "from"], await RefusedAsync(loan, Loan([Time(offset, null, Day(2026, 3, 2))])));
        // The first loan forgets it, and has nothing after it.
        Assert.Equal([First + "from"], await RefusedAsync(loan, Loan([Time(offset)])));
    }

    [Fact]
    public async Task The_old_field_alone_works_as_before_and_leaves_the_days()
    {
        // As a link from before there were days.
        Assert.Equal([Time(offset)], (await SetAsync(loan, Loan(null, offset))).OffsetPeriods.Periods);
        var dated = new[] { Time(offset, null, Day(2026, 3, 13)), Time(offset, Day(2026, 10, 1)) };
        await SetAsync(loan, Loan(dated));

        Assert.Equal(dated, (await SetAsync(loan, Loan(null, offset))).OffsetPeriods.Periods);
        Assert.Equal(dated[..1], (await SetAsync(loan, Loan(null))).OffsetPeriods.Periods);
        Assert.Equal([dated[0], Time(offset, Day(2026, 3, 14))], (await SetAsync(loan, Loan(null, offset))).OffsetPeriods.Periods);
    }

    [Fact]
    public async Task An_account_that_was_an_offset_stays_what_it_is_and_one_that_cannot_hold_cash_is_refused()
    {
        Assert.Equal([First + "account_id"], await RefusedAsync(loan, Loan([Time(other, null, Day(2026, 3, 1))])));
        Assert.Single((await SetAsync(loan, Loan([Time(everyday, null, Day(2026, 12, 4))]))).OffsetPeriods.Periods);
        Assert.Equal(AccountKind.Transaction, (await home.AccountAsync(everyday.Id)).Kind);
        // Tonight still counts, so a savings account is one now. An everyday account stays what it is.
        var saver = await AddAsync(AccountKind.Savings, "Trip", 1_000_00);
        await SetAsync(loan, Loan([Time(everyday, null, Day(2026, 12, 5)), Time(saver, null, Day(2026, 12, 5))]));
        Assert.Equal((AccountKind.Transaction, AccountKind.Offset), ((await home.AccountAsync(everyday.Id)).Kind, (await home.AccountAsync(saver.Id)).Kind));
    }

    [Fact]
    public async Task Two_people_at_once_cannot_share_a_night()
    {
        for (var i = 0; i < 8; i++)
        {
            var (account, one, two) = (await AddAsync(AccountKind.Offset, $"Offset {i}", 0), await AddAsync(AccountKind.Mortgage, $"One {i}", 0), await AddAsync(AccountKind.Mortgage, $"Two {i}", 0));
            var saves = await Task.WhenAll(SendAsync(one, Loan([Time(account, null, Day(2026, 3, 14))])), SendAsync(two, Loan([Time(account, Day(2026, 3, 14))])));

            Assert.Single(saves, s => s.IsSuccessStatusCode);
            Assert.Equal([First + "from"], WrongFields(await Task.FromResult(saves.Single(s => !s.IsSuccessStatusCode)).AssertRefusedAsync(StatusCode.InvalidArgument)));
        }
    }

    [Fact]
    public async Task The_database_refuses_a_shared_night_whatever_the_code_does()
    {
        await SetAsync(loan, Loan([Time(offset, null, Day(2026, 3, 14))]));
        await SetAsync(other, Loan([]));
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        db.AccountOffsets.Add(new() { Id = Guid.CreateVersion7(), LoanId = Guid.Parse(other.Id), OffsetId = Guid.Parse(offset.Id), From = new(2026, 3, 14) });

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("ex_account_offsets_days", $"{refused}");
    }

    [Fact]
    public async Task Links_from_before_there_were_days_are_kept_without_any()
    {
        var ct = TestContext.Current.CancellationToken;
        // As on the server: a user who owns the database, and is nobody special.
        var own = new Npgsql.NpgsqlConnectionStringBuilder(fixture.NewDatabase());
        var name = own.Database!;
        var admins = new Npgsql.NpgsqlConnectionStringBuilder(own.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString;
        await using (var admin = new Npgsql.NpgsqlConnection(admins))
        {
            await admin.OpenAsync(ct);
            foreach (var sql in new[] { $"CREATE ROLE {name} LOGIN PASSWORD 'invented'", $"ALTER DATABASE {name} OWNER TO {name}" })
            {
                await using var command = admin.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync(ct);
            }
        }

        (own.Username, own.Password) = (name, "invented");
        await using var db = await ProsperaFixture.TablesAsync(own.ConnectionString);
        using var here = ProsperaFixture.InTheHomeOf(db);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261225220052_AddEnvelopeGoals", ct);
        var (debt, one, two) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var (id, kind) in new[] { (debt, "Mortgage"), (one, "Offset"), (two, "Offset") })
            await db.Database.ExecuteSqlAsync($"INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents) VALUES ({id}, 'Account', '', {kind}, '', 'Transactions', DATE '2026-01-01', 0)", ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO account_terms (account_id, kind, paid_from_account_id, repayment_type, term_ends, repayment_frequency, first_repayment, set_repayment_cents, charge_day)
            VALUES ({debt}, 'Loan', {one}, 'InterestOnly', DATE '2050-01-01', 'Monthly', DATE '2026-02-01', 0, 1)
            """, ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO account_offsets (loan_id, offset_id) VALUES ({debt}, {one}), ({debt}, {two})", ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var kept = await db.AccountOffsets.ToListAsync(ct);
        Assert.Equal(new[] { one, two }.Order(), kept.Select(o => o.OffsetId).Order());
        Assert.All(kept, o => Assert.Equal((debt, null, null), (o.LoanId, o.From, o.To)));
        Assert.Equal(2, kept.Select(o => o.Id).Distinct().Count());

        // By the administrator: its owner may not send away Postgres' own vacuum, if that's in it just then.
        await db.Database.CloseConnectionAsync();
        await using var last = new Npgsql.NpgsqlConnection(admins);
        await last.OpenAsync(ct);
        await using var drop = last.CreateCommand();
        drop.CommandText = $"DROP DATABASE {name} WITH (FORCE)";
        await drop.ExecuteNonQueryAsync(ct);
    }

    [Fact]
    public async Task Becoming_something_else_ends_it_and_becoming_an_offset_asks_since_when()
    {
        var saved = await SetAsync(loan, Loan([Time(offset, Day(2026, 3, 14))]));
        var edit = Edit(await home.GetAsync<Account>($"/prospera/v1/accounts/{offset.Id}"));
        edit.Kind = AccountKind.Savings;
        var before = (await home.GetAsync<AccountTerms>(Url(loan))).Version;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{offset.Id}", edit);

        var now = await home.GetAsync<AccountTerms>(Url(loan));
        Assert.Equal([Time(offset, Day(2026, 3, 14), Day(2026, 12, 4))], now.Loan.OffsetPeriods.Periods);
        Assert.NotEqual(before, now.Version);
        Assert.Contains((await home.ChangesAsync(loan.Id))[0].Fields, f => f.Field == "offset_accounts" && f.NewValue == "Rainy day from 14 Mar 2026 to 4 Dec 2026");

        // A savings account's rate is there again if it goes back, and its time as an offset stays.
        var rate = new SavingsTerms { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 450 } } };
        await home.PutAsync<AccountTerms>(Url(offset), new SetAccountTermsRequest { Version = (await home.GetAsync<AccountTerms>(Url(offset))).Version, Savings = rate });
        var page = $"/prospera/accounts/{offset.Id}";
        async Task<string?> BecomeAsync(AccountKind kind)
        {
            var account = await home.GetAsync<Account>($"/prospera/v1/accounts/{offset.Id}");
            using var sent = await browser.SendFormAsync(page, $"{page}/edit", ("name", account.Name), ("kind", $"{kind}"), ("opening_date", "2026-01-01"), ("opening_balance_cents", "40,000"), ("owners", account.Owners[0].PersonId));
            return sent.Headers.Location?.OriginalString;
        }

        Assert.Equal($"{page}/offset/add?became=offset", await BecomeAsync(AccountKind.Offset));
        var html = await browser.ReadPageAsync($"{page}/offset/add?became=offset");
        Assert.Contains("This is an offset account now.", html);
        Assert.Contains("Was offset for", await browser.ReadPageAsync(page));
        Assert.Equal(page, await BecomeAsync(AccountKind.Savings));
        Assert.Equal(450, (await home.GetAsync<AccountTerms>(Url(offset))).Savings.Rates.Single().RateBp);
        Assert.Single((await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);
        Assert.NotEmpty(saved.OffsetPeriods.Periods);
    }

    [Fact]
    public async Task The_forecast_counts_an_offset_that_is_over_or_to_come_only_in_its_time()
    {
        async Task<long> InterestAsync(params OffsetPeriod[] periods)
        {
            await SetAsync(loan, Loan(periods));
            var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
            var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(loan.Id);
            return run.Points[^1].BalancesCents[at];
        }

        var (always, never) = (await InterestAsync(Time(offset)), await InterestAsync());
        Assert.True(always > never);
        Assert.Equal(never, await InterestAsync(Time(offset, null, Day(2026, 11, 30))));
        var part = await InterestAsync(Time(offset, Day(2027, 6, 1)));
        Assert.InRange(part, never + 1, always - 1);
        Assert.InRange(await InterestAsync(Time(offset, null, Day(2027, 5, 31))), never + 1, always - 1);
    }

    /// <summary>
    /// $500,000 at 6%, repaid each 1st by what was charged. A night is $82.1918, or $75.6164 with $40,000 in offset, which it was from
    /// 14 March: worked out by hand as so many nights of each.
    /// </summary>
    private async Task ChargeAsync()
    {
        long[] charged = [254_795, 230_137, 242_959, 226_849, 234_411, 226_849, 234_411, 234_411, 226_849, 234_411, 226_849];
        foreach (var (i, cents) in charged.Index())
        {
            await home.SpendAsync(loan, Day(2026, i + 2, 1), -cents, "Interest charged");
            await home.SpendAsync(loan, Day(2026, i + 2, 1), cents, "Repayment");
        }
    }

    [Fact]
    public async Task The_check_suggests_the_day_and_setting_it_makes_every_charge_right()
    {
        await ChargeAsync();
        await SetAsync(loan, Loan(null, offset));

        var check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");
        var waiting = check.Charges.Where(c => c.UnknownReason == InterestUnknownReason.OffsetStart).ToList();
        Assert.Equal([1, 2, 3], waiting.Select(c => c.ChargedOn.Month - 1));
        Assert.All(waiting, c => Assert.Equal((InterestCauseKind.OffsetStart, Day(2026, 3, 14), offset.Id), (c.Cause.Kind, c.Cause.From, c.Cause.AccountIds.Single())));
        Assert.False(check.HasTotal && check.OverchargedCents != 0);

        var html = await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest");
        Assert.Contains("3 charges fit if Rainy day became an offset on 14 March 2026.", html);
        var asked = $"/prospera/accounts/{offset.Id}?offset_loan={loan.Id}&offset_from=2026-03-14";
        Assert.Contains($"/prospera/accounts/{offset.Id}/offset/{loan.Id}/change?offset_loan={loan.Id}&offset_from=2026-03-14", html);

        // Opening the form saves nothing.
        var version = (await home.GetAsync<AccountTerms>(Url(loan))).Version;
        using var older = await browser.GetAsync(asked, TestContext.Current.CancellationToken);
        var form = $"/prospera/accounts/{offset.Id}/offset/{loan.Id}/change?offset_loan={loan.Id}&offset_from=2026-03-14";
        Assert.Equal(form, new Uri(new Uri("http://localhost"), older.Headers.Location!).PathAndQuery);
        Assert.Contains("value=\"2026-03-14\"", await browser.ReadPageAsync(form));
        Assert.Equal(version, (await home.GetAsync<AccountTerms>(Url(loan))).Version);
        using var saved = await browser.SendFormAsync(form, $"/prospera/accounts/{offset.Id}/offset/{loan.Id}/0/change", ("first_day", "2026-03-14"));
        Assert.Equal($"/prospera/accounts/{loan.Id}/interest", saved.Headers.Location!.OriginalString);

        check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");
        Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0), (c.State, c.DifferenceCents)));
        Assert.Equal([Time(offset, Day(2026, 3, 14))], check.OffsetPeriods);
        Assert.Contains("Only the nights it was an offset count: Rainy day since 14 March 2026.", await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/interest"));
    }

    [Fact]
    public async Task One_that_has_moved_or_changed_kind_still_counts_for_its_time()
    {
        await ChargeAsync();
        await SetAsync(loan, Loan([Time(offset, Day(2026, 3, 14), Day(2026, 11, 30))]));
        await SetAsync(other, Loan([Time(offset, Day(2026, 12, 1))]));
        var edit = Edit(await home.GetAsync<Account>($"/prospera/v1/accounts/{offset.Id}"));
        edit.Kind = AccountKind.Transaction;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{offset.Id}", edit);

        var check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");

        Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0), (c.State, c.DifferenceCents)));
    }

    [Fact]
    public async Task Days_are_entered_on_the_loans_form_and_on_the_accounts_page()
    {
        await SetAsync(loan, Loan([Time(offset, null, Day(2026, 1, 31)), Time(offset, Day(2026, 3, 1))]));
        var (page, action) = ($"/prospera/accounts/{loan.Id}", $"/prospera/accounts/{loan.Id}/terms");
        (string, string)[] Fields(params (string, string)[] more) => [("rates", "6"), ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2053-01-01"), ("repayment_frequency", "Monthly"), ("first_repayment", "2026-02-01"),
            ("paid_from_account_id", everyday.Id), .. more];

        using (var refused = await browser.SendFormAsync(page, action, Fields(("offset_account_ids", offset.Id), ($"offset_from_{offset.Id}", "2026-01-31"))))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Matches($"id=\"accounts-{loan.Id}-terms-offset_from_{offset.Id}-err\"", await refused.ReadHtmlAsync());
        }

        using (await browser.SendFormAsync(page, action, Fields(("offset_account_ids", offset.Id), ($"offset_from_{offset.Id}", "2026-03-14"), ($"offset_to_{offset.Id}", "2026-11-30")))) { }
        Assert.Equal([Time(offset, null, Day(2026, 1, 31)), Time(offset, Day(2026, 3, 14), Day(2026, 11, 30))], (await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);

        // From the account's own page: another time, for the other loan, and one removed.
        await SetAsync(other, Loan([]));
        var (own, add) = ($"/prospera/accounts/{offset.Id}", $"/prospera/accounts/{offset.Id}/offset/add");
        var version = (await home.GetAsync<AccountTerms>(Url(other))).Version;
        using (var none = await browser.SendFormAsync(own, add, ("loan", ""), ("first_day", "2026-12-01"))) Assert.Contains("Choose a loan.", await none.ReadHtmlAsync());
        using (var overlaps = await browser.SendFormAsync(own, add, ("loan", $"{other.Id}:{version}"), ("first_day", "2026-11-30"))) Assert.Contains("It was another loan's offset on some of these days. Change that first.", await overlaps.ReadHtmlAsync());
        using (await browser.SendFormAsync(own, add, ("loan", $"{other.Id}:{version}"), ("first_day", "2026-12-01"))) { }
        Assert.Equal([Time(offset, Day(2026, 12, 1))], (await home.GetAsync<AccountTerms>(Url(other))).Loan.OffsetPeriods.Periods);
        using (await browser.SendFormAsync(own, $"{own}/offset/{loan.Id}/0/remove")) { }
        Assert.Equal([Time(offset, Day(2026, 3, 14), Day(2026, 11, 30))], (await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);
    }

    [Fact]
    public async Task A_loan_can_be_added_with_the_day_of_its_offset()
    {
        var page = "/prospera/loans/new";
        var owner = (await home.GetAsync<Account>($"/prospera/v1/accounts/{loan.Id}")).Owners[0].PersonId;
        using var sent = await browser.SendFormAsync(page, "/prospera/loans/add", ("purpose", "home"), ("name", "New loan"), ("owners", owner), ("owed_cents", "400,000"), ("owed_on", "2026-01-01"), ("rates", "6"), ("rate_type", "variable"),
            ("repayment_type", "PrincipalAndInterest"), ("term_ends", "2053-01-01"), ("repayment_frequency", "Monthly"), ("first_repayment", "2027-01-01"), ("paid_from_account_id", everyday.Id),
            ("offset_account_ids", offset.Id), ($"offset_from_{offset.Id}", "2026-03-14"));

        Assert.True(sent.Headers.Location is not null, await sent.ReadHtmlAsync());
        var id = sent.Headers.Location.OriginalString.Split('/', '?')[3];
        Assert.Equal([Time(offset, Day(2026, 3, 14))], (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{id}/terms")).Loan.OffsetPeriods.Periods);
    }

    /// <summary>No real loan has as many, and each is looked at beside every other.</summary>
    [Fact]
    public async Task A_loan_has_at_most_500_rates_and_500_offset_periods()
    {
        const string Rates = "There can be at most 500 rates.", Periods = "A loan can have at most 500 offset periods.";
        static Google.Type.Date On(int day) => new DateOnly(2010, 1, 1).AddDays(day) is var on ? Day(on.Year, on.Month, on.Day) : null!;
        LoanTerms WithRates(int count)
        {
            var terms = Loan([]);
            terms.Rates.Clear();
            terms.Rates.Add(Enumerable.Range(0, count).Select(i => new RateStep { From = On(i * 10), RateBp = 600 }));
            return terms;
        }

        LoanTerms WithTimes(int count) => Loan([.. Enumerable.Range(0, count).Select(i => Time(offset, On(i * 10), On((i * 10) + 5)))]);

        Assert.Equal(["rates"], await RefusedAsync(loan, WithRates(501)));
        Assert.Equal(["offset_periods.periods"], await RefusedAsync(loan, WithTimes(501)));
        // Far too many are refused before any is looked at beside another.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(["rates"], await RefusedAsync(loan, WithRates(30_000)));
        Assert.Equal(["offset_periods.periods"], await RefusedAsync(loan, WithTimes(30_000)));
        Assert.Equal(["offset_account_ids"], await RefusedAsync(loan, Loan(null, [.. Enumerable.Repeat(offset, 501)])));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));

        // As many as that are fine, and one more is refused in words where it is typed.
        Assert.Equal(500, (await SetAsync(loan, WithRates(500))).Rates.Count);
        var page = $"/prospera/accounts/{loan.Id}";
        using var rate = await browser.SendFormAsync(page, $"{page}/rate", ("rate", "6.09"), ("rate_from", "2026-12-01"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rate.StatusCode);
        Assert.Matches($"id=\"[^\"]*-rate-err\"[^>]*>(?s:(?!</p>).)*{Rates}", await rate.ReadHtmlAsync());

        Assert.Equal(500, (await SetAsync(loan, WithTimes(500))).OffsetPeriods.Periods.Count);
        var add = $"/prospera/accounts/{offset.Id}/offset/add";
        var version = (await home.GetAsync<AccountTerms>(Url(loan))).Version;
        using var period = await browser.SendFormAsync($"/prospera/accounts/{offset.Id}", add, ("loan", $"{loan.Id}:{version}"), ("first_day", "2026-12-01"), ("last_day", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, period.StatusCode);
        Assert.Matches($"id=\"[^\"]*-first_day-err\"[^>]*>(?s:(?!</p>).)*{Periods}", await period.ReadHtmlAsync());
    }

    /// <summary>A bank file doesn't say that an account is an offset, so it may be here as an everyday or savings account.</summary>
    [Fact]
    public async Task A_savings_account_linked_to_a_loan_becomes_an_offset_account()
    {
        var (bank, past, card) = (await AddAsync(AccountKind.Savings, "Shares offset", 5_000_00), await AddAsync(AccountKind.Savings, "Trip", 1_000_00), await AddAsync(AccountKind.CreditCard, "Card", 0));
        var form = await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/terms");
        Assert.Contains("A savings account becomes an offset account.", form);
        Assert.Contains($"value=\"{bank.Id}\"", form);
        Assert.DoesNotContain("A savings account becomes an offset account.", await browser.ReadPageAsync($"/prospera/accounts/{(await AddAsync(AccountKind.CarLoan, "Car", -1_000_00)).Id}/terms"));

        var saved = await SetAsync(loan, Loan([Time(bank), Time(past, null, Day(2026, 3, 13))]));

        Assert.Equal([bank.Id], saved.OffsetAccountIds);
        Assert.Equal((AccountKind.Offset, AccountKind.Savings), ((await home.AccountAsync(bank.Id)).Kind, (await home.AccountAsync(past.Id)).Kind));
        Assert.Contains(await home.ChangesAsync(bank.Id), c => c.Fields.Any(f => f.Field == "kind" && f.NewValue == "Offset"));
        Assert.Equal([First + "account_id"], await RefusedAsync(other, Loan([Time(card)])));
        Assert.Equal([First + "from"], await RefusedAsync(other, Loan([Time(bank)])));
        Assert.DoesNotContain(await home.ChangesAsync(bank.Id), c => c.Fields.Any(f => f.Field == "in_budget"));
    }

    /// <summary>Its row makes it an offset, not its kind, so nothing else that goes by the kind changes.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task An_everyday_account_linked_to_a_loan_stays_everyday_and_counts_for_it(bool? answered)
    {
        await ChargeAsync();
        var bank = await AddAsync(AccountKind.Transaction, "Pay account", 4_000_000);
        if (answered is { } inBudget) await home.PutAsync<SetBudgetAccountResponse>($"/prospera/v1/budgets/accounts/{bank.Id}", new SetBudgetAccountRequest { InBudget = inBudget });
        var before = (await home.ChangesAsync(bank.Id)).Count;

        var saved = await SetAsync(loan, Loan([Time(bank, Day(2026, 3, 14))]));

        Assert.Equal([bank.Id], saved.OffsetAccountIds);
        Assert.Equal((AccountKind.Transaction, before), ((await home.AccountAsync(bank.Id)).Kind, (await home.ChangesAsync(bank.Id)).Count));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            Assert.Equal(answered is null ? [] : [false], (await db.BudgetAccounts.Where(a => a.AccountId == Guid.Parse(bank.Id)).ToListAsync(TestContext.Current.CancellationToken)).Select(a => a.InBudget));
        }

        // The charges are what they are with $40,000 off from that day.
        var check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");
        Assert.Equal([bank.Id], check.OffsetAccountIds);
        Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0), (c.State, c.DifferenceCents)));
        Assert.Contains("Offset for Home loan", Pages.Words(await browser.ReadPageAsync("/prospera/accounts")), StringComparison.Ordinal);
        Assert.Contains("Offset for Home loan", Pages.Words(await browser.ReadPageAsync($"/prospera/accounts/{bank.Id}")), StringComparison.Ordinal);
        Assert.Contains($"value=\"{bank.Id}\" checked", await browser.ReadPageAsync($"/prospera/accounts/{loan.Id}/terms"), StringComparison.Ordinal);
        var found = await home.PostAsync<SearchResponse>("/prospera/v1/search", new SearchRequest { Text = "offset" });
        Assert.Contains(found.Groups.SelectMany(g => g.Hits), h => h.Id == bank.Id);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("owner")]
    [InlineData("offset")]
    public async Task A_change_that_is_not_of_what_it_is_leaves_an_everyday_offset_alone(string change)
    {
        await SetAsync(loan, Loan([Time(everyday, Day(2026, 3, 14))]));
        var version = (await home.GetAsync<AccountTerms>(Url(loan))).Version;
        var edit = Edit(await LinkedAsync(everyday));
        if (change == "name") edit.Name = "Bills";
        else if (change == "offset") edit.Kind = AccountKind.Offset;
        else
        {
            edit.Owners.Clear();
            edit.Owners.Add(new AccountOwner { PersonId = home.Sam.Id, BasisPoints = 10000 });
        }

        await home.PutAsync<Account>($"/prospera/v1/accounts/{everyday.Id}", edit);

        var terms = await home.GetAsync<AccountTerms>(Url(loan));
        Assert.Equal([Time(everyday, Day(2026, 3, 14))], terms.Loan.OffsetPeriods.Periods);
        Assert.Equal(version, terms.Version);
    }

    [Theory]
    [InlineData(AccountKind.Savings)]
    [InlineData(AccountKind.CreditCard)]
    public async Task An_everyday_offset_that_becomes_another_kind_was_one_until_last_night(AccountKind kind)
    {
        // The loan is repaid from another, as nothing is repaid from a card.
        var bank = await AddAsync(AccountKind.Transaction, "Pay account", 5_000_00);
        await SetAsync(loan, Loan([Time(bank, Day(2026, 3, 14))]));
        var edit = Edit(await LinkedAsync(bank));
        edit.Kind = kind;

        await home.PutAsync<Account>($"/prospera/v1/accounts/{bank.Id}", edit);

        Assert.Equal([Time(bank, Day(2026, 3, 14), Day(2026, 12, 4))], (await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);
        Assert.Contains(await home.ChangesAsync(loan.Id), c => c.Fields.Any(f => f.Field == "offset_accounts" && f.NewValue.Contains("to 4 Dec 2026", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_everyday_offset_that_is_closed_keeps_its_time_and_lowers_nothing_from_then_on()
    {
        await ChargeAsync();
        var bank = await AddAsync(AccountKind.Transaction, "Pay account", 0);
        await SetAsync(loan, Loan([]));
        var without = await OwedAsync();
        // It holds $40,000 from the day it is linked until it closes.
        await home.SpendAsync(bank, Day(2026, 3, 14), 4_000_000, "Moved in");
        await home.SpendAsync(bank, Day(2026, 12, 4), -4_000_000, "Moved out");
        await SetAsync(loan, Loan([Time(bank, Day(2026, 3, 14))]));
        await home.PostAsync<Account>($"/prospera/v1/accounts/{bank.Id}:close", new CloseAccountRequest { Version = (await LinkedAsync(bank)).Version, ClosedOn = Day(2026, 12, 4) });

        Assert.Equal([Time(bank, Day(2026, 3, 14))], (await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);
        var check = await home.GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");
        Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0), (c.State, c.DifferenceCents)));
        Assert.Equal(without, await OwedAsync());
    }

    /// <summary>What is owed on the loan at the end of each step of a year's forecast.</summary>
    private async Task<long[]> OwedAsync()
    {
        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
        var at = run.Accounts.Index().Single(a => a.Item.Id == loan.Id).Index;
        return [.. run.Points.Select(p => p.BalancesCents[at])];
    }

    /// <summary>The account once it is linked, which leaves it an everyday one.</summary>
    private async Task<Account> LinkedAsync(Account account)
    {
        var linked = await home.AccountAsync(account.Id);
        Assert.Equal(AccountKind.Transaction, linked.Kind);
        return linked;
    }

    /// <summary>One that nothing was recorded in is outside the household until it is linked. $500 a week goes into it.</summary>
    [Fact]
    public async Task Money_into_a_linked_account_without_records_lowers_the_interest()
    {
        var bare = await AddAsync(AccountKind.Transaction, "Joint savings pot", 0);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Into the pot", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = bare.Id, AmountCents = -500_00, Frequency = Frequency.Weekly, FirstDue = Day(2026, 12, 11), MatchText = "POT",
        });
        LoanTerms Terms(params OffsetPeriod[] offsets)
        {
            var terms = Loan(offsets);
            terms.SetRepaymentCents = 4_000_00;
            return terms;
        }

        await SetAsync(loan, Terms());
        var (before, owed) = (await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 }), await OwedAsync());
        Assert.DoesNotContain(before.Accounts, a => a.Id == bare.Id);

        await SetAsync(loan, Terms(Time(bare, Day(2026, 12, 5))));

        var after = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
        // A year from 5 December goes to the end of that month, which is 56 Fridays from 11 December 2026 to 31 December 2027.
        Assert.Equal(56 * 500_00, after.Points[^1].BalancesCents[after.Accounts.Index().Single(a => a.Item.Id == bare.Id).Index]);
        Assert.True((await OwedAsync())[^1] > owed[^1], "Less interest leaves less owed.");
        // One that was an offset only until last night is only a name again.
        await SetAsync(loan, Terms(Time(bare, Day(2026, 3, 1), Day(2026, 12, 4))));
        Assert.Equal(owed, await OwedAsync());
    }

    /// <summary>Nothing says more of its records once it is linked, so nothing is late, and the transfer page and its own page speak of it as before.</summary>
    [Fact]
    public async Task A_linked_account_without_records_misses_no_other_sides_and_is_still_told_as_not_here()
    {
        var bare = await AddAsync(AccountKind.Transaction, "Our offset", 0);
        var (old, newer) = (await home.SpendAsync(everyday, Day(2026, 6, 3), -700_00, "Put aside"), await home.SpendAsync(everyday, Day(2026, 7, 3), -650_00, "Put aside again"));
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{old.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = bare.Id });

        await SetAsync(loan, Loan([Time(bare, Day(2026, 3, 14))]));

        Assert.Empty((await home.GetAsync<ListMissingSidesResponse>("/prospera/v1/transfers:missing")).Missing);
        Assert.True((await home.AccountAsync(bare.Id)).OnlyAName);
        Assert.Contains("Not known yet", await browser.ReadPageAsync($"/prospera/accounts/{bare.Id}"), StringComparison.Ordinal);
        var page = System.Net.WebUtility.HtmlDecode(await browser.ReadPageAsync($"/prospera/transactions/{newer.Id}/transfer"));
        Assert.Contains("Our offset, not in Prospera yet", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"{home.Alex.DisplayName}'s account, not in Prospera yet", page, StringComparison.Ordinal);
    }

    /// <summary>The tax on a contract is settled through the account it is paid into, though savings earn taxed interest too.</summary>
    [Fact]
    public async Task Tax_is_still_settled_through_a_linked_everyday_account()
    {
        // The savings account is the older of the two.
        var saver = await AddAsync(AccountKind.Savings, "Trip", 20_000_00);
        var bank = await AddAsync(AccountKind.Transaction, "Pay account", 5_000_00);
        await home.PutAsync<AccountTerms>(Url(saver), new SetAccountTermsRequest { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 450 } } } });
        await SetAsync(loan, Loan([Time(bank, Day(2026, 12, 1))]));
        var scenario = await home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = "Contract" });
        await home.PostAsync<Scenario>($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest
        {
            Change = new()
            {
                AddFlow = new() { Name = "Contract", Kind = RecurringKind.Income, AccountId = bank.Id, AmountCents = 2_500_00, Frequency = Frequency.Weekly, First = Day(2027, 1, 8), Indexation = Indexation.None, Taxable = true },
            },
        });

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 5, ScenarioIds = { scenario.Id } });

        var settled = run.TaxYears.Where(y => y.SettledAccountId.Length > 0).ToList();
        Assert.NotEmpty(settled);
        Assert.All(settled, y => Assert.Equal(bank.Id, y.SettledAccountId));
    }

    /// <summary>The account the loan was repaid from is closed, so it is an everyday one that a what-if starts with.</summary>
    [Fact]
    public async Task A_what_if_still_pays_from_a_linked_everyday_account()
    {
        var spare = await AddAsync(AccountKind.Transaction, "Spare", 50_00);
        var terms = Loan([Time(everyday, Day(2026, 12, 1))]);
        var closing = await AddAsync(AccountKind.Transaction, "Old account", 0);
        terms.PaidFromAccountId = closing.Id;
        await SetAsync(loan, terms);
        await home.PostAsync<Account>($"/prospera/v1/accounts/{closing.Id}:close", new CloseAccountRequest { Version = closing.Version, ClosedOn = Day(2026, 12, 4) });

        var page = await browser.ReadPageAsync("/prospera/whatif/new?start=car");

        Assert.Matches($"<option value=\"{everyday.Id}\" selected", page);
        Assert.DoesNotMatch($"<option value=\"{spare.Id}\" selected", page);
    }

    [Fact]
    public async Task Search_finds_an_everyday_offset_only_while_its_loan_is_open()
    {
        var small = await AddAsync(AccountKind.Mortgage, "Old loan", 0);
        await SetAsync(small, Loan([Time(everyday, Day(2026, 3, 14))]));
        async Task<bool> IsFoundAsync() => (await home.PostAsync<SearchResponse>("/prospera/v1/search", new SearchRequest { Text = "offset" })).Groups.SelectMany(g => g.Hits).Any(h => h.Id == everyday.Id);
        Assert.True(await IsFoundAsync());

        await home.PostAsync<Account>($"/prospera/v1/accounts/{small.Id}:close", new CloseAccountRequest { Version = (await home.AccountAsync(small.Id)).Version, ClosedOn = Day(2026, 12, 4) });

        Assert.False(await IsFoundAsync());
        // Nor is it a link that changing its kind would end.
        Assert.DoesNotContain("its loan counts it as an offset", await browser.ReadPageAsync($"/prospera/accounts/{everyday.Id}/edit"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_everyday_accounts_page_links_it_to_a_loan_that_has_terms_and_its_form_says_that_its_kind_can_stay()
    {
        var page = $"/prospera/accounts/{everyday.Id}";
        Assert.Contains("Add the loan's rate and term, then link it", await browser.ReadPageAsync($"{page}/edit"), StringComparison.Ordinal);
        // Only a home loan is asked about: another seldom has an offset.
        await SetAsync(await AddAsync(AccountKind.CarLoan, "Car", -1_000_000), Loan([]));
        Assert.DoesNotContain("Link it to a loan", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        await SetAsync(loan, Loan([]));
        Assert.Contains("Link it to a loan", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        Assert.Contains("needn't change its kind", await browser.ReadPageAsync($"{page}/edit"), StringComparison.Ordinal);
        Assert.Contains("takes it out of its budget and safe to spend", await browser.ReadPageAsync($"{page}/edit"), StringComparison.Ordinal);

        var version = (await home.GetAsync<AccountTerms>(Url(loan))).Version;
        using (await browser.SendFormAsync(page, $"{page}/offset/add", ("loan", $"{loan.Id}:{version}"), ("first_day", "2026-12-01"), ("last_day", ""))) { }

        await LinkedAsync(everyday);
        Assert.Equal([Time(everyday, Day(2026, 12, 1))], (await home.GetAsync<AccountTerms>(Url(loan))).Loan.OffsetPeriods.Periods);
        Assert.Contains("link it again", await browser.ReadPageAsync($"{page}/edit"), StringComparison.Ordinal);
    }

    /// <summary>The household's main account: its budget, bills and spending go through it. Every amount is invented.</summary>
    [Fact]
    public async Task Linking_the_account_a_budget_runs_through_lowers_only_the_loans_interest()
    {
        foreach (var month in new[] { 9, 10, 11 })
        {
            await home.SpendAsync(everyday, Day(2026, month, 5), 6_130_00, "Some employer");
            await home.SpendAsync(everyday, Day(2026, month, 6), -1_260_37, "Corner store");
            await home.SpendAsync(everyday, Day(2026, month, 20), -84_15, "Chemist");
        }

        await home.SpendAsync(everyday, Day(2026, 12, 4), -1);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Power", Kind = RecurringKind.Bill, AccountId = everyday.Id, AmountCents = -211_40, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 18), MatchText = "Power",
            CategoryId = (await home.AddCategoryAsync()).Id,
        });
        // What is repaid is fixed, so that less interest is only less owed.
        LoanTerms Terms(params OffsetPeriod[] offsets)
        {
            var terms = Loan(offsets);
            terms.SetRepaymentCents = 4_000_00;
            return terms;
        }

        await SetAsync(loan, Terms());
        var before = await EverydayAsync();

        await SetAsync(loan, Terms(Time(everyday, Day(2026, 12, 1))));
        var after = await EverydayAsync();

        Assert.Equal(before.Budget, after.Budget);
        Assert.Equal(before.Safe, after.Safe);
        Assert.Equal(before.Cover, after.Cover);
        // Their kinds too: what goes by an account's kind goes by the same one.
        Assert.Equal(before.Run.Accounts, after.Run.Accounts);
        Assert.Equal(before.Run.Spending, after.Run.Spending);
        Assert.Equal(before.Run.Gaps, after.Run.Gaps);
        Assert.Equal(before.Run.Points.Select(p => (p.Date, p.MoneyInCents, p.MoneyOutCents)), after.Run.Points.Select(p => (p.Date, p.MoneyInCents, p.MoneyOutCents)));
        var (main, owed) = (IndexOf(before.Run, everyday), IndexOf(before.Run, loan));
        Assert.Equal(before.Run.Points.Select(p => p.BalancesCents[main]), after.Run.Points.Select(p => p.BalancesCents[main]));
        Assert.True(after.Run.Points[^1].BalancesCents[owed] > before.Run.Points[^1].BalancesCents[owed], "Less interest leaves less owed.");

        async Task<(Budget Budget, SafeToSpend Safe, ListAccountShortfallsResponse Cover, RunForecastResponse Run)> EverydayAsync()
        {
            var budget = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId == home.Alex.Id);
            return (budget, await home.GetAsync<SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend"), await home.GetAsync<ListAccountShortfallsResponse>("/prospera/v1/budgets/accounts:shortfalls"),
                await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 5 }));
        }

        static int IndexOf(RunForecastResponse run, Account account) => run.Accounts.Index().Single(a => a.Item.Id == account.Id).Index;
    }
}
