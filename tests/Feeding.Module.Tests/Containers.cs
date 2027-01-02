using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Foyer.Tests;
using Feeding.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Feeding.Module.Tests.Containers))]

namespace Feeding.Module.Tests;

/// <summary>PostgreSQL 15, as Feeding runs on (or what FEEDING_TEST_POSTGRES says: Foyer's is 17), and the mock sign-in provider: one of each for a whole run.</summary>
public sealed class Containers : IAsyncLifetime
{
    // What PostgreSQL counts of each database is in shared memory until it stops, and a container has 64 MB of that unless told otherwise. With too little, it starts again and refuses everyone.
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("FEEDING_TEST_POSTGRES") ?? "postgres:15").WithCommand("-c", "max_connections=300", "-c", "fsync=off")
        .WithCreateParameterModifier(p => p.HostConfig!.ShmSize = 1L << 30).OnTestNetwork().Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json")), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .OnTestNetwork().Build();

    public string Issuer => $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";

    public async ValueTask InitializeAsync() => await Task.WhenAll(MakeTemplateAsync(), oidc.StartAsync());

    private async Task MakeTemplateAsync()
    {
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<FeedingContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = Template, Pooling = false, SearchPath = "feeding,public" }.ConnectionString, n => n.MigrationsHistoryTable("__EFMigrationsHistory", "feeding")).Options;
        await using (var admin = new NpgsqlConnection(postgres.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var make = new NpgsqlCommand($"CREATE DATABASE {Template}", admin);
            await make.ExecuteNonQueryAsync();
        }

        await using var context = new FeedingContext(options);
        await context.Database.ExecuteSqlRawAsync("CREATE SCHEMA feeding");
        await context.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    private const string Template = "feeding_template";

    /// <summary>A database of its own with Feeding's tables, so tests can run side by side.</summary>
    public Task<string> NewDatabaseAsync() => MakeAsync(Template);

    /// <summary>With nothing in it, as Foyer's is before Feeding first starts.</summary>
    public Task<string> EmptyDatabaseAsync() => MakeAsync("template0");

    public static string Plainly(string database) => new NpgsqlConnectionStringBuilder(database) { SearchPath = "feeding,public" }.ConnectionString;

    private async Task<string> MakeAsync(string template)
    {
        var name = "t" + Guid.NewGuid().ToString("N");
        await using var c = new NpgsqlConnection(postgres.GetConnectionString());
        await c.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name} TEMPLATE {template}", c);
        await create.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name, MaxPoolSize = 8 }.ConnectionString;
    }
}
