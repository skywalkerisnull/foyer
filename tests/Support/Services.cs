using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Foyer.Tests;

/// <summary>PostgreSQL and the mock sign-in provider in containers, one of each for a whole run (ARCH-061).</summary>
public sealed class Services : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300", "-c", "fsync=off").OnTestNetwork().Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(Provider(), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .OnTestNetwork().Build();

    // "localhost", so a browser on this machine and the servers in this process both reach it by the one name.
    public string Issuer => $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";

    /// <summary>The same provider, whose sign-ins last a few seconds.</summary>
    public string ShortIssuer => Issuer + "-short";

    /// <summary>One whose tokens say what Entra's do, for a browser and an app alike: a subject that says nothing, a name, a username and an "oid". An app signs in as someone by their subject.</summary>
    public string LikeEntra => Issuer + "-entra";

    /// <summary>Those it knows, by subject.</summary>
    public static readonly IReadOnlyList<(string Subject, string Name, string Username, string ObjectId)> InEntra =
    [
        ("Zq3x-Alx_7fKd20aVnT", "Alex Example", "alex.example@example.com", "6f0c1a52-0000-4000-8000-0000000000a1"), ("Hw81-Smm_e5Rb93cYpL", "Sam Example", "sam.example@example.com", "6f0c1a52-0000-4000-8000-0000000000a2"),
        ("Nt46-Joo_u2Mg58dXsQ", "Jo Example", "jo.example@example.com", "6f0c1a52-0000-4000-8000-0000000000a3"), ("Kc29-Oth_r8Wj17eBzU", "Alex Other", "alex.other@example.com", "6f0c1a52-0000-4000-8000-0000000000b1"),
        ("Pv57-Wil_y4Lh36fCxE", "Wilhelmina Other", "wilhelmina.other@example.com", "6f0c1a52-0000-4000-8000-0000000000b2"),
    ];

    private static byte[] Provider()
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json")))!;
        var brief = config["tokenCallbacks"]![0]!.DeepClone();
        (brief["issuerId"], brief["tokenExpiry"]) = ("foyer-short", 8);
        config["tokenCallbacks"]!.AsArray().Add(brief);
        config["tokenCallbacks"]!.AsArray().Add(new JsonObject
        {
            ["issuerId"] = "foyer-entra", ["tokenExpiry"] = 43200,
            ["requestMappings"] = new JsonArray([.. from who in InEntra from param in new[] { "subject", "client_id" } select new JsonObject
            {
                ["requestParam"] = param, ["match"] = who.Subject,
                ["claims"] = new JsonObject { ["sub"] = who.Subject, ["aud"] = new JsonArray("foyer-web", "foyer-api"), ["roles"] = new JsonArray("parent"), ["name"] = who.Name, ["preferred_username"] = who.Username, ["oid"] = who.ObjectId },
            }]),
        });
        // An assistant of anyone's, by their name: what the file beside this has are two people who are only ever assistants' and tests'.
        config["tokenCallbacks"]![0]!["requestMappings"]!.AsArray().Insert(0, new JsonObject
        {
            ["requestParam"] = "scope", ["match"] = ".*\\bassistantof\\b.*",
            ["claims"] = new JsonObject { ["aud"] = new JsonArray("foyer-api"), ["roles"] = new JsonArray("parent"), ["sub"] = "${clientId}", ["name"] = "${clientId}", ["azp"] = "helper", ["scp"] = "assistant" },
        });
        return System.Text.Encoding.UTF8.GetBytes(config.ToJsonString());
    }

    /// <summary>Whom Foyer asks as: it owns nothing, so the policies hold it (ADR-0028, section 3).</summary>
    public const string App = "foyer_app";

    public static string AsTheApp(string database) => new NpgsqlConnectionStringBuilder(database) { Username = App, Password = "made-up" }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync());
        await using var data = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await using var make = data.CreateCommand($"CREATE ROLE {App} LOGIN PASSWORD 'made-up'");
        await make.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    /// <summary>A command where PostgreSQL runs, such as pg_dump, as the guide has whoever looks after a Foyer type it.</summary>
    public async Task<(long Code, string Said, string Wrong)> InPostgresAsync(string command)
    {
        var done = await postgres.ExecAsync(["sh", "-c", command]);
        return (done.ExitCode ?? -1, done.Stdout, done.Stderr);
    }

    /// <summary>An empty database of its own, so tests can run side by side.</summary>
    public Task<string> NewDatabaseAsync() => MakeDatabaseAsync("");

    /// <summary>A database with all that's in another, which nobody may be using.</summary>
    public Task<string> CopyAsync(string database) => MakeDatabaseAsync(new NpgsqlConnectionStringBuilder(database).Database!);

    private async Task<string> MakeDatabaseAsync(string from)
    {
        var name = "t" + Guid.NewGuid().ToString("N");
        await using var c = new NpgsqlConnection(postgres.GetConnectionString());
        await c.OpenAsync();
        // Connections are kept a while after whoever had them has stopped.
        await using var create = new NpgsqlCommand(from.Length == 0 ? $"CREATE DATABASE {name}" : $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{from}'", c);
        await create.ExecuteNonQueryAsync();
        if (from.Length > 0)
        {
            create.CommandText = $"CREATE DATABASE {name} TEMPLATE {from}";
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name, MaxPoolSize = 8 }.ConnectionString;
    }
}
