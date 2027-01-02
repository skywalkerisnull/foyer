using Foyer.Host.Home;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>A second home in a Foyer that's running, which only tests may have (step 9 of docs/design/homes-apart.md).</summary>
public static class SecondHome
{
    /// <summary>Says which home a request is for, where step 15 will have the sign-in say it. One without it is for the first.</summary>
    public const string Header = "X-Test-Home";

    /// <summary>Takes the old keys away first, as step 14 will: with them two homes couldn't both have a Sam. A part that hasn't got the home in its tables yet (<see cref="Whose.NotYet"/>) isn't kept apart.</summary>
    /// <param name="owner">The database as whoever owns the tables, when Foyer's own user doesn't.</param>
    public static async Task<Guid> BeginAsync(Arrangement foyer, string name, CancellationToken ct, string? owner = null)
    {
        await using (var data = NpgsqlDataSource.Create(owner ?? foyer.Database))
        {
            var tables = new List<(string Schema, string Table)>();
            await using (var find = data.CreateCommand($"""
                SELECT n.nspname, c.relname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p') AND a.attname = '{Catalogue.Home}' AND a.attnotnull AND NOT a.attisdropped AND n.nspname IN {Found.Schemas} ORDER BY 1, 2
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

    /// <summary>The same browser or assistant, and all it asks from now on, in that home.</summary>
    public static HttpClient In(this HttpClient client, Guid home)
    {
        client.DefaultRequestHeaders.Remove(Header);
        client.DefaultRequestHeaders.Add(Header, home.ToString());
        return client;
    }
}
