using System.Net;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.UnitTests.Feeds;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Bank feeds from adding a connection to payments in an account, with two invented companies. It is 20 December 2026 to begin with. Every name, number and amount is invented.</summary>
public sealed class BankFeedTests : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const string Feeds = "/prospera/v1/bank-feeds", Accounts = "/prospera/v1/bank-feed-accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ProsperaFixture fixture;
    private readonly StandInProvider first = new(), second = new("other", "Other company");
    private readonly SetClock clock = new("2026-12-20T02:00:00Z");
    private readonly ProsperaFactory host;
    private readonly string subject = ProsperaFixture.NewSubject();
    private Household home = null!;
    private Account everyday = null!;

    public BankFeedTests(ProsperaFixture fixture)
    {
        this.fixture = fixture;
        host = fixture.OnNewDatabase(now: clock, feeds: [first, second]);
    }

    public async ValueTask InitializeAsync()
    {
        home = await CreateAsync(fixture, host, subject);
        var request = home.NewAccount(opening: 1_000_00);
        (request.Name, request.LastFour) = ("Everyday", "4321");
        everyday = await home.AddAsync(request);
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 1_000_00);
        first.Settled["acc-1"] = [];
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task A_key_that_is_refused_is_not_kept_and_one_that_is_kept_is_never_given_back()
    {
        const string secret = "not-the-right-one";
        var refused = await home.PostRawAsync(Feeds, Connect(first, secret)).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("\"token\"", refused.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, refused.ToString(), StringComparison.Ordinal);
        Assert.Empty((await ListAsync()).Feeds);

        var feed = await home.PostAsync<BankFeed>(Feeds, Connect(first));
        Assert.Equal("Stand-in", feed.Name);
        await home.PostRawAsync(Feeds, Connect(first)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await host.Services.FetchDueAsync(Ct);

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        foreach (var page in (string[])["/prospera/bank-feeds", $"/prospera/bank-feeds/{feed.Id}/key", "/prospera/changes"]) Assert.DoesNotContain(StandInProvider.Token, await browser.ReadPageAsync(page), StringComparison.Ordinal);
        Assert.DoesNotContain(StandInProvider.Token, (await ListAsync()).ToString(), StringComparison.Ordinal);
        var stored = await DatabaseAsync(db => db.FeedConnections.Select(c => c.Secret).SingleAsync(Ct));
        Assert.DoesNotContain(StandInProvider.Token, System.Text.Encoding.UTF8.GetString(stored!), StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains(StandInProvider.Token, StringComparison.Ordinal) || l.Contains(secret, StringComparison.Ordinal) || l.Contains("00114321", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_first_fetch_is_looked_through_and_the_next_goes_in_by_itself()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();

        Assert.Empty(await home.TransactionsAsync(everyday));
        var preview = await WaitingAsync(at.Id);
        Assert.Contains(FetchReason.First, preview.Fetch.Reasons);
        Assert.Equal(2, preview.Counts.NewRows);
        await ConfirmAsync(preview);
        Assert.Equal([-9_50, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));

        clock.Now = clock.Now.AddDays(1);
        Bank(3, 20, -30_00, "Hardware");
        await host.Services.FetchAgainAsync(Ct);

        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);
        var now = await AccountAsync(at.Id);
        Assert.Equal((BankFeedAccountState.On, "", null), (now.State, now.WaitingImportId, now.OffSince));
        var imports = (await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports;
        Assert.All(imports, i => Assert.Equal((ImportFileFormat.Feed, at.Id), (i.Format, i.FeedAccountId)));

        // A day without news makes no import.
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(imports.Count, (await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Count);
    }

    [Fact]
    public async Task The_same_payments_from_a_file_and_then_a_feed_are_here_once_and_taking_the_fetch_out_keeps_the_files()
    {
        await FileAsync("12/12/2026,-45.00,Grocer 12 card purchase", "14/12/2026,-9.50,Cafe", "14/12/2026,-9.50,Cafe");
        Bank(1, 13, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 14, -9_50, "Cafe"); Bank(4, 16, -5_00, "Bus");
        var at = await MatchedAsync();
        var fetched = await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Equal(4, (await home.TransactionsAsync(everyday)).Count);

        await home.RemoveImportAsync(fetched);
        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);
        Assert.Equal(BankFeedAccountState.TakenOut, (await AccountAsync(at.Id)).State);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);

        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:restart", new RestartBankFeedAccountRequest());
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Equal(4, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task The_same_payments_from_a_feed_and_then_a_file_are_here_once_two_equal_ones_too()
    {
        Bank(1, 13, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));

        var draft = await home.PostAsync<Import>("/prospera/v1/imports", FileOf("12/12/2026,-45.00,Grocer 12 card purchase", "14/12/2026,-9.50,Cafe", "14/12/2026,-9.50,Cafe"));
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        Assert.Equal(0, preview.Counts.NewRows);
        await ConfirmAsync(preview);
        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task Other_ids_and_other_days_for_what_is_here_save_nothing_twice()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 15, -7_25, "Bakery");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));

        clock.Now = clock.Now.AddDays(1);
        first.Settled["acc-1"] = [.. first.Settled["acc-1"].Select(p => p with { Id = p.Id + "-again", Date = p.Date.AddDays(1) })];
        await host.Services.FetchAgainAsync(Ct);

        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task A_round_that_lost_the_connection_saves_nothing_and_one_that_was_cut_off_is_made_good()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var state = await scope.ServiceProvider.GetRequiredService<ImportGrpcService>().TakeInAsync(new(Guid.Parse(at.Id), Guid.NewGuid(),
                new FeedRead([new(FeedIds.Of(StandInProvider.Id, "p-9")!, new(2026, 12, 18), -1_00, "Kiosk")], new(2026, 12, 1), new(2026, 12, 20)), null), Ct);
            Assert.Equal(FetchedState.Dropped, state);
        }

        Assert.Single(await home.TransactionsAsync(everyday));

        // Read, but not listed any more: the company stops in the middle of a round.
        Bank(2, 18, -1_00, "Kiosk");
        first.Fails = FeedTrouble.TryLater;
        await host.Services.FetchAgainAsync(Ct);
        Assert.Single(await home.TransactionsAsync(everyday));
        Assert.Equal(BankFeedTrouble.TryLater, (await ListAsync()).Feeds[0].Trouble);
        first.Fails = null;
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        Assert.Equal(BankFeedTrouble.Unspecified, (await ListAsync()).Feeds[0].Trouble);
    }

    [Fact]
    public async Task One_company_that_gives_no_answer_in_time_keeps_no_other_waiting()
    {
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await home.PostAsync<BankFeed>(Feeds, Connect(second));
        await host.Services.FetchDueAsync(Ct);

        first.Meanwhile = () => throw new TaskCanceledException();
        Assert.Equal(2, await host.Services.FetchAgainAsync(Ct));

        Assert.Null(first.Meanwhile);
        Assert.Equal([("Other company", BankFeedTrouble.Unspecified), ("Stand-in", BankFeedTrouble.TryLater)], (await ListAsync()).Feeds.Select(f => (f.Name, f.Trouble)).OrderBy(f => f.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_wrong_match_is_put_right_and_what_waited_for_it_is_dropped()
    {
        var other = await home.AddAsync(home.NewAccount(AccountKind.Savings));
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync(other);
        var waited = await WaitingAsync(at.Id);

        at = await AccountAsync(at.Id);
        await home.PostRawAsync($"{Accounts}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version + 1, AccountId = everyday.Id }).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = everyday.Id });
        await home.PostRawAsync($"/prospera/v1/imports/{waited.Import.Id}:confirm", new ConfirmImportRequest { Version = waited.Import.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));

        Assert.Empty(await home.TransactionsAsync(other));
        Assert.Single(await home.TransactionsAsync(everyday));
    }

    [Theory]
    [InlineData(AccountKind.CreditCard)]
    [InlineData(AccountKind.Mortgage)]
    public async Task What_is_owed_is_asked_about_once_and_never_saved_the_wrong_way_round(AccountKind kind)
    {
        var request = home.NewAccount(kind, 0);
        request.Source = BalanceSource.Transactions;
        var debt = await home.AddAsync(request);
        // This bank writes a purchase, and what is owed, above nothing.
        first.Accounts["acc-1"] = ("Owed", "00118888", 45_00);
        first.Settled["acc-1"] = [new("p-1", new(2026, 12, 12), 45_00, true, "Hardware")];
        var at = await MatchedAsync(debt);

        var preview = await WaitingAsync(at.Id);
        Assert.True(preview.Fetch.AsksAmounts);
        await home.PostRawAsync($"/prospera/v1/imports/{preview.Import.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = true, BalanceTurned = true });
        await ConfirmAsync(await WaitingAsync(at.Id));

        Assert.Equal(-45_00, Assert.Single(await home.TransactionsAsync(debt)).AmountCents);
        Assert.Equal(-45_00, (await home.AccountAsync(debt.Id)).BalanceCents);

        clock.Now = clock.Now.AddDays(1);
        first.Accounts["acc-1"] = ("Owed", "00118888", 50_00);
        first.Settled["acc-1"].Add(new("p-2", new(2026, 12, 20), 5_00, true, "Bus"));
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(-50_00, (await home.AccountAsync(debt.Id)).BalanceCents);
    }

    [Fact]
    public async Task After_forty_days_paused_nothing_in_between_is_passed_over()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        var covered = (await AccountAsync(at.Id)).CoveredTo;
        var feed = (await ListAsync()).Feeds[0];
        await home.PostAsync<BankFeed>($"{Feeds}/{feed.Id}:pause", new PauseBankFeedRequest { IsPaused = true });
        await home.PostRawAsync($"{Feeds}/{feed.Id}:fetch", new FetchBankFeedRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);

        first.Settled["acc-1"].Add(new("p-2", new(2026, 12, 22), 11_00, false, "Bus"));
        first.Settled["acc-1"].Add(new("p-3", new(2027, 1, 25), 12_00, false, "Hardware"));
        clock.Now = clock.Now.AddDays(40);
        Assert.Equal(0, await host.Services.FetchAgainAsync(Ct));
        await home.PostAsync<BankFeed>($"{Feeds}/{feed.Id}:pause", new PauseBankFeedRequest());
        await host.Services.FetchAgainAsync(Ct);
        if ((await AccountAsync(at.Id)).WaitingImportId.Length > 0) await ConfirmAsync(await WaitingAsync(at.Id));

        Assert.Equal([-12_00, -11_00, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));
        // So many days on at once isn't believed until it says so another day: the company may be some days behind.
        Assert.Equal(covered, (await AccountAsync(at.Id)).CoveredTo);
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(new() { Year = 2027, Month = 1, Day = 29 }, (await AccountAsync(at.Id)).CoveredTo);
    }

    [Fact]
    public async Task A_page_from_before_a_newer_fetch_saves_nothing_and_keeps_its_ticks()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        var waited = await WaitingAsync(at.Id);
        var address = $"/prospera/import/{waited.Import.Id}";
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var old = await browser.ReadPageAsync(address);
        Assert.Contains("Look through what was fetched", old, StringComparison.Ordinal);
        Assert.Contains("$45.00 went out: Grocer 12", old, StringComparison.Ordinal);
        Assert.Contains("You have $", old, StringComparison.Ordinal);
        Assert.DoesNotContain("Discard file", old, StringComparison.Ordinal);

        Bank(3, 15, -7_25, "Bakery");
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        // The cafe unticked. A bank's newest payment comes first, and a later fetch puts what is new after them all.
        var (grocer, cafe) = (RowOf(waited, "Grocer 12"), RowOf(waited, "Cafe"));
        using var answer = await browser.SendAsync(Pages.FormRequest(old, address + "/confirm", ("row", grocer)), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);
        var page = await answer.ReadHtmlAsync();
        Assert.Contains(ImportGrpcService.Newer, page, StringComparison.Ordinal);
        Assert.Empty(await home.TransactionsAsync(everyday));
        waited = await WaitingAsync(at.Id);
        var bakery = RowOf(waited, "Bakery");
        Assert.Equal((grocer, cafe), (RowOf(waited, "Grocer 12"), RowOf(waited, "Cafe")));
        Assert.Equal((true, false, true), (IsTicked(grocer), IsTicked(cafe), IsTicked(bakery)));
        using var saved = await browser.SendAsync(Pages.FormRequest(page, address + "/confirm", ("row", grocer), ("row", bakery)), Ct);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([-7_25, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));

        // What was left out isn't fetched again until somebody wants it back.
        var details = await home.GetAsync<GetBankFeedAccountResponse>($"{Accounts}/{at.Id}");
        var left = Assert.Single(details.LeftOut);
        Assert.Equal("Cafe", left.Description);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        await home.PostAsync<BringBackLeftOutResponse>($"{Accounts}/{at.Id}:bringBack", new BringBackLeftOutRequest { FeedId = left.FeedId });
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);

        static string RowOf(ImportPreview preview, string words) => preview.Rows.ToList().FindIndex(r => r.Description == words).ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool IsTicked(string row) => page.Contains($"name=\"row\" value=\"{row}\" checked", StringComparison.Ordinal)
            || (page.Contains($"name=\"row\" value=\"{row}\"", StringComparison.Ordinal) ? false : throw new InvalidOperationException($"There is no row {row}."));
    }

    [Fact]
    public async Task What_the_bank_no_longer_shows_stays_and_is_said()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        first.Settled["acc-1"].RemoveAt(1);
        await host.Services.FetchAgainAsync(Ct);

        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        Assert.Equal("Cafe", Assert.Single((await home.GetAsync<GetBankFeedAccountResponse>($"{Accounts}/{at.Id}")).Gone).Description);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Contains("The bank no longer shows this one", await browser.ReadPageAsync($"/prospera/bank-feeds/accounts/{at.Id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_left_out_or_deleted_comes_unticked_when_the_bank_gives_it_another_id()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        await DeleteAsync("Cafe");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Single(await home.TransactionsAsync(everyday));

        first.Settled["acc-1"] = [.. first.Settled["acc-1"].Select(p => p with { Id = "new-" + p.Id })];
        await host.Services.FetchAgainAsync(Ct);
        var waits = await WaitingAsync(at.Id);
        Assert.Contains(FetchReason.LeftOut, waits.Fetch.Reasons);
        Assert.True(Assert.Single(waits.Rows, r => r.Description == "Cafe").CanInclude);
        await ConfirmAsync(waits);
        await host.Services.FetchAgainAsync(Ct);

        Assert.Equal("", (await AccountAsync(at.Id)).WaitingImportId);
        Assert.Equal("Grocer 12", Assert.Single(await home.TransactionsAsync(everyday)).Description);
        Assert.Single((await DetailsAsync(at.Id)).LeftOut);
    }

    [Fact]
    public async Task One_payment_a_feed_brought_can_be_deleted_and_brought_back_and_one_from_a_file_cannot()
    {
        await FileAsync("10/12/2026,-3.00,Kiosk");
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        var rows = await home.TransactionsAsync(everyday);
        Assert.Equal([true, true, false], rows.Select(r => r.IsFetched));
        await home.DeleteRawAsync($"/prospera/v1/transactions/{rows[2].Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Contains("fetched from your bank", await browser.ReadPageAsync($"/prospera/transactions/{rows[0].Id}/delete"), StringComparison.Ordinal);
        using var gone = await browser.SendFormAsync($"/prospera/transactions/{rows[0].Id}/delete", $"/prospera/transactions/{rows[0].Id}/delete");
        Assert.Equal(HttpStatusCode.Redirect, gone.StatusCode);
        Assert.Contains(await home.ChangesAsync(rows[0].Id), c => c.Action == "deleted");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);

        await home.PostAsync<BringBackLeftOutResponse>($"{Accounts}/{at.Id}:bringBack", new BringBackLeftOutRequest { FeedId = Assert.Single((await DetailsAsync(at.Id)).LeftOut).FeedId });
        await host.Services.FetchDueAsync(Ct);
        // The page says that it is shown first.
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        var shown = await WaitingAsync(at.Id);
        Assert.Contains(FetchReason.Asked, shown.Fetch.Reasons);
        await ConfirmAsync(shown);
        Assert.Equal(3, (await home.TransactionsAsync(everyday)).Count);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal("", (await AccountAsync(at.Id)).WaitingImportId);
    }

    /// <summary>What a bank says without money moving is kept and shown, and nobody is asked to sort it.</summary>
    [Fact]
    public async Task A_note_of_no_money_needs_no_category()
    {
        await FileAsync("07/12/2026,0.00,ACCOUNT ADDED AS OFFSET ACCOUNT", "08/12/2026,-9.50,Cafe one");
        var all = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={everyday.Id}");
        Assert.Equal((2, 1), (all.TotalCount, all.UncategorisedCount));
        Assert.Equal("Cafe one", Assert.Single((await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={everyday.Id}&uncategorised=true")).Transactions).Description);

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var rows = (await browser.ReadPageAsync($"/prospera/transactions?account_id={everyday.Id}")).Split("<li class=\"tx");
        Assert.Contains("Bank note", rows.Single(r => r.Contains("ADDED AS OFFSET", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("Choose", rows.Single(r => r.Contains("Cafe one", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_somebody_took_for_the_same_can_be_put_in_after_all()
    {
        await FileAsync("14/12/2026,-9.50,Cafe one");
        Bank(1, 16, -9_50, "Cafe two");
        var at = await MatchedAsync();
        var waits = await WaitingAsync(at.Id);
        Assert.Equal(1, waits.Counts.PossibleDuplicates);
        var fetched = await ConfirmAsync(waits);
        Assert.Single(await home.TransactionsAsync(everyday));
        var same = Assert.Single((await DetailsAsync(at.Id)).Same);
        Assert.Equal(("Cafe two", "Cafe one"), (same.Payment.Description, same.TakenFor.Description));

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        using var said = await browser.SendFormAsync($"/prospera/bank-feeds/accounts/{at.Id}", $"/prospera/bank-feeds/accounts/{at.Id}/separate");
        Assert.Equal(HttpStatusCode.Redirect, said.StatusCode);
        Assert.Equal(["Cafe two", "Cafe one"], (await home.TransactionsAsync(everyday)).Select(t => t.Description));
        Assert.Empty((await DetailsAsync(at.Id)).Same);
        await home.PostRawAsync($"{Accounts}/{at.Id}:separate", new SeparateBankFeedPaymentRequest { FeedId = same.Payment.FeedId }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(("", 2), ((await AccountAsync(at.Id)).WaitingImportId, (await home.TransactionsAsync(everyday)).Count));

        // It is that fetch's, and goes with it.
        await home.RemoveImportAsync(fetched);
        Assert.Equal("Cafe one", Assert.Single(await home.TransactionsAsync(everyday)).Description);
    }

    [Fact]
    public async Task One_empty_answer_neither_drops_what_waits_nor_covers_the_days()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        var covered = (await AccountAsync(at.Id)).CoveredTo;
        Bank(3, 11, -7_00, "Butcher");
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        var waits = (await AccountAsync(at.Id)).WaitingImportId;
        Assert.NotEqual("", waits);

        first.Settled["acc-1"].Clear();
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        await host.Services.FetchAgainAsync(Ct);
        var now = await AccountAsync(at.Id);
        Assert.Equal((waits, covered), (now.WaitingImportId, now.CoveredTo));
        Assert.Equal(1, (await WaitingAsync(at.Id)).Counts.NewRows);
        Assert.Empty((await DetailsAsync(at.Id)).Gone);

        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(2, (await DetailsAsync(at.Id)).Gone.Count);
        Assert.Equal(covered, (await AccountAsync(at.Id)).CoveredTo);
    }

    [Fact]
    public async Task A_wrong_answer_about_which_way_round_can_be_turned_before_anything_is_saved_and_is_asked_again_once_nothing_is()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = true, BalanceTurned = true });
        var waits = await WaitingAsync(at.Id);
        Assert.Equal((true, true, 45_00), (waits.Fetch.MayTurn, waits.Fetch.AmountsTurned, Assert.Single(waits.Rows).AmountCents));

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = $"/prospera/import/{waits.Import.Id}";
        using var turned = await browser.SendFormAsync(page, page + "/turn-amounts");
        Assert.Equal(HttpStatusCode.Redirect, turned.StatusCode);
        waits = await WaitingAsync(at.Id);
        Assert.Equal((false, -45_00), (waits.Fetch.AmountsTurned, Assert.Single(waits.Rows).AmountCents));

        // Saved the wrong way round all the same, and taken out: nothing of that answer is left.
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = true });
        var saved = await ConfirmAsync(await WaitingAsync(at.Id));
        await home.RemoveImportAsync(saved);
        Assert.Equal((null, null), await DatabaseAsync(async db => await db.FeedAccounts.Select(f => new { f.AmountsTurned, f.BalanceTurned }).SingleAsync(Ct) is var f ? (f.AmountsTurned, f.BalanceTurned) : default));
    }

    [Fact]
    public async Task After_a_long_stop_a_late_payment_is_found_and_shown_and_the_page_says_how_far_back_it_looks()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        // Sixty days on the company still lacks one from four weeks ago, on the second day too.
        clock.Now = clock.Now.AddDays(60);
        for (var i = 0; i < 3; i++)
        {
            first.Settled["acc-1"].Add(new($"d-{i}", DateOnly.FromDateTime(clock.Now.UtcDateTime), 1_00, false, $"Kiosk {i}"));
            await host.Services.FetchAgainAsync(Ct);
            clock.Now = clock.Now.AddDays(1);
        }

        var now = await AccountAsync(at.Id);
        Assert.Equal(("", 2027, 2), (now.WaitingImportId, now.CoveredTo.Year, now.CoveredTo.Month));
        Assert.Equal(new() { Year = 2026, Month = 11, Day = 28 }, now.LooksFrom);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Contains("Each fetch looks again from 28 Nov", await browser.ReadPageAsync($"/prospera/bank-feeds/accounts/{at.Id}"), StringComparison.Ordinal);

        first.Settled["acc-1"].Add(new("late", new(2027, 1, 21), 11_00, false, "Bus"));
        await host.Services.FetchAgainAsync(Ct);
        var shown = await WaitingAsync(at.Id);
        Assert.Contains(FetchReason.Old, shown.Fetch.Reasons);
        Assert.Equal("Bus", Assert.Single(shown.Rows, r => r.State == ImportRowState.New).Description);
        await ConfirmAsync(shown);
        Assert.Equal(5, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task Which_way_round_cannot_be_turned_while_payments_read_by_it_are_here()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        // One from long before waits, and with it the page that has the answers.
        Bank(2, 1, -5_00, "Bus");
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);
        Assert.False((await WaitingAsync(at.Id)).Fetch.MayTurn);
        await home.PostRawAsync($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = true }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { BalanceTurned = true }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        // What it is already is no change.
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = false, BalanceTurned = false });
        await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Equal([-45_00, -5_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));
    }

    [Fact]
    public async Task With_the_homes_key_for_prints_lost_the_account_is_carried_on_and_nothing_is_here_twice()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 15, -7_25, "Bakery");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        await DeleteAsync("Bakery");
        await DatabaseAsync(db => db.AccountNumberKeys.ExecuteUpdateAsync(set => set.SetProperty(k => k.ProtectedKey, new byte[] { 1, 2, 3 }), Ct));
        clock.Now = clock.Now.AddDays(1);
        await host.Services.FetchAgainAsync(Ct);

        // The company's accounts can't be told for the ones there were, so nothing is fetched until somebody says which it is.
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        var there = (await ListAsync()).Feeds[0].Banks.SelectMany(b => b.Accounts).Single(a => a.State == BankFeedAccountState.New);
        Assert.Equal((everyday.Id, true), (there.SuggestedAccountId, there.IsCarriedOn));
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{there.Id}:match", new MatchBankFeedAccountRequest { Version = there.Version, AccountId = everyday.Id });
        await host.Services.FetchDueAsync(Ct);
        var shown = await WaitingAsync(there.Id);
        Assert.Equal(0, shown.Counts.NewRows);
        Assert.Contains(FetchReason.LeftOut, shown.Fetch.Reasons);
        await ConfirmAsync(shown);

        clock.Now = clock.Now.AddDays(1);
        Bank(4, 21, -3_00, "Kiosk");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal([-3_00, -9_50, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));
    }

    [Fact]
    public async Task A_deleted_payment_stays_away_by_the_banks_words_and_comes_back_whole_with_one_tap()
    {
        // Typed in with another day and other words than the bank's.
        await home.SpendAsync(everyday, new() { Year = 2026, Month = 12, Day = 13 }, -9_50, "By hand");
        Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        Rename("second-");
        await host.Services.FetchAgainAsync(Ct);
        // Somebody said already that these words on that day are the payment here, so it isn't asked again, whatever the id.
        Assert.Equal("", (await AccountAsync(at.Id)).WaitingImportId);
        Assert.Equal(2, await DatabaseAsync(db => db.FeedIds.CountAsync(Ct)));

        await DeleteAsync("By hand");
        Assert.Single((await DetailsAsync(at.Id)).LeftOut);
        Rename("third-");
        await host.Services.FetchAgainAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Empty(await home.TransactionsAsync(everyday));

        await home.PostAsync<BringBackLeftOutResponse>($"{Accounts}/{at.Id}:bringBack", new BringBackLeftOutRequest { FeedId = Assert.Single((await DetailsAsync(at.Id)).LeftOut).FeedId });
        Assert.Empty((await DetailsAsync(at.Id)).LeftOut);
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));
        Assert.Equal("Cafe", Assert.Single(await home.TransactionsAsync(everyday)).Description);

        void Rename(string before) => first.Settled["acc-1"] = [.. first.Settled["acc-1"].Select(p => p with { Id = before + p.Id })];
    }

    [Fact]
    public async Task After_a_wrong_the_same_is_undone_the_payment_is_fetched_again()
    {
        await FileAsync("18/12/2026,-9.50,Cafe one");
        Bank(1, 16, -9_50, "Cafe two");
        var at = await MatchedAsync();
        await home.RemoveImportAsync(await ConfirmAsync(await WaitingAsync(at.Id)));
        // Meanwhile a file goes on, so that the last payment here is long after it.
        clock.Now = clock.Now.AddDays(32);
        await FileAsync("18/12/2026,-9.50,Cafe one", "18/01/2027,-2.00,Kiosk");
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:restart", new RestartBankFeedAccountRequest());
        await host.Services.FetchDueAsync(Ct);

        Assert.Contains((await WaitingAsync(at.Id)).Rows, r => r.Description == "Cafe two");
    }

    [Fact]
    public async Task Taking_out_what_an_old_connection_brought_stops_the_one_there_is_now()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        var old = await ConfirmAsync(await WaitingAsync(at.Id));
        second.Accounts["other-9"] = ("Example everyday", "00114321", 1_000_00);
        second.Settled["other-9"] = [new("z-1", new(2026, 12, 12), 45_00, false, "Grocer 12"), new("z-2", new(2026, 12, 14), 9_50, false, "Cafe")];
        await home.PostAsync<BankFeed>(Feeds, Connect(second));
        await host.Services.FetchDueAsync(Ct);
        var there = (await ListAsync()).Feeds[1].Banks[0].Accounts[0];
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{there.Id}:match", new MatchBankFeedAccountRequest { Version = there.Version, AccountId = everyday.Id });
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(there.Id));
        (await home.DeleteRawAsync($"{Feeds}/{(await ListAsync()).Feeds[0].Id}")).EnsureSuccessStatusCode();

        await home.RemoveImportAsync(old);
        Assert.Equal(BankFeedAccountState.TakenOut, (await AccountAsync(there.Id)).State);
        await host.Services.FetchAgainAsync(Ct);
        Assert.Empty(await home.TransactionsAsync(everyday));
    }

    [Fact]
    public async Task A_payment_typed_in_since_leaves_no_gap_when_another_company_carries_on()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        (await home.DeleteRawAsync($"{Feeds}/{(await ListAsync()).Feeds[0].Id}")).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddDays(60);
        await home.SpendAsync(everyday, new() { Year = 2027, Month = 2, Day = 15 }, -3_00, "By hand");
        second.Accounts["other-9"] = ("Example everyday", "00114321", 1_000_00);
        second.Settled["other-9"] = [new("z-1", new(2026, 12, 12), 45_00, false, "Grocer 12"), new("z-2", new(2027, 1, 5), 9_50, false, "Cafe")];
        await home.PostAsync<BankFeed>(Feeds, Connect(second));
        await host.Services.FetchDueAsync(Ct);
        await MatchAsync(everyday);

        Assert.Contains((await WaitingAsync((await ListAsync()).Feeds[0].Banks[0].Accounts[0].Id)).Rows, r => r.Description == "Cafe");
    }

    [Fact]
    public async Task A_company_that_says_tomorrow_keeps_no_other_waiting()
    {
        first.Settled["acc-1"].Clear();
        second.Accounts["other-9"] = ("Example savings", "00118888", 5_00);
        second.Settled["other-9"] = [];
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await home.PostAsync<BankFeed>(Feeds, Connect(second));
        var limited = await DatabaseAsync(db => db.FeedConnections.Where(c => c.Provider == StandInProvider.Id).Select(c => c.LimitedBy).SingleAsync(Ct));
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        await DatabaseAsync(db => db.Database.ExecuteSqlAsync($"INSERT INTO feed_paces (limited_by, next_call_at) VALUES ({limited}, {tomorrow}) ON CONFLICT (limited_by) DO UPDATE SET next_call_at = EXCLUDED.next_call_at", Ct));
        var asked = first.Asked;
        Assert.Equal(2, await host.Services.FetchDueAsync(Ct));

        Assert.Equal(asked, first.Asked);
        var feeds = (await ListAsync()).Feeds.ToDictionary(f => f.Name, f => (f.Trouble, f.Banks.Count));
        Assert.Equal((BankFeedTrouble.TryLater, 0), feeds["Stand-in"]);
        Assert.Equal((BankFeedTrouble.Unspecified, 1), feeds["Other company"]);
        // Not before it said.
        Assert.True(await DatabaseAsync(db => db.FeedTurns.Where(t => db.FeedConnections.Any(c => c.Id == t.ConnectionId && c.Provider == StandInProvider.Id)).Select(t => t.DueAt).SingleAsync(Ct)) > DateTimeOffset.UtcNow.AddHours(20));
    }

    /// <summary>As when somebody matches one account after another: the first of them starts a round, which doesn't know of the rest.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_account_matched_while_a_round_is_running_is_fetched_right_after_it(bool fails)
    {
        Bank(1, 12, -45_00, "Grocer 12");
        first.Accounts["acc-2"] = ("Second Example", "00119999", 500_00);
        first.Settled["acc-2"] = [new("q-1", new(2026, 12, 12), 20_00, false, "Baker 12")];
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await host.Services.FetchDueAsync(Ct);
        var (one, two) = (await AtBankAsync("Everyday Example"), await AtBankAsync("Second Example"));
        var second = await home.AddAsync(home.NewAccount(opening: 500_00));
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{one.Id}:match", new MatchBankFeedAccountRequest { Version = one.Version, AccountId = everyday.Id });
        first.Meanwhile = async () =>
        {
            await home.PostAsync<BankFeedAccount>($"{Accounts}/{two.Id}:match", new MatchBankFeedAccountRequest { Version = two.Version, AccountId = second.Id });
            if (fails) first.Fails = FeedTrouble.TryLater;
        };
        await host.Services.FetchDueAsync(Ct);

        // The provider that didn't answer isn't asked again at once for it.
        Assert.Equal(!fails, (await AtBankAsync("Second Example")).WaitingImportId.Length > 0);
        Assert.True(await DatabaseAsync(db => db.FeedTurns.Select(t => t.DueAt).SingleAsync(Ct)) > DateTimeOffset.UtcNow);

        async Task<BankFeedAccount> AtBankAsync(string name) => (await ListAsync()).Feeds[0].Banks[0].Accounts.Single(a => a.Name == name);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("new key")]
    [InlineData("removed")]
    public async Task A_round_that_is_running_stops_when_somebody_pauses_removes_or_types_a_new_key(string what)
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var feed = await home.PostAsync<BankFeed>(Feeds, Connect(first));
        var (before, after) = (0, 0);
        first.Meanwhile = async () =>
        {
            before = first.Asked;
            if (what == "paused") await home.PostAsync<BankFeed>($"{Feeds}/{feed.Id}:pause", new PauseBankFeedRequest { IsPaused = true });
            else if (what == "removed") (await home.DeleteRawAsync($"{Feeds}/{feed.Id}")).EnsureSuccessStatusCode();
            else
            {
                await home.PostAsync<BankFeed>($"{Feeds}/{feed.Id}:setKey", new SetBankFeedKeyRequest { Values = { ["customer"] = "8", ["token"] = StandInProvider.Token } });
                // With the new key it is due at once, and would be asked again in this same round: not what this is about. Rounds go by the real time here, and not by the test's own.
                var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
                await DatabaseAsync(db => db.FeedTurns.ExecuteUpdateAsync(set => set.SetProperty(t => t.DueAt, tomorrow), Ct));
            }

            // Trying the new key asks once itself.
            after = first.Asked;
        };
        await host.Services.FetchDueAsync(Ct);

        Assert.True(before > 0);
        Assert.Equal(after, first.Asked);
        Assert.Equal(0, await DatabaseAsync(db => db.FeedBanks.CountAsync(Ct)));
    }

    [Fact]
    public async Task The_companys_ids_of_banks_and_accounts_are_not_there_to_read()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await MatchedAsync();
        var kept = await DatabaseAsync(db => db.Database.SqlQuery<string>($"SELECT row_to_json(a)::text || encode(a.ref, 'escape') AS \"Value\" FROM feed_accounts a UNION ALL SELECT row_to_json(b)::text || encode(b.ref, 'escape') FROM feed_banks b").ToListAsync(Ct));
        Assert.Equal(2, kept.Count);
        Assert.DoesNotContain(kept, k => k.Contains("acc-1", StringComparison.Ordinal) || k.Contains("consent-1", StringComparison.Ordinal));
        // The same ones are known again.
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal((1, 1), await DatabaseAsync(async db => (await db.FeedBanks.CountAsync(Ct), await db.FeedAccounts.CountAsync(Ct))));
    }

    [Fact]
    public async Task Notes_of_no_money_on_a_loan_are_kept_and_offered_as_after_a_file()
    {
        var loan = await NotedTermsTests.AddLoanAsync(home);
        first.Accounts["acc-1"] = ("Home loan", "00117777", -40_000_000);
        first.Settled["acc-1"] = [new("p-1", new(2026, 12, 7), 0, false, "PLEASE NOTE FROM 07 Dec 2026 YOUR DEBIT INT RATE IS 5.10%"), new("p-2", new(2026, 12, 8), 1_000_00, false, "INTEREST CHARGED")];
        var at = await MatchedAsync(loan);
        var preview = await WaitingAsync(at.Id);
        if (preview.Fetch.AsksAmounts || preview.Fetch.AsksBalance)
        {
            await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:answerSigns", new AnswerBankFeedSignsRequest { AmountsTurned = false, BalanceTurned = false });
            preview = await WaitingAsync(at.Id);
        }

        await ConfirmAsync(preview);
        Assert.Contains(await home.TransactionsAsync(loan), t => t.AmountCents == 0 && t.Description.Contains("5.10%", StringComparison.Ordinal));
        Assert.Equal(NotedTermsState.Offered, (await home.GetAsync<NotedTerms>($"/prospera/v1/accounts/{loan.Id}/notedTerms")).State);
    }

    /// <summary>What a savings account pays is told from its interest, once a balance of the bank's own bears it out. One from the middle of a day is none of a day's end.</summary>
    [Fact]
    public async Task Interest_from_a_feed_shows_the_rate_once_the_bank_gives_a_closing_balance()
    {
        var request = home.NewAccount(AccountKind.Savings, 20_000_00);
        (request.Name, request.Source) = ("Rainy day", BalanceSource.Transactions);
        var savings = await home.AddAsync(request);
        // 4.75% on each 1st for the month before, and a note of no money.
        var balance = 20_000_00L;
        first.Settled["acc-1"] = [new("n-1", new(2026, 12, 1), 0, false, "YOUR INTEREST RATE IS 4.75%")];
        for (var on = new DateOnly(2026, 7, 1); on <= new DateOnly(2026, 12, 1); on = on.AddMonths(1))
        {
            var cents = (long)decimal.Round((decimal)balance * 475 * DateTime.DaysInMonth(on.AddDays(-1).Year, on.AddDays(-1).Month) / 3_650_000, MidpointRounding.AwayFromZero);
            first.Settled["acc-1"].Add(new($"i-{on.Month}", on, cents, true, "Interest paid"));
            balance += cents;
        }

        first.Settled["acc-1"].Add(new("d-1", new(2026, 12, 20), 100_00, true, "Deposit"));
        first.Accounts["acc-1"] = ("Rainy day Example", "00114321", balance + 100_00);
        // Noon on the day of the deposit.
        first.FreshAt = clock.Now;

        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await host.Services.FetchDueAsync(Ct);
        var at = (await ListAsync()).Feeds[0].Banks[0].Accounts[0];
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = savings.Id, FetchFrom = Day(2026, 6, 15) });
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(at.Id));

        var rows = await home.TransactionsAsync(savings);
        Assert.Equal((8, 6), (rows.Count, rows.Count(t => t.Description == "Interest paid")));
        Assert.Contains(rows, t => t.AmountCents == 0 && t.Description.Contains("4.75%", StringComparison.Ordinal));
        Assert.Equal((null, null), await KeptAsync());
        Assert.Equal(PaidRateState.Unproven, (await RateAsync()).State);

        // The next day has nothing new, and says what the 20th closed on.
        clock.Now = clock.Now.AddDays(1);
        first.FreshAt = clock.Now;
        await host.Services.FetchAgainAsync(Ct);

        Assert.Equal((balance + 100_00, new DateOnly(2026, 12, 20)), await KeptAsync());
        var rate = await RateAsync();
        Assert.Equal((PaidRateState.Offered, 475), (rate.State, rate.RateBp));

        // A later one that brings something keeps its own.
        first.Settled["acc-1"].Add(new("d-2", new(2026, 12, 22), 50_00, true, "Deposit two"));
        first.Accounts["acc-1"] = ("Rainy day Example", "00114321", balance + 150_00);
        clock.Now = clock.Now.AddDays(2);
        first.FreshAt = clock.Now;
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal((balance + 150_00, new DateOnly(2026, 12, 22)), await KeptAsync());

        Task<PaidRate> RateAsync() => home.GetAsync<PaidRate>($"/prospera/v1/accounts/{savings.Id}/paidRate");
        async Task<(long?, DateOnly?)> KeptAsync()
        {
            var last = await DatabaseAsync(db => db.Imports.AsNoTracking().Where(i => i.FeedAccountId != null && i.State == ImportState.Confirmed).OrderByDescending(i => i.CreatedAt).FirstAsync(Ct));
            return (last.BankBalanceCents, last.BankBalanceOn);
        }
    }

    /// <summary>The first balance had a payment in it that was still on its way, so the opening worked back from it is out by that. A payment that the bank never listed looks the same, so nothing is put right by itself.</summary>
    [Fact]
    public async Task An_opening_that_is_out_by_a_payment_on_its_way_is_put_right_with_one_tap()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        // $20.00 is on its way.
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 935_00);
        first.FreshAt = clock.Now;
        var at = await MatchedAsync();
        var preview = await WaitingAsync(at.Id);
        await ConfirmAsync(preview, new OpeningBalance { Date = Day(2026, 12, 12), BalanceCents = 980_00 });
        Assert.Null((await AccountAsync(at.Id)).OffSince);

        // Then it is in, on its own day, and the bank's balance is what it was.
        Bank(2, 20, -20_00, "Pharmacy");
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 935_00);
        var page = $"/prospera/bank-feeds/accounts/{at.Id}";
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        // It could still settle by itself: not until it has been so for three days, whatever is posted.
        for (var fetch = 1; fetch <= 3; fetch++)
        {
            await NextDayAsync();
            var off = await AccountAsync(at.Id);
            Assert.Equal((935_00, 915_00, fetch, Day(2026, 12, 19 + fetch)), (off.BankBalanceCents, off.HereCents, off.OffCount, off.ClosingOn));
            await RefusedAsync(browser, page, 935_00, 915_00);
        }

        await NextDayAsync();
        Assert.Equal(980_00, (await OursAsync()).OpeningBalanceCents);
        var old = await browser.ReadPageAsync(page);
        using (var taken = await browser.SendAsync(Pages.FormRequest(old, page + "/take-balance"), Ct)) Assert.Equal(HttpStatusCode.Redirect, taken.StatusCode);

        var ours = await OursAsync();
        Assert.Equal((1_000_00, Day(2026, 12, 12), 935_00), (ours.OpeningBalanceCents, ours.OpeningDate, ours.BalanceCents));
        Assert.Null((await AccountAsync(at.Id)).OffSince);
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        Assert.Contains("Opening balance", await browser.ReadPageAsync($"/prospera/changes?record_id={everyday.Id}"), StringComparison.Ordinal);
        // A second tap on the same page changes nothing.
        (await browser.SendAsync(Pages.FormRequest(old, page + "/take-balance"), Ct)).Dispose();
        Assert.Equal(1_000_00, (await OursAsync()).OpeningBalanceCents);

        // One that the bank has in its balance and never lists stays in sight. It is counted from the correction on.
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 930_00);
        await NextDayAsync();
        Assert.Equal(1, (await AccountAsync(at.Id)).OffCount);
        await RefusedAsync(browser, page, 930_00, 935_00);

        // While what they differ by changes, it is payments on their way, however many days it goes on.
        for (var day = 1; day <= 5; day++)
        {
            first.Accounts["acc-1"] = ("Everyday Example", "00114321", 930_00 - (day * 1_00));
            await NextDayAsync();
            await RefusedAsync(browser, page, 930_00 - (day * 1_00), 935_00);
        }

        Assert.Equal((6, 1), ((await AccountAsync(at.Id)).OffCount, (await AccountAsync(at.Id)).SameCount));
        Assert.Contains("changes from day to day", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        for (var i = 0; i < 3; i++) await NextDayAsync();
        Assert.Contains("/take-balance", await browser.ReadPageAsync(page), StringComparison.Ordinal);

        // A statement that agrees says that the opening is right, however long they differ.
        var address = $"/prospera/v1/accounts/{everyday.Id}/reconciliation";
        var open = await home.PostAsync<Reconciliation>(address, new StartReconciliationRequest { StatementDate = Day(2026, 12, 20), ClosingCents = 935_00 });
        var lines = (await home.GetAsync<AccountReconciliation>(address)).Lines.Select(l => l.TransactionId);
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { lines } });
        await home.PostAsync<FinishReconciliationResponse>($"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest { Version = (await home.GetAsync<AccountReconciliation>(address)).Open.Version });
        await RefusedAsync(browser, page, 925_00, 935_00);
        Assert.Contains("agrees, so what the account opened with isn’t what is out", WebUtility.HtmlDecode(await browser.ReadPageAsync(page)), StringComparison.Ordinal);
    }

    /// <summary>A payment that couldn't be read is still missing once no fetch goes back to its day, and its amount mustn't go into the opening.</summary>
    [Fact]
    public async Task While_a_payment_that_couldnt_be_read_is_missing_the_banks_balance_isnt_taken()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        // One of $20.00, which the bank has in its balance.
        first.Unreadable.Add(new(2026, 12, 14));
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 935_00);
        first.FreshAt = clock.Now;
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        for (var i = 0; i < 6; i++) await NextDayAsync(5);

        // Every fetch begins after its day by now.
        Assert.True(await DatabaseAsync(db => db.FeedAccounts.Select(f => f.CoveredTo).SingleAsync(Ct)) > new DateOnly(2027, 1, 10));
        // The first fetch and six more, without the first answer that had nothing in it at all: that one isn't believed the first day.
        var off = await AccountAsync(at.Id);
        Assert.Equal((935_00, 955_00, 6, 6, true, true), (off.BankBalanceCents, off.HereCents, off.OffCount, off.SameCount, off.HasUnread, off.CanTakeBalance));
        var page = $"/prospera/bank-feeds/accounts/{at.Id}";
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        await RefusedAsync(browser, page, 935_00, 955_00);
        Assert.Contains("couldn’t be read", WebUtility.HtmlDecode(await browser.ReadPageAsync(page)), StringComparison.Ordinal);

        // A correction by hand that doesn't make them agree changes nothing of that.
        using (var corrected = await browser.SendFormAsync($"/prospera/accounts/{everyday.Id}", $"/prospera/accounts/{everyday.Id}/balance", ("balance_cents", "950.00"))) Assert.Equal(HttpStatusCode.Redirect, corrected.StatusCode);
        await NextDayAsync();
        off = await AccountAsync(at.Id);
        Assert.Equal((950_00, 1, true), (off.HereCents, off.OffCount, off.HasUnread));

        // Once they agree nothing of it is missing.
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 950_00);
        await NextDayAsync();
        off = await AccountAsync(at.Id);
        Assert.Equal((null, false), (off.OffSince, off.HasUnread));
    }

    private Task<Account> OursAsync() => home.GetAsync<Account>($"/prospera/v1/accounts/{everyday.Id}");

    /// <summary>Some days later the bank gives a balance as of then, and is asked again.</summary>
    private async Task NextDayAsync(int days = 1)
    {
        clock.Now = clock.Now.AddDays(days);
        first.FreshAt = clock.Now;
        await host.Services.FetchAgainAsync(Ct);
    }

    /// <summary>The bank's balance can't be taken for the account's: neither on the page, nor by a post made by hand.</summary>
    private async Task RefusedAsync(HttpClient browser, string page, long bank, long here)
    {
        Assert.DoesNotContain("/take-balance", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        var (before, token) = (await OursAsync(), System.Text.RegularExpressions.Regex.Match(await browser.ReadPageAsync("/prospera/accounts/add"), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value);
        using var posted = await browser.PostAsync(page + "/take-balance", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["version"] = $"{before.Version}", ["bank_cents"] = $"{bank}", ["here_cents"] = $"{here}",
        }), Ct);
        Assert.Contains("can’t be used now", WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Equal(before.OpeningBalanceCents, (await OursAsync()).OpeningBalanceCents);
    }

    [Fact]
    public async Task An_account_moves_to_another_company_with_one_tap_and_nothing_twice_or_missed()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        // The other company has the same account with its own ids and words, and what came since.
        clock.Now = clock.Now.AddDays(3);
        second.Accounts["other-9"] = ("Example everyday", "00114321", 1_000_00);
        second.Settled["other-9"] = [new("z-1", new(2026, 12, 12), 45_00, false, "GROCER 12 CARD"), new("z-2", new(2026, 12, 14), 9_50, false, "CAFE"), new("z-3", new(2026, 12, 21), 5_00, false, "Bus")];
        await home.PostAsync<BankFeed>(Feeds, Connect(second));
        await host.Services.FetchDueAsync(Ct);

        var there = (await ListAsync()).Feeds[1].Banks[0].Accounts[0];
        Assert.Equal((everyday.Id, true), (there.SuggestedAccountId, there.IsCarriedOn));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var action = $"/prospera/bank-feeds/accounts/{there.Id}/match";
        using var tapped = await browser.SendFormAsync("/prospera/bank-feeds", action);
        Assert.Equal(HttpStatusCode.Redirect, tapped.StatusCode);
        Assert.Equal(BankFeedAccountState.LeftOut, (await AccountAsync(at.Id)).State);
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(there.Id));

        Assert.Equal([-5_00, -9_50, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));
        // From then on by itself, and only through the new one.
        clock.Now = clock.Now.AddDays(1);
        second.Settled["other-9"].Add(new("z-4", new(2026, 12, 23), 6_00, false, "Kiosk"));
        Bank(9, 23, -6_00, "Kiosk");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(4, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task New_ids_for_the_bank_after_its_approval_ended_carry_on_from_where_it_was()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        first.ConsentIsOver = true;
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(BankFeedTrouble.ApprovalNeeded, (await ListAsync()).Feeds[0].Banks[0].Trouble);

        // Thirty days later somebody says yes again, and it is another bank there with another account.
        clock.Now = clock.Now.AddDays(30);
        var payments = first.Settled["acc-1"];
        (first.ConsentIsOver, first.Consent) = (false, "consent-2");
        first.Accounts.Clear();
        first.Accounts["acc-2"] = ("Everyday Example", "00114321", 1_000_00);
        first.Settled["acc-2"] = [.. payments.Select(p => p with { Id = "new-" + p.Id }), new("new-3", new(2026, 12, 27), 8_00, false, "Bakery"), new("new-4", new(2027, 1, 15), 9_00, false, "Bus")];
        await host.Services.FetchAgainAsync(Ct);

        var there = (await ListAsync()).Feeds[0].Banks.SelectMany(b => b.Accounts).Single(a => a.State == BankFeedAccountState.New);
        Assert.Equal((everyday.Id, true), (there.SuggestedAccountId, there.IsCarriedOn));
        Assert.True(new DateOnly(there.FetchFrom.Year, there.FetchFrom.Month, there.FetchFrom.Day) <= new DateOnly(2026, 12, 20));
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{there.Id}:match", new MatchBankFeedAccountRequest { Version = there.Version, AccountId = everyday.Id });
        await host.Services.FetchDueAsync(Ct);
        await ConfirmAsync(await WaitingAsync(there.Id));

        Assert.Equal([-9_00, -8_00, -9_50, -45_00], (await home.TransactionsAsync(everyday)).Select(t => t.AmountCents));
    }

    [Fact]
    public async Task An_account_that_is_new_here_opens_with_what_its_first_fetch_says()
    {
        first.Accounts["acc-1"] = ("Holiday savings", "00116666", 500_00);
        first.Settled["acc-1"] = [new("p-1", new(2026, 12, 12), 100_00, true, "Transfer in")];
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await host.Services.FetchDueAsync(Ct);
        var at = Assert.Single(Assert.Single((await ListAsync()).Feeds[0].Banks).Accounts);
        Assert.Equal("", at.SuggestedAccountId);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);

        using var added = await browser.SendFormAsync($"/prospera/bank-feeds/accounts/{at.Id}/new", $"/prospera/bank-feeds/accounts/{at.Id}/new",
            ("name", "Holiday savings"), ("kind", "Savings"), ("last_four", "6666"), ("owners", home.Alex.Id), ("fetch_from", "2026-11-01"));
        Assert.True(added.StatusCode == HttpStatusCode.Redirect, await added.ReadHtmlAsync());
        await host.Services.FetchDueAsync(Ct);
        var preview = await WaitingAsync(at.Id);
        Assert.Equal(400_00, preview.SuggestedOpening.BalanceCents);
        Assert.True(preview.SuggestedOpeningFits);
        await ConfirmAsync(preview, preview.SuggestedOpening);

        Assert.Equal(500_00, (await home.AccountAsync((await AccountAsync(at.Id)).AccountId)).BalanceCents);
    }

    [Fact]
    public async Task Removing_a_connection_keeps_its_payments_and_deletes_the_key_and_what_waited()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        first.Fails = null;
        var feed = (await ListAsync()).Feeds[0];

        (await home.DeleteRawAsync($"{Feeds}/{feed.Id}")).EnsureSuccessStatusCode();

        Assert.Empty((await ListAsync()).Feeds);
        Assert.Single(await home.TransactionsAsync(everyday));
        Assert.Equal(0, await DatabaseAsync(async db => await db.FeedConnections.CountAsync(Ct) + await db.FeedTurns.CountAsync(Ct) + await db.FeedAccounts.CountAsync(Ct) + await db.Imports.CountAsync(i => i.State == ImportState.Draft, Ct)));
        Assert.Equal(["deleted", "matched", "created"], (await home.ChangesAsync(feed.Id)).Select(c => c.Action));

        // Connected again, what is here is known.
        at = await MatchedAsync();
        Assert.Equal(0, (await WaitingAsync(at.Id)).Counts.NewRows);
    }

    [Fact]
    public async Task A_key_that_cannot_be_opened_any_more_is_asked_for_and_everything_else_stays()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        await DatabaseAsync(db => db.FeedConnections.ExecuteUpdateAsync(set => set.SetProperty(c => c.Secret, new byte[] { 1, 2, 3 }), Ct));
        await host.Services.FetchAgainAsync(Ct);

        var feed = (await ListAsync()).Feeds[0];
        Assert.Equal(BankFeedTrouble.KeyLost, feed.Trouble);
        await home.PostRawAsync($"{Feeds}/{feed.Id}:fetch", new FetchBankFeedRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var form = $"/prospera/bank-feeds/{feed.Id}/key";
        using var refused = await browser.SendFormAsync(form, form, ("customer", "7"), ("token", "mistyped-secret"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.DoesNotContain("mistyped-secret", await refused.ReadHtmlAsync(), StringComparison.Ordinal);
        using var typed = await browser.SendFormAsync(form, form, ("customer", "7"), ("token", StandInProvider.Token));
        Assert.Equal(HttpStatusCode.Redirect, typed.StatusCode);

        Bank(2, 18, -1_00, "Kiosk");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal(BankFeedTrouble.Unspecified, (await ListAsync()).Feeds[0].Trouble);
        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
    }

    [Fact]
    public async Task What_a_feed_wants_of_somebody_is_said_without_the_connections_name()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await home.PostAsync<BankFeed>(Feeds, Connect(first, name: "Private name"));
        await host.Services.FetchDueAsync(Ct);
        await MatchAsync(everyday);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var list = await browser.ReadPageAsync("/prospera/attention");
        Assert.Contains("Payments fetched for Everyday wait for you", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Private name", list, StringComparison.Ordinal);
        // It isn't one of the files that wait.
        Assert.DoesNotContain("Private name", await browser.ReadPageAsync("/prospera/import"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_real_companies_are_offered_with_what_to_know_first_and_a_key_of_another_shape_goes_nowhere()
    {
        using var api = await CreateAsync(fixture);
        var providers = (await api.GetAsync<ListFeedProvidersResponse>("/prospera/v1/bank-feed-providers")).Providers;
        Assert.Equal(["banksync", "redbark"], providers.Select(p => p.Id));
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        foreach (var provider in providers)
        {
            var page = await browser.ReadPageAsync($"/prospera/bank-feeds/add?provider={provider.Id}");
            Assert.All(provider.Before, b => Assert.Contains(b, page, StringComparison.Ordinal));
            Assert.All(provider.Links, l => Assert.Contains($"href=\"{l.Address}\"", page, StringComparison.Ordinal));
            await api.PostRawAsync(Feeds, new CreateBankFeedRequest { Provider = provider.Id, Values = { ["api_key"] = "not a key" } }).AssertRefusedAsync(StatusCode.InvalidArgument);
        }
    }

    [Fact, Setting("prospera.suggest_categories")]
    public async Task The_kind_a_bank_feed_gives_is_only_suggested_and_only_where_nothing_else_sorts_the_payment()
    {
        first.Settled["acc-1"] =
        [
            Of(1, -45_00, "Grocer 12", "FOOD_AND_DRINK_GROCERIES"), Of(2, -9_50, "Cafe", "FOOD_AND_DRINK_COFFEE"), Of(3, -20_00, "Something", "Uncategorized"), Of(4, 45_00, "Grocer 12 back", "Groceries"),
        ];
        var at = await MatchedAsync();
        await ConfirmAsync(await WaitingAsync(at.Id));
        var categories = (await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories;
        var (groceries, eating) = (categories.Single(c => c.Name == "Groceries").Id, categories.Single(c => c.Name == "Eating out").Id);

        Assert.Equal((groceries, eating, "", ""), await SuggestedAsync());
        Assert.All(await home.TransactionsAsync(everyday), t => Assert.Equal("", t.CategoryId));

        // Accepting it is choosing it: a person's, that no rule replaces.
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync($"/prospera/transactions?account_id={everyday.Id}");
        Assert.Contains("Put Cafe in Eating out", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Put Something in", page, StringComparison.Ordinal);
        var grocer = await RowAsync("Grocer 12");
        using var pressed = await browser.SendAsync(Pages.FormRequest(page, $"/prospera/transactions/{grocer.Id}/categorise", ("category_id", groceries)), Ct);
        grocer = await RowAsync("Grocer 12");
        Assert.Equal((groceries, "", false, false), (grocer.CategoryId, grocer.SuggestedCategoryId, grocer.CategorisedByRule, grocer.CategorisedByBank));

        // A rule that would sort it comes first, before it has been run over what is here. The next fetch may call a payment something else.
        await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = "Cafe", CategoryId = groceries });
        first.Settled["acc-1"][2] = Of(3, -20_00, "Something", "TRANSPORTATION_TOLLS");
        await host.Services.FetchAgainAsync(Ct);
        Assert.Equal("", (await AccountAsync(at.Id)).WaitingImportId);
        Assert.Equal(("", "", categories.Single(c => c.Name == "Tolls").Id, ""), await SuggestedAsync());

        await using var without = fixture.OnNewDatabase(now: clock, feeds: [first], chosen: ("Prospera:SuggestCategories", "false"));
        using var theirs = await CreateAsync(fixture, without);
        var account = await theirs.AddAsync();
        await theirs.PostAsync<BankFeed>(Feeds, Connect(first));
        await without.Services.FetchDueAsync(Ct);
        var other = (await theirs.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Banks[0].Accounts[0];
        await theirs.PostAsync<BankFeedAccount>($"{Accounts}/{other.Id}:match", new MatchBankFeedAccountRequest { Version = other.Version, AccountId = account.Id });
        await without.Services.FetchDueAsync(Ct);
        var waits = (await theirs.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Banks[0].Accounts[0].WaitingImportId;
        var preview = await theirs.GetAsync<ImportPreview>($"/prospera/v1/imports/{waits}/preview");
        await theirs.PostAsync<Import>($"/prospera/v1/imports/{waits}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
        var rows = await theirs.TransactionsAsync(account);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, t => Assert.Equal("", t.SuggestedCategoryId));

        static StandInPayment Of(int number, long cents, string words, string kind) => new($"p-{number}", new(2026, 12, 10 + number), Math.Abs(cents), cents > 0, words, kind);
        async Task<Transaction> RowAsync(string words) => Assert.Single(await home.TransactionsAsync(everyday), t => t.Description == words);
        async Task<(string, string, string, string)> SuggestedAsync() =>
            ((await RowAsync("Grocer 12")).SuggestedCategoryId, (await RowAsync("Cafe")).SuggestedCategoryId, (await RowAsync("Something")).SuggestedCategoryId, (await RowAsync("Grocer 12 back")).SuggestedCategoryId);
    }

    [Fact, Setting("prospera.feeds_at")]
    public async Task The_next_fetch_is_at_the_time_the_home_chose()
    {
        await using var early = fixture.OnNewDatabase(now: clock, feeds: [first], chosen: ("Prospera:FeedsAt", "05:30"), feedsGoByIt: true);
        using var other = await CreateAsync(fixture, early);
        await other.PostAsync<BankFeed>(Feeds, Connect(first));
        await RoundAsync();

        var next = (await other.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].NextAt.ToDateTimeOffset();
        var there = TimeZoneInfo.ConvertTime(next, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).TimeOfDay;
        Assert.InRange(there, new(5, 30, 0), new(5, 51, 0));

        // Booked by the time there was before: the page has the new one at once, and the next round books it.
        await BookAsync(next.AddHours(3), 0);
        Assert.Equal(next, await SaidAsync());
        await RoundAsync();
        Assert.Equal(next, await StoredAsync());

        // Not one that waits after a round without an answer.
        await BookAsync(next.AddHours(3), 1);
        await RoundAsync();
        Assert.Equal((next.AddHours(3), next.AddHours(3)), (await SaidAsync(), await StoredAsync()));

        // Nor a paused one.
        await BookAsync(next.AddHours(3), 0);
        await other.PostAsync<BankFeed>($"{Feeds}/{(await other.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Id}:pause", new PauseBankFeedRequest { IsPaused = true });
        await RoundAsync();
        Assert.Equal(next.AddHours(3), await StoredAsync());

        // By the test's clock, as the page is.
        Task<int> RoundAsync() => FeedWorker.RoundAsync(early.Services.GetRequiredService<IServiceScopeFactory>(), ActivatorUtilities.CreateInstance<FeedRounds>(early.Services, (TimeProvider)clock), Ct);
        async Task<DateTimeOffset> SaidAsync() => (await other.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].NextAt.ToDateTimeOffset();
        Task<DateTimeOffset> StoredAsync() => fixture.WithDatabaseAsync(db => db.FeedTurns.Select(t => t.DueAt).SingleAsync(Ct), early);
        Task<int> BookAsync(DateTimeOffset due, int failures) => fixture.WithDatabaseAsync(db => db.FeedTurns.ExecuteUpdateAsync(set => set.SetProperty(t => t.DueAt, due).SetProperty(t => t.Failures, failures), Ct), early);
    }

    [Fact]
    public async Task Nobody_without_the_role_gets_to_any_of_it()
    {
        using var child = await fixture.ApiClientAsync(host, ProsperaFixture.Child, ProsperaFixture.NewSubject("child"));
        using var nobody = await fixture.ApiClientAsync(host, null, "");
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await host.Services.FetchDueAsync(Ct);
        var feed = (await ListAsync()).Feeds[0];
        var at = feed.Banks[0].Accounts[0].Id;
        // To a child the whole part isn't there (Foyer's PartGate), and what exists reads as what doesn't.
        var none = Guid.CreateVersion7();
        foreach (var address in (string[])[Feeds, "/prospera/v1/bank-feed-providers", $"{Accounts}/{at}", $"{Accounts}/{none}", "/prospera/v1/no-such-address"])
        {
            using var toChild = await child.GetAsync(address, Ct);
            Assert.Equal((HttpStatusCode.NotFound, ""), (toChild.StatusCode, await toChild.Content.ReadAsStringAsync(Ct)));
            if (!address.EndsWith("no-such-address", StringComparison.Ordinal)) Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(address, Ct)).StatusCode);
        }

        foreach (var (address, body) in ((string, IMessage)[])[(Feeds, Connect(first)), ($"{Feeds}/{feed.Id}:setKey", new SetBankFeedKeyRequest()), ($"{Feeds}/{feed.Id}:pause", new PauseBankFeedRequest { IsPaused = true }), ($"{Feeds}/{feed.Id}:fetch", new FetchBankFeedRequest()),
            ($"{Accounts}/{at}:match", new MatchBankFeedAccountRequest()), ($"{Accounts}/{at}:answerSigns", new AnswerBankFeedSignsRequest()), ($"{Accounts}/{at}:separate", new SeparateBankFeedPaymentRequest()), ($"{Accounts}/{at}:restart", new RestartBankFeedAccountRequest()), ($"{Accounts}/{at}:bringBack", new BringBackLeftOutRequest())])
        {
            Assert.Equal(HttpStatusCode.NotFound, (await child.CallRawAsync(HttpMethod.Post, address, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.CallRawAsync(HttpMethod.Post, address, body)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await child.CallRawAsync(HttpMethod.Delete, $"{Feeds}/{feed.Id}")).StatusCode);
        Assert.False((await ListAsync()).Feeds[0].IsPaused);
        using var browser = host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });
        foreach (var page in (string[])["/prospera/bank-feeds", "/prospera/bank-feeds/add", $"/prospera/bank-feeds/{feed.Id}/key", $"/prospera/bank-feeds/{feed.Id}/remove", $"/prospera/bank-feeds/accounts/{at}", $"/prospera/bank-feeds/accounts/{at}/match", $"/prospera/bank-feeds/accounts/{at}/new"])
        {
            Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync(page, Ct)).StatusCode);
        }
    }

    private static CreateBankFeedRequest Connect(StandInProvider provider, string token = StandInProvider.Token, string name = "") =>
        new() { Provider = provider.Info.Id, Name = name, Values = { ["customer"] = "7", ["token"] = token } };

    /// <summary>A payment at the first company's bank, in December 2026. The balance there follows it.</summary>
    private void Bank(int number, int day, long cents, string words)
    {
        first.Settled["acc-1"].Add(new($"p-{number}", new(2026, 12, day), Math.Abs(cents), cents > 0, words));
        var (name, digits, balance) = first.Accounts["acc-1"];
        first.Accounts["acc-1"] = (name, digits, balance + cents);
    }

    /// <summary>Connects to the first company, matches its account and fetches it for the first time.</summary>
    private async Task<BankFeedAccount> MatchedAsync(Account? to = null)
    {
        await home.PostAsync<BankFeed>(Feeds, Connect(first));
        await host.Services.FetchDueAsync(Ct);
        return await MatchAsync(to ?? everyday);
    }

    private async Task<BankFeedAccount> MatchAsync(Account to)
    {
        var at = (await ListAsync()).Feeds[0].Banks[0].Accounts[0];
        await home.PostAsync<BankFeedAccount>($"{Accounts}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = to.Id });
        await host.Services.FetchDueAsync(Ct);
        return await AccountAsync(at.Id);
    }

    private Task<GetBankFeedAccountResponse> DetailsAsync(string id) => home.GetAsync<GetBankFeedAccountResponse>($"{Accounts}/{id}");

    /// <summary>Deletes the one payment here with these words.</summary>
    private async Task DeleteAsync(string words) =>
        (await home.DeleteRawAsync($"/prospera/v1/transactions/{(await home.TransactionsAsync(everyday)).Single(t => t.Description == words).Id}")).EnsureSuccessStatusCode();

    private Task<ListBankFeedsResponse> ListAsync() => home.GetAsync<ListBankFeedsResponse>(Feeds);

    private async Task<BankFeedAccount> AccountAsync(string id) => (await ListAsync()).Feeds.SelectMany(f => f.Banks).SelectMany(b => b.Accounts).Single(a => a.Id == id);

    private async Task<ImportPreview> WaitingAsync(string id) => await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{(await AccountAsync(id)).WaitingImportId}/preview");

    /// <summary>Saves it as it is ticked to begin with.</summary>
    private Task<Import> ConfirmAsync(ImportPreview preview, OpeningBalance? opening = null) =>
        home.PostAsync<Import>($"/prospera/v1/imports/{preview.Import.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken, NewOpening = opening });

    private StartImportRequest FileOf(params string[] rows) =>
        new() { AccountId = everyday.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n" + string.Concat(rows.Select(r => r + "\n"))) };

    private async Task FileAsync(params string[] rows)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", FileOf(rows));
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    private Task<T> DatabaseAsync<T>(Func<ProsperaDbContext, Task<T>> work) => fixture.WithDatabaseAsync(work, host);
}
