using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>A second home in a Foyer that's running, which only tests may have (step 9 of docs/design/homes-apart.md).</summary>
public static class SecondHome
{
    /// <summary>Says which home a request is for, where a test has no need to sign in to it. Without it the sign-in does, as it will.</summary>
    public const string Header = "X-Test-Home";

    /// <summary>Takes the old keys away first, as step 14 will: with them two homes couldn't both have a Sam. A part that hasn't got the home in its tables yet isn't kept apart.</summary>
    public static async Task<Guid> BeginAsync(Arrangement foyer, string name, CancellationToken ct)
    {
        await using (var data = NpgsqlDataSource.Create(foyer.Database))
        {
            var tables = new List<(string Schema, string Table)>();
            await using (var find = data.CreateCommand($"""
                SELECT n.nspname, c.relname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p') AND a.attname = '{HomesApart.Column}' AND a.attnotnull AND NOT a.attisdropped AND n.nspname NOT LIKE 'pg%' AND n.nspname NOT IN ('public', 'information_schema') ORDER BY 1, 2
                """))
            await using (var rows = await find.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) tables.Add((rows.GetString(0), rows.GetString(1)));
            foreach (var schema in tables.GroupBy(t => t.Schema))
            {
                var migration = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
                migration.DropOldKeys(schema.Key, [.. schema.Select(t => t.Table)]);
                foreach (var step in migration.Operations.Cast<SqlOperation>())
                {
                    await using var drop = data.CreateCommand(step.Sql);
                    await drop.ExecuteNonQueryAsync(ct);
                }
            }
        }

        static Guid? Told(HttpRequest request) => Guid.TryParse(request.Headers[Header], out var home) ? home : null;
        var servers = foyer.Servers;
        foreach (var server in servers) server.Services.GetRequiredService<Homes>().HoldMoreInTests(Told);
        // The front makes it. Each part's own container then gives it that part's rows.
        var begun = await servers[0].Services.GetRequiredService<Homes>().BeginAsync(servers[0].Services, name, ct);
        foreach (var server in servers.Skip(1)) await server.Services.GetRequiredService<Homes>().BeginPartsAsync(server.Services, begun, ct);
        return begun;
    }

    /// <summary>Somebody who has signed in to the first home is in this one too, under another name: one account, and a person in each.</summary>
    public static async Task AddAsync(Arrangement foyer, string name, Guid home, bool adult, CancellationToken ct)
    {
        SignInEntity known;
        using (foyer.InItsHome())
        {
            await using var scope = foyer.Servers[0].Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            known = await db.SignIns.SingleAsync(s => db.People.Any(p => p.Id == s.PersonId && p.NameKey == name), ct);
        }

        await AddAsync(foyer, known.Issuer, known.Subject, known.ObjectId, home, adult, ct);
    }

    public static async Task AddAsync(Arrangement foyer, string? issuer, string subject, string? objectId, Guid home, bool adult, CancellationToken ct)
    {
        using var here = CurrentHome.Be(home);
        await using var there = foyer.Servers[0].Services.CreateAsyncScope();
        var (db, records, now) = (there.ServiceProvider.GetRequiredService<HomeDbContext>(), there.ServiceProvider.GetRequiredService<HouseholdRecords>(), TimeProvider.System.GetUtcNow());
        var person = new PersonEntity { Id = Guid.CreateVersion7(), Name = "Lex", NameKey = "lex", Role = (short)(adult ? 1 : 2), Subject = subject, SignedInAsAdult = adult, CreatedAt = now, UpdatedAt = now };
        db.People.Add(person);
        await records.WriteAsync(person, new SignIn(subject, "Lex", adult, issuer, objectId), ct);
        await db.SaveChangesAsync(ct);
        Tell(foyer, home);
    }

    /// <summary>What a page that changes who's in a home says to every container, where a test has written it itself.</summary>
    public static void Tell(Arrangement foyer, Guid home)
    {
        using var _ = CurrentHome.Be(home);
        foreach (var server in foyer.Servers) server.Services.GetRequiredService<PartsStore>().Forget();
    }

    /// <summary>The same browser or assistant, and all it asks from now on, in that home.</summary>
    public static HttpClient In(this HttpClient client, Guid home)
    {
        client.DefaultRequestHeaders.Remove(Header);
        client.DefaultRequestHeaders.Add(Header, home.ToString());
        return client;
    }
}
