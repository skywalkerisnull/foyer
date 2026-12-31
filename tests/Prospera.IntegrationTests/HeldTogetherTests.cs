using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.UnitTests.Feeds;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What only one may have, when several ask in the same moment: no page shows these, and each once was one statement or a table held whole.</summary>
public sealed class HeldTogetherTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<T[]> AtOnceAsync<T>(int times, Func<int, Task<T>> work) => Task.WhenAll(Enumerable.Range(0, times).Select(i => Task.Run(() => work(i), Ct)));

    [Fact]
    public async Task Each_call_to_a_provider_has_a_turn_of_its_own_and_a_pause_only_puts_them_off()
    {
        // A tenth of a millisecond apart, so that none waits here.
        var (clock, between) = (new SetClock("2026-12-20T02:00:00Z"), TimeSpan.FromMicroseconds(100));
        var pace = new FeedPace(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, "held-together", between);
        Task<DateTimeOffset> NextAsync() => fixture.WithDatabaseAsync(db => db.FeedPaces.Where(p => p.LimitedBy == "held-together").Select(p => p.NextCallAt).SingleAsync(Ct));

        await AtOnceAsync(12, async _ => { await pace.TurnAsync(Ct); return 0; });
        Assert.Equal(clock.Now + (12 * between), await NextAsync());

        // The longest of several stands, whichever is written last, and a shorter one brings nothing forward.
        await AtOnceAsync(8, async i => { await pace.HoldAsync(TimeSpan.FromSeconds(i + 1), Ct); return 0; });
        Assert.Equal(clock.Now.AddSeconds(8), await NextAsync());
        await pace.HoldAsync(TimeSpan.FromSeconds(1), Ct);
        Assert.Equal(clock.Now.AddSeconds(8), await NextAsync());
        var other = new FeedPace(fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(), clock, "held-alone", between);
        await other.HoldAsync(TimeSpan.FromHours(1), Ct);
        Assert.Equal(FeedTrouble.TryLater, (await Assert.ThrowsAsync<FeedException>(() => other.TurnAsync(Ct))).Trouble);
    }

    [Fact]
    public async Task Rounds_at_once_ask_each_connection_once()
    {
        var (first, second) = (new StandInProvider(), new StandInProvider("other", "Other company"));
        await using var host = fixture.OnNewDatabase(feeds: [first, second]);
        using var home = await CreateAsync(fixture, host);
        foreach (var provider in (StandInProvider[])[first, second])
        {
            await home.PostAsync<BankFeed>("/prospera/v1/bank-feeds", new CreateBankFeedRequest { Provider = provider.Info.Id, Values = { ["customer"] = "7", ["token"] = StandInProvider.Token } });
        }

        Assert.Equal(2, (await AtOnceAsync(6, _ => host.Services.FetchDueAsync(Ct))).Sum());
        Assert.All(await fixture.WithDatabaseAsync(db => db.FeedTurns.AsNoTracking().ToListAsync(Ct), host), t => Assert.Null(t.ClaimedBy));
    }

    [Fact]
    public async Task One_number_is_said_of_a_text_however_many_ask_at_once()
    {
        var (counts, whose, counted) = (new AskedCounts(TimeProvider.System), new SignIn("https://issuer.example", ProsperaFixture.NewSubject(), "Alex"), 0);
        var said = await AtOnceAsync(8, _ => fixture.WithDatabaseAsync(db => counts.GetAsync(db, whose, "COFFEE", () => Task.FromResult(Interlocked.Increment(ref counted)), Ct)));
        Assert.All(said, n => Assert.Equal(1, n));
        Assert.Equal(1, counted);
    }

    [Fact]
    public async Task The_cleaner_passes_over_a_draft_that_someone_is_at_and_takes_the_rest()
    {
        await using var host = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, host);
        var account = Guid.Parse((await home.AddAsync()).Id);
        ImportEntity Old() => new() { Id = Guid.CreateVersion7(), AccountId = account, FileName = "old.csv", Format = ImportFormat.Csv, State = ImportState.Draft, Content = [1], CreatedAt = DateTimeOffset.UtcNow.AddDays(-30) };
        var (held, free) = (Old(), Old());
        await fixture.WithDatabaseAsync(db => { db.Imports.AddRange(held, free); return db.SaveChangesAsync(Ct); }, host);

        await fixture.WithDatabaseAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await db.Imports.Where(i => i.Id == held.Id).ForNoKeyUpdate().Select(i => i.Id).ToListAsync(Ct);
            await ImportDraftCleaner.CleanAsync(host.Services, Ct);
            return 0;
        }, host);
        var left = await fixture.WithDatabaseAsync(db => db.Imports.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.State, Ct), host);
        Assert.Equal((ImportState.Draft, ImportState.Discarded), (left[held.Id], left[free.Id]));
        await ImportDraftCleaner.CleanAsync(host.Services, Ct);
        Assert.Equal(ImportState.Discarded, await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == held.Id).Select(i => i.State).SingleAsync(Ct), host));
    }

    [Fact]
    public async Task Budgets_that_are_missing_are_made_once_by_servers_that_start_together()
    {
        await using var host = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, host);
        var people = await fixture.WithDatabaseAsync(db => db.People.CountAsync(Ct), host);
        await fixture.WithDatabaseAsync(db => db.Budgets.ExecuteDeleteAsync(Ct), host);
        await AtOnceAsync(4, async _ => { await host.Services.AddMissingBudgetsAsync(); return 0; });
        var made = await fixture.WithDatabaseAsync(db => db.Budgets.AsNoTracking().ToListAsync(Ct), host);
        Assert.Equal(people + 1, made.Count);
        Assert.All(made, b => Assert.Equal(b.Id == BudgetEntity.JointId ? null : b.Id, b.PersonId));
    }
}
