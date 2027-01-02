using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Two homes in one Foyer: what each begins with, and that they can have the same names, and the same account.</summary>
public sealed class TwoHomesTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A Sam in each, and one account that's an adult in the one and a child in the other.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_have_a_sam_and_one_account_is_a_person_in_each(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (a, b) = (foyer.Home, await SecondHome.BeginAsync(foyer, "Another", Ct));
        foreach (var server in foyer.Servers) Assert.True(server.Services.GetRequiredService<Homes>().Has(b));

        foreach (var (home, adult) in new[] { (a, true), (b, false) })
        {
            using var here = CurrentHome.Be(home);
            await using var scope = foyer.Servers[0].Services.CreateAsyncScope();
            var (db, records) = (scope.ServiceProvider.GetRequiredService<HomeDbContext>(), scope.ServiceProvider.GetRequiredService<HouseholdRecords>());
            var now = TimeProvider.System.GetUtcNow();
            var sam = new PersonEntity { Id = Guid.CreateVersion7(), Name = "Sam", NameKey = "sam", Role = (short)(adult ? 1 : 2), Subject = "one-account", SignedInAsAdult = adult, CreatedAt = now, UpdatedAt = now };
            db.People.Add(sam);
            await records.WriteAsync(sam, new SignIn("one-account", "Sam", adult, "https://sign-in.example", "its-lasting-id"), Ct);
            await db.SaveChangesAsync(Ct);
        }

        var found = new List<Guid>();
        foreach (var (home, kind) in new[] { (a, MembershipEntity.Adult), (b, MembershipEntity.Child) })
        {
            using var here = CurrentHome.Be(home);
            await using var scope = foyer.Servers[0].Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            var sam = await db.People.SingleAsync(Ct);
            var membership = await db.Memberships.SingleAsync(Ct);
            Assert.Equal((home, kind), (membership.HouseholdId, membership.Kind));
            // The lasting id as well, in each: one home's doesn't count as taken in the other.
            var account = await db.SignIns.SingleAsync(Ct);
            Assert.Equal((sam.Id, "its-lasting-id"), (account.PersonId, account.ObjectId));
            found.Add(sam.Id);
        }

        Assert.Equal(2, found.Distinct().Count());

        // What's done without being asked for is done for the later one too.
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var due = data.CreateCommand($"SELECT string_agg(part || '/' || job, ' ' ORDER BY part, job) FILTER (WHERE household_id = '{a}') = string_agg(part || '/' || job, ' ' ORDER BY part, job) FILTER (WHERE household_id = '{b}') FROM home.due");
        Assert.Equal(true, await due.ExecuteScalarAsync(Ct));
    }

    /// <summary>What a migration gave the first home, each part gives a later one. A part whose tables haven't the home yet isn't looked at; it is from the day they have.</summary>
    [Fact]
    public async Task A_home_begun_later_has_what_the_first_began_with()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["mise", "prospera", "potager", "tablinum", "feeding"],
            () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null);
        var (a, b) = (foyer.Home, await SecondHome.BeginAsync(foyer, "Another", Ct));
        // Beginning that stopped half way is done again.
        await foyer.Servers[0].Services.GetRequiredService<Homes>().BeginPartsAsync(foyer.Servers[0].Services, b, Ct);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var wrong = new List<string>();
        foreach (var table in Whose.BeginsWith.Keys.Except(Whose.NotYetTables).Order(StringComparer.Ordinal))
        {
            var (first, later) = (await RowsAsync(data, table, a), await RowsAsync(data, table, b));
            if (Whose.BeginsWithout.ContainsKey(table) ? later.Count > 0 : !first.SequenceEqual(later))
                wrong.Add($"{table}: {first.Count} in the first home, {later.Count} in one begun later; only in one of them: {string.Join("; ", first.Except(later).Concat(later.Except(first)).Take(3))}");
        }

        Assert.True(wrong.Count == 0, "Each part's IBeginsAHome gives these:\n" + string.Join('\n', wrong));
        Assert.Empty(Whose.BeginsWithout.Keys.Except(Whose.BeginsWith.Keys));
    }

    /// <summary>A home's rows, but for what's each home's own: ids, numbers that are counted (by the database, or Prospera's of its writes), and when.</summary>
    private static async Task<List<string>> RowsAsync(NpgsqlDataSource data, string table, Guid home)
    {
        var name = string.Join('.', table.Split('.').Select(p => '"' + p + '"'));
        await using var ask = data.CreateCommand($"""
            SELECT (to_jsonb(t) - ARRAY(SELECT a.attname::text FROM pg_attribute a WHERE a.attrelid = '{name}'::regclass AND a.attnum > 0 AND (a.atttypid IN ('uuid'::regtype, 'timestamptz'::regtype) OR a.attidentity <> '')) - 'moves')::text
            FROM {name} t WHERE household_id = '{home}' ORDER BY 1
            """);
        await using var rows = await ask.ExecuteReaderAsync(Ct);
        var all = new List<string>();
        while (await rows.ReadAsync(Ct)) all.Add(rows.GetString(0));
        return all;
    }
}
