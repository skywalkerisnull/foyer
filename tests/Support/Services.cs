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
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300", "-c", "fsync=off").Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(Provider(), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .Build();

    // "localhost", so a browser on this machine and the servers in this process both reach it by the one name.
    public string Issuer => $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";

    /// <summary>The same provider, whose sign-ins last a few seconds.</summary>
    public string ShortIssuer => Issuer + "-short";

    private static byte[] Provider()
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json")))!;
        // An adult's token that was issued to an assistant, and says so.
        config["tokenCallbacks"]![0]!["requestMappings"]!.AsArray().Insert(0, JsonNode.Parse("""
            { "requestParam": "scope", "match": "(?i).*\\bassistant\\b.*", "claims": { "aud": ["foyer-api"], "azp": "an-assistant", "roles": ["parent"], "sub": "test-parent", "name": "Test Parent" } }
            """));
        var brief = config["tokenCallbacks"]![0]!.DeepClone();
        (brief["issuerId"], brief["tokenExpiry"]) = ("foyer-short", 8);
        config["tokenCallbacks"]!.AsArray().Add(brief);
        return System.Text.Encoding.UTF8.GetBytes(config.ToJsonString());
    }

    public async ValueTask InitializeAsync() => await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    /// <summary>An empty database of its own, so tests can run side by side.</summary>
    public async Task<string> NewDatabaseAsync()
    {
        var name = "t" + Guid.NewGuid().ToString("N");
        await using var c = new NpgsqlConnection(postgres.GetConnectionString());
        await c.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", c);
        await create.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name, MaxPoolSize = 8 }.ConnectionString;
    }
}
