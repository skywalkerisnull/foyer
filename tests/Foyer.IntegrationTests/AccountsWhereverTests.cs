using Foyer.Host.Accounts;
using Foyer.Tests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>What turning Foyer's own accounts on does to a running Foyer, and that a home that hasn't sees nothing of it (ADR-0029).</summary>
public sealed class AccountsWhereverTests(Services services)
{
    private static readonly string[] Own = ["--Auth:Own=true", "--Auth:PublicUrl=https://foyer.home.example"];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Until_its_turned_on_there_is_nothing(bool split)
    {
        await using var a = await Arrangement.StartAsync(services, split);
        Assert.Equal(0, await CountAsync(a.Database, "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'accounts'"));
        Assert.Equal(0, await ConnectionsAsync(a.Database));
        foreach (var app in Servers(a, split)) Assert.Null(app.Services.GetService<IServiceProviderIsService>()!.IsService(typeof(AccountsDbContext)) ? "there" : null);
        using var browser = await a.SignInAsync("alex");
        Assert.Equal(System.Net.HttpStatusCode.OK, (await browser.GetAsync("/", Ct)).StatusCode);
    }

    /// <summary>With the provider there's been until now still set, people go on signing in there, and only the tables are new.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turned_on_the_front_has_the_tables_and_nobody_a_new_address(bool split)
    {
        await using var before = await Arrangement.StartAsync(services, split);
        await using var a = await Arrangement.StartAsync(services, split, null, Own);
        Assert.Equal(Open(before.Front), Open(a.Front));
        // Started, it has asked for nothing but its tables. One connection at most, however many ask at once.
        await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var scope = a.Front.Services.CreateAsyncScope();
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Accounts.CountAsync(Ct));
        }));
        Assert.Equal(1, await ConnectionsAsync(a.Database));
        if (split) Assert.False(a.Of("alpha").Services.GetService<IServiceProviderIsService>()!.IsService(typeof(AccountsDbContext)));
        using var browser = await a.SignInAsync("alex");
        Assert.Equal(System.Net.HttpStatusCode.OK, (await browser.GetAsync("/", Ct)).StatusCode);
    }

    private static IEnumerable<WebApplication> Servers(Arrangement a, bool split) => split ? [a.Front, a.Of("alpha"), a.Of("beta")] : [a.Front];

    /// <summary>Every address that answers somebody who hasn't signed in.</summary>
    internal static List<string> Open(WebApplication app) =>
        [.. app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => $"{string.Join(',', e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])} {e.RoutePattern.RawText}").Distinct().Order(StringComparer.Ordinal)];

    private static Task<long> ConnectionsAsync(string database) => CountAsync(database, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name = 'foyer-accounts'");

    private static async Task<long> CountAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var ask = data.CreateCommand(sql);
        return (long)(await ask.ExecuteScalarAsync(Ct))!;
    }
}
