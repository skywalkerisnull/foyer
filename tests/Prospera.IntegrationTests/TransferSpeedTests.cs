using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// Just after a large import PostgreSQL knows nothing about the new rows, and guesses that almost none are free to be transfers.
/// No query may be slow because of that.
/// </summary>
[Collection(TimedCollection.Name)]
public class TransferSpeedTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    // Each takes well under 0.1 s. A plan that compares every row with every other takes several seconds.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1.5);
    private const int Pairs = 400;

    [Fact]
    public async Task Transfers_are_found_quickly_without_statistics()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        // Once each while there is little to read, so that starting up isn't timed.
        var first = await home.SpendAsync(from, Day(2026, 2, 1), -7);
        await CallAllAsync(first.Id);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await db.Database.ExecuteSqlAsync($"ALTER TABLE transactions SET (autovacuum_enabled = false)", TestContext.Current.CancellationToken);
        // 8,000 rows over two years, out of one account and into the other. The first 400 of each have the same amounts, a day apart.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), CASE side WHEN 0 THEN {Guid.Parse(from.Id)} ELSE {Guid.Parse(to.Id)} END, DATE '2026-01-02' + i % 700 + side,
                CASE WHEN side = 0 THEN -(100000 + i) WHEN i < {Pairs} THEN 100000 + i ELSE 900000 + i END, 'Row ' || i, 'ROW ' || i, 'None', '', 1
            FROM generate_series(0, 3999) i, generate_series(0, 1) side
            """, TestContext.Current.CancellationToken);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stats WHERE tablename = 'transactions'").SingleAsync(TestContext.Current.CancellationToken));
        var paid = (await db.Transactions.AsNoTracking().FirstAsync(t => t.AmountCents == -100_000, TestContext.Current.CancellationToken)).Id.ToString();

        var (suggested, halves, _) = await CallAllAsync(paid, timed: true);
        Assert.Equal((Pairs, true), (suggested.Suggestions.Count, suggested.Suggestions.All(s => s.Unambiguous)));
        Assert.Single(halves.Transactions);

        Assert.Equal(Pairs, (await TimeAsync("link unambiguous", () => home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest()))).Count);
        Assert.Equal(Pairs, (await TimeAsync("list", () => home.GetAsync<ListTransfersResponse>("/prospera/v1/transfers"))).TotalCount);
        await TimeAsync("unlink", () => home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid}:unlinkTransfer", new UnlinkTransferRequest()));

        async Task<(ListTransferSuggestionsResponse, ListOtherHalvesResponse, ListTransfersResponse)> CallAllAsync(string id, bool timed = false) => (
            await TimeAsync("suggest", () => home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest"), timed),
            await TimeAsync("other halves", () => home.GetAsync<ListOtherHalvesResponse>($"/prospera/v1/transactions/{id}/otherHalves"), timed),
            await TimeAsync("list", () => home.GetAsync<ListTransfersResponse>("/prospera/v1/transfers"), timed));
    }

    /// <summary>
    /// With a policy on the tables (docs/design/homes-apart.md, step 10) PostgreSQL works out nothing of a row before it knows whose it is, so no index helps a question that calculates on a column. Each payment compared
    /// with every other that waits took 13 seconds.
    /// </summary>
    [Fact]
    public async Task What_waits_for_its_other_side_is_found_quickly_with_policies_as_well()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        await home.SpendAsync(from, Day(2026, 2, 1), -7);
        await home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        // 60,000 payments, and 6,000 of them wait for what came into the other account a day later.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, linked_by, note, occurrence, transfer_account_id)
            SELECT gen_random_uuid(), CASE side WHEN 0 THEN {Guid.Parse(from.Id)} ELSE {Guid.Parse(to.Id)} END, DATE '2026-01-02' + i % 300 + side, CASE WHEN side = 0 THEN -(100000 + i) WHEN i < 6000 THEN 100000 + i ELSE 900000 + i END,
                'Row ' || i, 'ROW ' || i, 'None', CASE WHEN side = 0 AND i < 6000 THEN 'Prospera' ELSE 'None' END, '', 1, CASE WHEN side = 0 AND i < 6000 THEN {Guid.Parse(to.Id)}::uuid END
            FROM generate_series(0, 29999) i, generate_series(0, 1) side
            """, ct);
        var role = $"app_{Guid.NewGuid():N}";
#pragma warning disable EF1002 // Its name is made here.
        await db.Database.ExecuteSqlRawAsync($$"""
            ANALYZE transactions;
            CREATE ROLE {{role}}; GRANT pg_read_all_data, pg_write_all_data TO {{role}};
            DO $d$ DECLARE t text; BEGIN
                FOREACH t IN ARRAY ARRAY['transactions', 'accounts'] LOOP
                    EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', t);
                    EXECUTE format('CREATE POLICY home ON %I USING (household_id = (SELECT nullif(current_setting(%L, true), %L)::uuid))', t, 'foyer.household', '');
                END LOOP;
                EXECUTE format('ALTER ROLE %I IN DATABASE %I SET role = %L', current_user, current_database(), '{{role}}');
            END $d$;
            """, ct);
#pragma warning restore EF1002
        // The setting is a new connection's. What it's for is looked at too: without it this would be as quick as ever, and say nothing.
        await db.Database.CloseConnectionAsync();
        factory.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().Clear();
        Assert.Equal(role, await db.Database.SqlQuery<string>($"SELECT current_user::text AS \"Value\"").SingleAsync(ct));

        // 1.2 s on a busy machine, most of it for an answer with 6,000 in it.
        var found = await TimeAsync("suggest", () => home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest"), limit: TimeSpan.FromSeconds(4));
        Assert.Equal(6000, found.Suggestions.Count);
    }

    private static async Task<T> TimeAsync<T>(string what, Func<Task<T>> call, bool timed = true, TimeSpan? limit = null)
    {
        var watch = Stopwatch.StartNew();
        var answer = await call();
        TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {watch.ElapsedMilliseconds} ms");
        Assert.True(!timed || watch.Elapsed < (limit ?? Limit), $"{what} took {watch.Elapsed.TotalSeconds:0.0} s");
        return answer;
    }
}
