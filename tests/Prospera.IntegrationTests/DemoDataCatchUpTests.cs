using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;

namespace Prospera.IntegrationTests;

/// <summary>The tool's <c>catch-up</c>, days and weeks after a household was loaded on Christmas Day.</summary>
[Collection(DemoDataCollection.Name)]
public sealed class DemoDataCatchUpTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static readonly DateOnly LoadedOn = new(2026, 12, 25);

    private readonly string alex = ProsperaFixture.NewSubject();
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("prospera-demo-");
    private readonly List<WebApplicationFactory<Program>> later = [];
    private Writes sent = new();
    private StringWriter output = new();
    private ProsperaFactory factory = null!;
    private WebApplicationFactory<Program> now = null!;
    private HttpClient api = null!;

    public async ValueTask InitializeAsync()
    {
        now = factory = fixture.OnNewDatabase(LoadedOn);
        api = await fixture.ApiClientAsync(factory, ProsperaRoles.Member, alex);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });
        Assert.True(await RunAsync("load", more: ["--today", "2026-12-25", "--out", folder.FullName]) == 0, output.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        api.Dispose();
        foreach (var one in later) await one.DisposeAsync();
        await factory.DisposeAsync();
        folder.Delete(true);
    }

    private async Task GoToAsync(DateOnly day)
    {
        now = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(sp => new HouseholdClock(new Fixed(day), sp.GetRequiredService<IConfiguration>()))));
        later.Add(now);
        api.Dispose();
        api = await fixture.ApiClientAsync(now, ProsperaRoles.Member, alex);
    }

    private async Task<int> RunAsync(string command, string server = "http://localhost", int? failsAt = null, params string[] more)
    {
        output = new StringWriter();
        sent = new Writes { FailsAt = failsAt };
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var client = now.CreateDefaultClient(sent);
        return await DemoProgram.RunAsync(Options.Parse([command, "--as", alex, "--server", server, "--authority", fixture.Issuer, .. more], TimeProvider.System), provider, client, output, TestContext.Current.CancellationToken);
    }

    private async Task CatchUpAsync() => Assert.True(await RunAsync("catch-up") == 0, output.ToString());

    private Task<T> GetAsync<T>(string url) where T : Google.Protobuf.IMessage, new() => api.CallAsync<T>(HttpMethod.Get, url);

    private async Task<Dictionary<string, Account>> AccountsAsync() => (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.ToDictionary(a => a.Name);

    private async Task<Dictionary<string, Transaction>> TransactionsAsync()
    {
        var all = new Dictionary<string, Transaction>();
        var page = "";
        do
        {
            var answer = await GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?page_token={Uri.EscapeDataString(page)}");
            foreach (var one in answer.Transactions) all.Add(one.Id, one);
            page = answer.NextPageToken;
        }
        while (page.Length > 0);
        return all;
    }

    /// <summary>What each budget has safe to spend, by whose it is; the joint one has nobody.</summary>
    private async Task<Dictionary<string, long>> SafeAsync()
    {
        var safe = new Dictionary<string, long>();
        foreach (var budget in (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets) safe[budget.PersonId] = (await GetAsync<Contracts.V1.SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend")).SafeCents;
        return safe;
    }

    private static DateOnly On(Transaction t) => new(t.Date.Year, t.Date.Month, t.Date.Day);

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(45)]
    public async Task Lives_the_days_since_and_never_one_twice(int days)
    {
        var before = await TransactionsAsync();
        var today = LoadedOn.AddDays(days);
        await GoToAsync(today);
        var safeBefore = await SafeAsync();

        await CatchUpAsync();

        var after = await TransactionsAsync();
        Assert.All(before, t => Assert.Equal(t.Value, after[t.Key]));
        var added = after.Values.Where(t => !before.ContainsKey(t.Id)).ToList();
        var latest = before.Values.GroupBy(t => t.AccountId).ToDictionary(g => g.Key, g => g.Max(On));
        Assert.NotEmpty(added);
        Assert.All(added, t => Assert.True(t.Imported && On(t) > latest[t.AccountId] && On(t) <= today));
        // The bank file that is still waiting has the days to the 25th.
        var accounts = await AccountsAsync();
        Assert.DoesNotContain(added, t => t.AccountId == accounts["Joint everyday"].Id && On(t) <= LoadedOn);
        Assert.Contains("Joint everyday: a bank file is waiting", output.ToString());

        // Everything that was due is paid.
        var due = (await GetAsync<ListOccurrencesResponse>($"/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=26&to.year={today.Year}&to.month={today.Month}&to.day={today.Day}")).Occurrences;
        Assert.All(due, o => Assert.True(o.State == OccurrenceState.Paid, $"{o.Name}, due {o.Due}, is {o.State}.\n{output}"));

        // Two of a fortnight's shops are left to sort. Regular transfers link by themselves as their files come in.
        var fortnights = days / 14;
        var unsorted = added.Count(t => t.CategoryId.Length == 0 && t.TransferAccountId.Length == 0 && !t.Description.Contains("TRANSFER", StringComparison.Ordinal));
        Assert.InRange(unsorted, fortnights * 2, (fortnights * 2) + (days % 14 == 0 ? 0 : 2));
        Assert.DoesNotContain((await GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest")).Suggestions, s => !before.ContainsKey(s.Outgoing.Id) && !before.ContainsKey(s.Incoming.Id));
        var contributions = added.Where(t => t is { Description: "TRANSFER TO JOINT 4821", LinkedBy: TransferLinker.Prospera }).ToList();
        Assert.InRange(contributions.Count, fortnights, int.MaxValue);
        Assert.All(contributions, t => Assert.StartsWith("pays ", t.LinkedReason, StringComparison.Ordinal));

        // $416,000 at 6.15% for the 31 days of December, and again for January's, each paid the day it is charged.
        var unit = added.Where(t => t.AccountId == accounts["Unit loan"].Id).ToList();
        Assert.Equal(days >= 45 ? 2 : days >= 7 ? 1 : 0, unit.Count(t => t is { Description: "INTEREST CHARGED", AmountCents: -2_172_89 }));
        Assert.Equal(-416_000_00, accounts["Unit loan"].BalanceCents);
        // The joint budget is right again, and after weeks everyone's is better for the pay that came.
        var safe = await SafeAsync();
        Assert.True(safe[""] > 0, output.ToString());
        if (days == 45) Assert.All(safe, s => Assert.True(s.Value > safeBefore[s.Key], output.ToString()));
        Assert.Contains("Safe to spend, Joint: ", output.ToString());

        await CatchUpAsync();

        Assert.Equal(0, sent.Count);
        Assert.Contains("Nothing to add", output.ToString());
        Assert.Equal(after.Count, (await TransactionsAsync()).Count);
    }

    [Fact]
    public async Task A_day_at_a_time_comes_to_the_same_as_all_at_once()
    {
        var before = await TransactionsAsync();
        static IEnumerable<string> Lines(IEnumerable<Transaction> of) => of.Select(t => $"{On(t):yyyy-MM-dd} {t.AccountId} {t.AmountCents} {t.Description}").Order(StringComparer.Ordinal);
        for (var day = LoadedOn.AddDays(1); day <= new DateOnly(2027, 1, 3); day = day.AddDays(1))
        {
            await GoToAsync(day);
            await CatchUpAsync();
        }

        var daily = (await TransactionsAsync()).Values.Where(t => !before.ContainsKey(t.Id)).ToList();
        foreach (var import in (await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Where(i => i.State == ImportState.Confirmed && i.FileName.Contains("-to-", StringComparison.Ordinal)))
        {
            await api.CallAsync<Import>(HttpMethod.Post, $"/prospera/v1/imports/{import.Id}:undo", new UndoImportRequest { Id = import.Id, PlanToken = (await GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}")).PlanToken });
        }

        Assert.Equal(before.Count, (await TransactionsAsync()).Count);
        await CatchUpAsync();

        Assert.Equal(Lines(daily), Lines((await TransactionsAsync()).Values.Where(t => !before.ContainsKey(t.Id))));
    }

    [Fact]
    public async Task Follows_what_the_owner_changed()
    {
        var accounts = await AccountsAsync();
        var items = (await GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items.ToDictionary(i => i.Name);
        var gym = items["Alex's gym"];
        await api.CallAsync<RecurringItem>(HttpMethod.Post, $"/prospera/v1/recurring/{gym.Id}:end", new EndRecurringItemRequest { Id = gym.Id, Version = gym.Version, LastDue = Household.Day(2026, 12, 25) });
        var broadband = items["Broadband"];
        await api.CallAsync<RecurringItem>(HttpMethod.Put, $"/prospera/v1/recurring/{broadband.Id}", new UpdateRecurringItemRequest
        {
            Id = broadband.Id, Version = broadband.Version, Name = broadband.Name, Kind = broadband.Kind, AccountId = broadband.AccountId, CategoryId = broadband.CategoryId, AmountCents = -109_00,
            Frequency = broadband.Frequency, FirstDue = broadband.FirstDue, MatchText = broadband.MatchText, AmountFrom = Household.Day(2027, 1, 8),
        });
        await api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Piano", Kind = RecurringKind.Bill, AccountId = accounts["Alex everyday"].Id, CategoryId = items["Alex's gym"].CategoryId, AmountCents = -80_00,
            Frequency = Frequency.Monthly, FirstDue = Household.Day(2027, 1, 5), MatchText = "PIANO, \"GRAND\" LESSONS",
        });
        await GoToAsync(new(2027, 1, 8));
        await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = accounts["Rewards card"].Id, Date = Household.Day(2026, 12, 29), AmountCents = -64_50, Description = "Lunch" });
        var draft = (await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Single(i => i.State == ImportState.Draft);
        await api.CallAsync<Import>(HttpMethod.Post, $"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Id = draft.Id, Version = draft.Version });
        var before = await TransactionsAsync();

        await CatchUpAsync();

        var added = (await TransactionsAsync()).Values.Where(t => !before.ContainsKey(t.Id)).ToList();
        Assert.DoesNotContain(added, t => t.AccountId == accounts["Alex everyday"].Id && t.Description.Contains("GYM", StringComparison.Ordinal));
        Assert.Equal(-109_00, Assert.Single(added, t => t.Description == "PINGLE BROADBAND").AmountCents);
        var piano = Assert.Single(added, t => t.Description == "PIANO, \"GRAND\" LESSONS");
        Assert.Equal((new DateOnly(2027, 1, 5), items["Alex's gym"].CategoryId), (On(piano), piano.CategoryId));
        var card = added.Where(t => t.AccountId == accounts["Rewards card"].Id).ToList();
        Assert.NotEmpty(card);
        Assert.All(card, t => Assert.True(On(t) > new DateOnly(2026, 12, 29)));
        Assert.Contains("Rewards card: the latest transaction, on 2026-12-29, was entered by hand", output.ToString());
        Assert.DoesNotContain("is waiting", output.ToString());
    }

    [Fact]
    public async Task A_file_that_cannot_be_sent_leaves_nothing_behind()
    {
        await GoToAsync(new(2027, 1, 8));
        var before = await TransactionsAsync();

        // The third bank file.
        Assert.Equal(1, await RunAsync("catch-up", failsAt: 3));

        Assert.Contains("Imported before that: nothing", output.ToString());
        Assert.Equal(before.Count, (await TransactionsAsync()).Count);
        // The one that was loaded.
        Assert.Single((await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports, i => i.State == ImportState.Draft);
        await CatchUpAsync();
    }

    [Fact]
    public async Task Stopped_half_way_it_says_what_to_undo_and_can_be_run_again()
    {
        await GoToAsync(new(2027, 1, 8));
        var before = await TransactionsAsync();

        // Eight files are sent, and the third of them is lost when it is confirmed.
        Assert.Equal(1, await RunAsync("catch-up", failsAt: 11));

        Assert.Contains("undo the files whose names end in -to-8-jan-2027.csv, and discard any still waiting", output.ToString());
        foreach (var import in (await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Where(i => i.FileName.EndsWith("-to-8-jan-2027.csv", StringComparison.Ordinal)))
        {
            if (import.State == ImportState.Confirmed) await api.CallAsync<Import>(HttpMethod.Post, $"/prospera/v1/imports/{import.Id}:undo", new UndoImportRequest { Id = import.Id, PlanToken = (await GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}")).PlanToken });
            else await api.CallAsync<DiscardImportResponse>(HttpMethod.Post, $"/prospera/v1/imports/{import.Id}:discard", new DiscardImportRequest { Id = import.Id });
        }

        Assert.Equal(before.Count, (await TransactionsAsync()).Count);
        await CatchUpAsync();
        Assert.True((await TransactionsAsync()).Count > before.Count);
    }

    [Fact]
    public async Task Refuses_another_household_and_a_server_elsewhere_without_yes()
    {
        await GoToAsync(new(2027, 1, 1));
        Assert.Contains("--yes", (await Assert.ThrowsAsync<RefusedException>(() => RunAsync("catch-up", "https://prospera.example"))).Message);
        Assert.Equal(0, sent.Count);

        var card = Household.Edit((await AccountsAsync())["Rewards card"]);
        card.Name = "Visa";
        await api.CallAsync<Account>(HttpMethod.Put, $"/prospera/v1/accounts/{card.Id}", card);

        Assert.Contains("isn't the invented household", (await Assert.ThrowsAsync<RefusedException>(() => RunAsync("catch-up"))).Message);
        Assert.Equal(0, sent.Count);
    }

    private sealed class Fixed(DateOnly day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(day, new TimeOnly(2, 0), TimeSpan.Zero);
    }

    /// <summary>Counts what could change something, and loses one of them when asked to.</summary>
    private sealed class Writes : DelegatingHandler
    {
        public int Count { get; private set; }
        public int? FailsAt { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Method != HttpMethod.Get && ++Count == FailsAt ? throw new HttpRequestException("The network is down.") : base.SendAsync(request, cancellationToken);
    }
}
