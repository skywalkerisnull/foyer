using System.Net;
using Foyer.Tests;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.UnitTests.Feeds;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Payments that a bank hasn't settled, from an invented company to the pages. It is 20 December 2026 to begin with. Every name, number and amount is invented.</summary>
public sealed class PendingPaymentsTests : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const string Feeds = "/prospera/v1/bank-feeds", Matched = "/prospera/v1/bank-feed-accounts", Address = "/prospera/v1/pending-payments";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ProsperaFixture fixture;
    private readonly StandInProvider bank = new();
    private readonly SetClock clock = new("2026-12-20T02:00:00Z");
    private readonly ProsperaFactory host;
    private readonly string subject = ProsperaFixture.NewSubject();
    private Household home = null!;
    private Account everyday = null!;

    public PendingPaymentsTests(ProsperaFixture fixture)
    {
        this.fixture = fixture;
        host = fixture.OnNewDatabase(now: clock, feeds: [bank], feedsGoByIt: true);
    }

    public async ValueTask InitializeAsync()
    {
        home = await CreateAsync(fixture, host, subject);
        everyday = await AddEverydayAsync(home);
        bank.Accounts["acc-1"] = ("Everyday Example", "00114321", 1_000_00);
        bank.Settled["acc-1"] = [];
        bank.Pending["acc-1"] = [];
        Settled(1, 12, -45_00, "Grocer 12");
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        await host.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task They_are_shown_with_a_second_balance_and_are_in_nothing_else(bool comesAlong)
    {
        bank.PendingComesAlong = comesAlong;
        await ReadyAsync();
        var worth = await home.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");
        bank.Pending["acc-1"] = [Pending(9, 21, -20_00, "Invented Fuel")];
        await NextDayAsync();

        var its = Assert.Single(await ListAsync());
        Assert.Equal((everyday.Id, PendingDoubt.Unspecified, 935_00, 0, true), (its.AccountId, its.Doubt, its.AfterPendingCents, its.TwiceCents, its.IsWayKnown));
        Assert.Equal((-20_00, "Invented Fuel"), Assert.Single(its.Payments) is var only ? (only.AmountCents, only.Description) : default);
        Assert.Equal(comesAlong ? 0 : 2, bank.PendingAsked);

        Assert.Equal(955_00, (await home.AccountAsync(everyday.Id)).BalanceCents);
        Assert.Equal("Grocer 12", Assert.Single(await home.TransactionsAsync(everyday)).Description);
        Assert.Equal(worth.Household, (await home.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth")).Household);
        Assert.Single((await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports);
        Assert.Equal(1, await DatabaseAsync(db => db.FeedPending.CountAsync(Ct)));

        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        foreach (var page in (string[])["/prospera/transactions", $"/prospera/transactions?account_id={everyday.Id}", $"/prospera/accounts/{everyday.Id}"]) Assert.Contains("Invented Fuel", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        foreach (var page in (string[])["/prospera/accounts", $"/prospera/accounts/{everyday.Id}"]) Assert.Contains("$935.00 after pending", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        foreach (var page in (string[])["/prospera/transactions?text=Invented", "/prospera/transactions?from=2026-12-01", "/prospera/import"]) Assert.DoesNotContain("Invented Fuel", await browser.ReadPageAsync(page), StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains("Invented", StringComparison.Ordinal));

        // A quiet day: nothing new, and it stays.
        await NextDayAsync();
        Assert.Equal((PendingDoubt.Unspecified, 935_00), Assert.Single(await ListAsync()) is var quiet ? (quiet.Doubt, quiet.AfterPendingCents) : default);

        // It settles under another id: the next answer hasn't got it, and it is counted once.
        bank.Pending["acc-1"] = [];
        Settled(2, 22, -20_00, "Invented Fuel 0423");
        await NextDayAsync();
        Assert.Empty(await ListAsync());
        Assert.Equal(935_00, (await home.AccountAsync(everyday.Id)).BalanceCents);
        var none = await browser.ReadPageAsync($"/prospera/accounts/{everyday.Id}");
        Assert.DoesNotContain("data-pending", none, StringComparison.Ordinal);
        Assert.DoesNotContain("after pending", none, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FeedTroubleOf.NotUnderstood)]
    [InlineData(FeedTroubleOf.TryLater)]
    [InlineData(FeedTroubleOf.Partial)]
    public async Task A_list_that_cannot_be_read_leaves_the_one_before_and_does_nothing_to_the_settled_payments(FeedTroubleOf what)
    {
        bank.Pending["acc-1"] = [Pending(9, 20, -20_00, "Invented Fuel")];
        await ReadyAsync();
        await NextDayAsync();
        var before = Assert.Single(await ListAsync());

        bank.PendingFails = what switch { FeedTroubleOf.NotUnderstood => Server.Feeds.FeedTrouble.NotUnderstood, FeedTroubleOf.TryLater => Server.Feeds.FeedTrouble.TryLater, _ => null };
        bank.PendingIsPartial = what == FeedTroubleOf.Partial;
        bank.Pending["acc-1"] = [Pending(10, 21, -5_00, "Half of it")];
        Settled(2, 21, -30_00, "Hardware");
        await NextDayAsync();

        Assert.Equal(2, (await home.TransactionsAsync(everyday)).Count);
        var feed = Assert.Single((await home.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds);
        Assert.Equal((BankFeedTrouble.Unspecified, BankFeedTrouble.Unspecified, 0), (feed.Trouble, feed.Banks[0].Accounts[0].Trouble, await DatabaseAsync(db => db.FeedTurns.Select(t => t.Failures).SingleAsync(Ct))));
        var its = Assert.Single(await ListAsync());
        Assert.Equal((before.ReadAt, PendingDoubt.Behind, false), (its.ReadAt, its.Doubt, its.HasAfterPendingCents));
        Assert.Equal("Invented Fuel", Assert.Single(its.Payments).Description);

        // Nobody reads it again, and it grows old.
        clock.Now = clock.Now.AddDays(1);
        its = Assert.Single(await ListAsync());
        Assert.Equal((PendingDoubt.Old, 0), (its.Doubt, its.Payments.Count));
    }

    [Fact]
    public async Task There_is_no_second_balance_while_a_fetch_waits_and_what_was_typed_in_may_count_twice()
    {
        bank.Pending["acc-1"] = [Pending(9, 19, -20_00, "Invented Fuel")];
        await home.PostAsync<BankFeed>(Feeds, new CreateBankFeedRequest { Provider = StandInProvider.Id, Values = { ["customer"] = "7", ["token"] = StandInProvider.Token } });
        await host.Services.FetchDueAsync(Ct);
        await MatchAsync(everyday);
        Assert.Equal((PendingDoubt.Waits, false), Assert.Single(await ListAsync()) is var waiting ? (waiting.Doubt, waiting.HasAfterPendingCents) : default);

        await ConfirmAsync();
        Assert.Equal(935_00, Assert.Single(await ListAsync()).AfterPendingCents);
        await home.PostAsync<Transaction>("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = everyday.Id, Date = Day(2026, 12, 19), AmountCents = -20_00, Description = "Fuel for the trip" });
        var its = Assert.Single(await ListAsync());
        Assert.Equal((915_00, 20_00), (its.AfterPendingCents, its.TwiceCents));

        // Somebody went on without a payment that couldn't be read, which our balance lacks.
        await DatabaseAsync(db => db.FeedAccounts.ExecuteUpdateAsync(set => set.SetProperty(f => f.UnreadAccepted, new[] { "invented" }), Ct));
        its = Assert.Single(await ListAsync());
        Assert.Equal((PendingDoubt.NotWhole, false), (its.Doubt, its.HasAfterPendingCents));
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("removed")]
    [InlineData("another account")]
    [InlineData("taken out")]
    public async Task They_are_gone_at_once_when_the_account_is_let_go(string how)
    {
        bank.Pending["acc-1"] = [Pending(9, 20, -20_00, "Invented Fuel")];
        await ReadyAsync();
        await NextDayAsync();
        Assert.Single(await ListAsync());
        var feed = Assert.Single((await home.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds);
        var at = feed.Banks[0].Accounts[0];
        if (how == "paused") await home.PostAsync<BankFeed>($"{Feeds}/{feed.Id}:pause", new PauseBankFeedRequest { IsPaused = true });
        if (how == "removed") (await home.DeleteRawAsync($"{Feeds}/{feed.Id}")).EnsureSuccessStatusCode();
        if (how == "another account") await home.PostAsync<BankFeedAccount>($"{Matched}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = (await home.AddAsync()).Id });
        if (how == "taken out") await home.RemoveImportAsync(Assert.Single((await home.GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports));

        Assert.Empty(await ListAsync());
        Assert.Equal((0, 0), await DatabaseAsync(async db => (await db.FeedPending.CountAsync(Ct), await db.FeedAccounts.CountAsync(f => f.PendingReadAt != null, Ct))));
    }

    [Fact]
    public async Task A_bank_that_counts_them_differs_by_just_them_and_nobody_is_told_or_offered_anything()
    {
        await ReadyAsync();
        bank.Pending["acc-1"] = [Pending(9, 20, -20_00, "Invented Fuel")];
        var (name, number, balance) = bank.Accounts["acc-1"];
        bank.Accounts["acc-1"] = (name, number, balance - 20_00);
        for (var day = 0; day < 4; day++) await NextDayAsync();

        var at = await FeedAccountAsync();
        Assert.Equal((-20_00, false, true), (at.PendingCents, at.CanTakeBalance, at.OffCount >= 3));
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Contains("$20.00 is pending, which is just what they differ by", await browser.ReadPageAsync($"/prospera/bank-feeds/accounts/{at.Id}"), StringComparison.Ordinal);
        Assert.DoesNotContain("differs from its bank", WebUtility.HtmlDecode(await browser.ReadPageAsync(Server.Web.AttentionEndpoints.Page)), StringComparison.Ordinal);

        // Not exact, and all is as it was.
        bank.Pending["acc-1"] = [Pending(9, 20, -19_99, "Invented Fuel")];
        await NextDayAsync();
        at = await FeedAccountAsync();
        Assert.Equal((false, true), (at.HasPendingCents, at.CanTakeBalance));
        Assert.Contains("differs from its bank", WebUtility.HtmlDecode(await browser.ReadPageAsync(Server.Web.AttentionEndpoints.Page)), StringComparison.Ordinal);
    }

    [Fact, Setting("prospera.show_pending")]
    public async Task A_home_that_does_not_want_them_has_neither_and_they_are_not_asked_for()
    {
        var other = new StandInProvider { Pending = { ["acc-1"] = [Pending(9, 19, -20_00, "Invented Fuel")] }, Accounts = { ["acc-1"] = ("Everyday Example", "00114321", 955_00) }, Settled = { ["acc-1"] = [new("p-1", new(2026, 12, 12), 45_00, false, "Grocer 12")] } };
        await using var without = fixture.OnNewDatabase(now: clock, feeds: [other], chosen: ("Prospera:ShowPending", "false"), feedsGoByIt: true);
        using var theirs = await CreateAsync(fixture, without);
        var account = await AddEverydayAsync(theirs);
        await theirs.PostAsync<BankFeed>(Feeds, new CreateBankFeedRequest { Provider = StandInProvider.Id, Values = { ["customer"] = "7", ["token"] = StandInProvider.Token } });
        await without.Services.FetchDueAsync(Ct);
        var at = (await theirs.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Banks[0].Accounts[0];
        await theirs.PostAsync<BankFeedAccount>($"{Matched}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = account.Id });
        await without.Services.FetchDueAsync(Ct);

        Assert.NotEmpty((await theirs.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Banks[0].Accounts[0].WaitingImportId);
        Assert.Equal(0, other.PendingAsked);
        Assert.Empty((await theirs.GetAsync<ListPendingPaymentsResponse>(Address)).Accounts);
        Assert.Equal(0, await fixture.WithDatabaseAsync(db => db.FeedPending.CountAsync(Ct), without));
    }

    [Fact]
    public async Task Whoever_may_not_see_the_transactions_sees_none_of_them()
    {
        using var child = await fixture.ApiClientAsync(host, ProsperaFixture.Child, ProsperaFixture.NewSubject("child"));
        using var nobody = await fixture.ApiClientAsync(host, null, "");
        foreach (var address in (string[])[Address, "/prospera/v1/transactions"])
        {
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.Unauthorized), ((await child.GetAsync(address, Ct)).StatusCode, (await nobody.GetAsync(address, Ct)).StatusCode));
        }
    }

    /// <summary>What keeps the list from being read.</summary>
    public enum FeedTroubleOf { NotUnderstood, TryLater, Partial }

    private static StandInPayment Pending(int number, int day, long cents, string words) => new($"w-{number}", new(2026, 12, day), Math.Abs(cents), cents > 0, words);

    /// <summary>A settled payment at the bank, whose balance follows it.</summary>
    private void Settled(int number, int day, long cents, string words)
    {
        bank.Settled["acc-1"].Add(new($"p-{number}", new(2026, 12, day), Math.Abs(cents), cents > 0, words));
        var (name, digits, balance) = bank.Accounts["acc-1"];
        bank.Accounts["acc-1"] = (name, digits, balance + cents);
    }

    private static Task<Account> AddEverydayAsync(Household home)
    {
        var request = home.NewAccount(opening: 1_000_00);
        (request.Name, request.LastFour) = ("Everyday", "4321");
        return home.AddAsync(request);
    }

    /// <summary>Connected, matched, and the first fetch is in.</summary>
    private async Task ReadyAsync()
    {
        await home.PostAsync<BankFeed>(Feeds, new CreateBankFeedRequest { Provider = StandInProvider.Id, Values = { ["customer"] = "7", ["token"] = StandInProvider.Token } });
        await host.Services.FetchDueAsync(Ct);
        await MatchAsync(everyday);
        await ConfirmAsync();
    }

    private async Task MatchAsync(Account to)
    {
        var at = await FeedAccountAsync();
        await home.PostAsync<BankFeedAccount>($"{Matched}/{at.Id}:match", new MatchBankFeedAccountRequest { Version = at.Version, AccountId = to.Id });
        await host.Services.FetchDueAsync(Ct);
    }

    private async Task ConfirmAsync()
    {
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{(await FeedAccountAsync()).WaitingImportId}/preview");
        await home.PostAsync<Import>($"/prospera/v1/imports/{preview.Import.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
    }

    private async Task NextDayAsync()
    {
        clock.Now = clock.Now.AddDays(1);
        bank.FreshAt = clock.Now;
        await host.Services.FetchAgainAsync(Ct);
    }

    private async Task<BankFeedAccount> FeedAccountAsync() => (await home.GetAsync<ListBankFeedsResponse>(Feeds)).Feeds[0].Banks[0].Accounts[0];

    private async Task<IReadOnlyList<PendingAccount>> ListAsync() => (await home.GetAsync<ListPendingPaymentsResponse>(Address)).Accounts;

    private Task<T> DatabaseAsync<T>(Func<ProsperaDbContext, Task<T>> work) => fixture.WithDatabaseAsync(work, host);
}
