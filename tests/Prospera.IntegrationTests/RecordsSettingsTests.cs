using System.Net;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Imports;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// The API and the pages heed the settings of imports, accounts, shares and lists. They're said in a server's files here, on the same database as the
/// server that has none, so what the other tests share isn't changed.
/// </summary>
public sealed class RecordsSettingsTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebApplicationFactory<Program> With(WebApplicationFactory<Program> host, params (string Key, string Value)[] files) =>
        host.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in files) b.UseSetting("Prospera:" + key, value);
        });

    private static int Count(string html, string id) => Regex.Count(html, $"id=\"{id}-[0-9a-f-]+\"");

    private static StartImportRequest File(Account account, params string[] rows) =>
        new() { AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n" + string.Concat(rows.Select(r => r + "\n"))) };

    private static async Task<IReadOnlyList<ImportRowState>> PlanAsync(Household home, Account account, string row)
    {
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", File(account, row));
        return [.. (await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview")).Rows.Select(r => r.State)];
    }

    [Fact, Setting("prospera.duplicate_days")]
    public async Task The_same_amount_is_asked_about_as_far_apart_as_the_home_says()
    {
        await using var wide = With(fixture.Factory, ("DuplicateDays", "6"));
        using var usual = await CreateAsync(fixture);
        using var home = await CreateAsync(fixture, wide);
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 3), -12_00, "Cinema");

        // The one here is further from the file's only day than a plan usually reads.
        Assert.Equal([ImportRowState.PossibleDuplicate], await PlanAsync(home, account, "09/02/2026,-12.00,Lunch"));
        Assert.Equal([ImportRowState.New], await PlanAsync(home, account, "10/02/2026,-12.00,Lunch"));
        Assert.Equal([ImportRowState.New], await PlanAsync(usual, account, "09/02/2026,-12.00,Lunch"));
    }

    [Fact, Setting("prospera.import_size"), Setting("prospera.import_rows"), Setting("prospera.drafts_kept")]
    public async Task A_file_is_refused_by_the_size_that_is_set_and_the_page_says_it()
    {
        await using var host = With(fixture.Factory, ("ImportSize", $"{1 << 20}"), ("ImportRows", "1000"), ("DraftsKept", "48"));
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var large = File(account, "03/02/2026,-1.00," + new string('x', 1 << 20));

        var refused = await home.PostRawAsync("/prospera/v1/imports", large).AssertRefusedAsync(StatusCode.InvalidArgument);
        Assert.Contains("larger than 1 MB", refused.ToString(), StringComparison.Ordinal);
        await home.PostRawAsync("/prospera/v1/imports", File(account, [.. Enumerable.Repeat("03/02/2026,-1.00,Shop", 1001)])).AssertRefusedAsync(StatusCode.InvalidArgument);

        var subject = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync("/prospera/import");
        Assert.Contains("up to 1 MB and 1,000 rows each", page, StringComparison.Ordinal);
        Assert.Contains($"data-largest=\"{1 << 20}\"", page, StringComparison.Ordinal);
    }

    [Fact, Setting("prospera.drafts_kept")]
    public async Task An_uploaded_file_waits_as_long_as_is_set()
    {
        await using var host = With(fixture.Factory, ("DraftsKept", "2"));
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", File(account, "03/02/2026,-1.00,Shop"));
        await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(draft.Id)).ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAt, DateTimeOffset.UtcNow.AddHours(-3)), Ct));

        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await ImportDraftCleaner.CleanAsync(host.Services, Ct);
        Assert.Null(await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(draft.Id)).Select(i => i.Content).SingleAsync(Ct)));
    }

    [Fact, Setting("prospera.old_valuation")]
    public async Task A_value_is_old_when_the_home_says()
    {
        await using var month = With(fixture.Factory, ("OldValuation", "30"));
        using var usual = await CreateAsync(fixture);
        using var home = await CreateAsync(fixture, month);
        var request = home.NewAccount(AccountKind.Property);
        request.Source = BalanceSource.Values;
        var house = await home.AddAsync(request);
        await home.RecordAsync(house, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-45) is var on ? Day(on.Year, on.Month, on.Day) : null!, 500_000_00);

        async Task<bool> OldAsync(Household who) => (await who.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth")).Accounts.Single(a => a.AccountId == house.Id).ValueIsOld;
        Assert.Equal((true, false), (await OldAsync(home), await OldAsync(usual)));
    }

    [Fact]
    [Setting("prospera.transactions_shown"), Setting("prospera.transactions_order"), Setting("prospera.changes_shown"), Setting("prospera.changes_page"), Setting("prospera.page_most")]
    public async Task Lists_are_as_long_and_in_the_order_that_was_chosen()
    {
        await using var host = With(fixture.Factory, ("TransactionsShown", "10"), ("TransactionsOrder", "oldest"), ("ChangesShown", "10"), ("ChangesPage", "20"), ("PageMost", "300"));
        using var home = await CreateAsync(fixture, host);
        var account = await home.AddAsync();
        List<string> added = [];
        // Two on each day, so that the order within a day counts too.
        for (var i = 0; i < 24; i++) added.Add((await home.SpendAsync(account, Day(2026, 3, 1 + (i / 2)), -1_00 - i, $"Shop {i}")).Id);

        var subject = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        var page = await browser.ReadPageAsync($"/prospera/transactions?account_id={account.Id}");
        Assert.Equal(10, Count(page, "tx"));
        Assert.Contains("oldest first", page, StringComparison.Ordinal);
        Assert.Contains("Show 10 more", page, StringComparison.Ordinal);
        Assert.Contains($"tx-{added[0]}", page, StringComparison.Ordinal);
        Assert.Equal(20, Count(await browser.ReadPageAsync($"/prospera/transactions?account_id={account.Id}&show=20"), "tx"));
        Assert.Equal(10, Count(await browser.ReadPageAsync("/prospera/changes"), "change"));

        // Every page of the API's, the oldest first, is the newest first backwards.
        async Task<List<string>> AllAsync(string more)
        {
            var (ids, token) = (new List<string>(), "");
            do
            {
                var read = await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&page_size=7{more}&page_token={Uri.EscapeDataString(token)}");
                ids.AddRange(read.Transactions.Select(t => t.Id));
                token = read.NextPageToken;
            }
            while (token.Length > 0);
            return ids;
        }

        var newest = await AllAsync("");
        Assert.Equal(24, newest.Count);
        Assert.Equal(newest.AsEnumerable().Reverse(), await AllAsync("&oldest_first=true"));

        // Whoever asks the API without a number still gets its own, and never more than the most.
        Assert.Equal(24, (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}")).Transactions.Count);
        using var refused = await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/transactions?page_size=301");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(20, (await home.GetAsync<ListChangesResponse>("/prospera/v1/changes")).Changes.Count);
    }

    [Fact, Setting("prospera.rules_shown"), Setting("prospera.import_rows_shown")]
    public async Task Rules_and_a_files_rows_are_shown_as_many_at_a_time_as_was_chosen()
    {
        await using var host = With(fixture.Factory, ("RulesShown", "10"), ("ImportRowsShown", "10"));
        using var home = await CreateAsync(fixture, host);
        var (account, category) = (await home.AddAsync(), await home.AddCategoryAsync());
        for (var i = 0; i < 12; i++) await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = $"Shop {i}", CategoryId = category.Id, AccountId = account.Id });
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", File(account, [.. Enumerable.Range(0, 25).Select(i => $"03/02/2026,-{i + 1}.00,Shop {i}")]));

        var subject = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);
        Assert.Equal(10, Count(await browser.ReadPageAsync(CategoryForms.Rules), "rule"));
        Assert.Contains("1 to 10 of 25", await browser.ReadPageAsync($"/prospera/import/{draft.Id}"), StringComparison.Ordinal);

        // Once it's imported too.
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        var done = await browser.ReadPageAsync($"/prospera/import/{draft.Id}");
        Assert.Contains("15 more are", done, StringComparison.Ordinal);
        Assert.Equal(10, Regex.Matches(done, @"Shop \d+").Select(m => m.Value).Distinct().Count());
    }

    [Fact, Setting("prospera.worth_range")]
    public async Task Net_worth_opens_on_the_chosen_period()
    {
        await using var host = With(fixture.Factory, ("WorthRange", "5-years"));
        using var home = await CreateAsync(fixture, host);
        await home.AddAsync(opening: 100_00);
        var subject = ProsperaFixture.NewSubject();
        await fixture.LinkAsync(subject);
        using var browser = await ProsperaFixture.PageClientAsync(host, subject);

        var worth = await browser.ReadPageAsync("/prospera/net-worth");
        Assert.Matches("href=\"/prospera/net-worth\"[^>]*aria-current=\"true\"[^>]*>5 years<", worth);
        Assert.Contains("href=\"/prospera/net-worth?period=1-year\"", worth, StringComparison.Ordinal);
        Assert.Matches("aria-current=\"true\"[^>]*>1 year<", await browser.ReadPageAsync("/prospera/net-worth?period=1-year"));
    }

    [Fact, Setting("prospera.agreement_lasts"), Setting("prospera.calls_kept")]
    public async Task An_agreement_lasts_as_long_as_it_said_when_it_was_given()
    {
        await using var scene = await AssistantScene.EmptyAsync(fixture);
        await using var host = With(scene.Host, ("AgreementLasts", "30"), ("CallsKept", "40"));
        // Given under 90 days.
        await scene.AllowAsync(scene.Sam);
        using var alex = await fixture.ApiClientAsync(host, ProsperaRoles.Member, scene.AlexSubject);
        const string allow = "/prospera/v1/assistant:allow";
        // Read a page that still said 90.
        await alex.CallRawAsync(HttpMethod.Post, allow, new AllowAssistantRequest { Days = 90 }).AssertRefusedAsync(StatusCode.Aborted);
        await alex.CallAsync<AssistantAccess>(HttpMethod.Post, allow, new AllowAssistantRequest { Days = 30 });

        var agreed = await fixture.WithDatabaseAsync(db => db.AssistantAgreements.ToDictionaryAsync(a => a.PersonId, a => a.EndsAt - a.AgreedAt, Ct), scene.Host);
        Assert.Equal((TimeSpan.FromDays(30), TimeSpan.FromDays(90)), (agreed[Guid.Parse(scene.Home.Alex.Id)], agreed[Guid.Parse(scene.Home.Sam.Id)]));

        using var browser = await ProsperaFixture.PageClientAsync(host, scene.AlexSubject);
        var page = await browser.ReadPageAsync("/prospera/profile/assistant");
        Assert.Contains("Allow for 30 days", page, StringComparison.Ordinal);
        Assert.Contains("Nothing in the last 40 days.", page, StringComparison.Ordinal);

        await fixture.WithDatabaseAsync(async db =>
        {
            foreach (var days in new[] { 39, 41 }) db.AssistantCalls.Add(new() { At = DateTimeOffset.UtcNow.AddDays(-days), PersonName = "Alex", Tool = "list_goals", Rows = days });
            return await db.SaveChangesAsync(Ct);
        }, scene.Host);
        Assert.Equal(39, Assert.Single((await alex.CallAsync<ListAssistantCallsResponse>(HttpMethod.Get, "/prospera/v1/assistant/calls")).Calls).Rows);
        await AssistantCallCleaner.CleanAsync(host.Services, Ct);
        Assert.Equal([39], await fixture.WithDatabaseAsync(db => db.AssistantCalls.Select(c => c.Rows).ToListAsync(Ct), scene.Host));
    }

    [Fact, Setting("prospera.sent_forms")]
    public async Task Sent_forms_are_remembered_as_long_as_is_set()
    {
        await using var host = With(fixture.Factory, ("SentForms", "30"));
        var (person, old, late) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await fixture.WithDatabaseAsync(async db =>
        {
            foreach (var (id, days) in new[] { (old, 31), (late, 29) }) db.SentForms.Add(new() { PersonId = person, Id = id, Content = [1], IsDone = true, At = DateTimeOffset.UtcNow.AddDays(-days) });
            return await db.SaveChangesAsync(Ct);
        });

        await SentFormCleaner.RoundAsync(host.Services, Ct);

        Assert.Equal([late], await fixture.WithDatabaseAsync(db => db.SentForms.Where(s => s.PersonId == person).Select(s => s.Id).ToListAsync(Ct)));
    }

    [Fact, Setting("prospera.kept_copies"), Setting("prospera.kept_copies_for")]
    public async Task What_was_cleared_is_kept_as_long_as_was_said_then()
    {
        await using var usual = fixture.OnNewDatabase();
        await using var host = With(usual, ("KeptCopies", "1"), ("KeptCopiesFor", "2"));
        var alex = ProsperaFixture.NewSubject();
        using var api = await fixture.ApiClientAsync(host, ProsperaRoles.Member, alex);
        const string address = "/prospera/v1/start-again";
        async Task<StartAgainRequest> RequestAsync(int told)
        {
            await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" });
            var status = await api.CallAsync<StartAgainStatus>(HttpMethod.Get, address);
            return new() { RequestId = Guid.NewGuid().ToString(), LatestId = status.LatestId, Phrase = status.Phrase, KeptDays = told };
        }

        var request = await RequestAsync(7);
        // They read seven days, and it would be two.
        await api.CallRawAsync(HttpMethod.Post, address, request).AssertRefusedAsync(StatusCode.FailedPrecondition);
        request.KeptDays = 2;
        var cleared = (await api.CallAsync<StartAgainStatus>(HttpMethod.Post, address, request)).Events[0];
        Assert.Equal(TimeSpan.FromDays(2), cleared.KeptUntil.ToDateTimeOffset() - cleared.At.ToDateTimeOffset());

        // One is all there may be, and the server with the usual number still takes another.
        await api.CallRawAsync(HttpMethod.Post, address, await RequestAsync(2)).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }
}
