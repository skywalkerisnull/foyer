using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Npgsql;

namespace Foyer.StandIns;

/// <summary>Meals, as small as can be: a page, a form, a file, a card, search, something needing a look, and a link to what each cost.</summary>
public sealed class Alpha : IModule, IHasCard
{
    public ModuleInfo Info { get; } = new("alpha", "Alpha", "Meals", "mise", "#ffd34e",
        [new("/alpha/plan", "Plan", "week"), new("/alpha/notes", "Notes", "list")], ["meals.v1"], Stylesheets: ["/alpha/_assets/alpha.css"]);

    public IFileProvider Assets { get; } = new ManifestEmbeddedFileProvider(typeof(Alpha).Assembly, "assets");
    public Type Card => typeof(AlphaCard);
    public bool Wide => true;

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<ISearch, Finds>().AddSingleton<Costs>().AddHttpClient<AlphaClient>(c => c.BaseAddress = configuration.SelfAddress()).AddHttpMessageHandler<AccessTokenHandler>();

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/meals", () => new[] { "Roast chicken" });
        routes.MapGet("/v1/notes", async (NpgsqlDataSource data) =>
        {
            var notes = new List<string>();
            await using var c = data.CreateCommand("SELECT text FROM alpha.notes ORDER BY id");
            await using var r = await c.ExecuteReaderAsync();
            while (await r.ReadAsync()) notes.Add(r.GetString(0));
            return notes;
        });
        routes.MapPost("/v1/notes", async ([FromBody] string text, NpgsqlDataSource data) =>
        {
            await using var c = data.CreateCommand("INSERT INTO alpha.notes (text) VALUES ($1)");
            c.Parameters.Add(new NpgsqlParameter { Value = text });
            await c.ExecuteNonQueryAsync();
        });
        routes.MapPost("/notes/add", async ([FromForm] string text, AlphaClient api) =>
        {
            await api.AddAsync(text);
            return Results.LocalRedirect("/alpha/notes");
        });
        routes.MapGet("/fails", string () => throw new InvalidOperationException("secret detail"));
    }

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) =>
        Sql.RunAsync(services, "CREATE SCHEMA IF NOT EXISTS alpha; CREATE TABLE IF NOT EXISTS alpha.notes (id bigserial PRIMARY KEY, text text NOT NULL)", ct);

    private sealed class Finds : ISearch
    {
        public string Module => "alpha";
        public Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SearchHit>>("Roast chicken".Contains(words, StringComparison.OrdinalIgnoreCase) ? [new("Roast chicken", "Tonight", "/alpha/plan")] : []);
    }
}

/// <summary>Alpha's API, for its own pages.</summary>
public sealed class AlphaClient(HttpClient http)
{
    public async Task<List<string>> NotesAsync() => await http.GetFromJsonAsync<List<string>>("alpha/v1/notes") ?? [];
    public async Task AddAsync(string text) => (await http.PostAsJsonAsync("alpha/v1/notes", text)).EnsureSuccessStatusCode();
}

/// <summary>What Alpha's link to Beta reads: Beta's published view, on a connection of its own.</summary>
public sealed class Costs(NpgsqlDataSource data, IConfiguration configuration)
{
    public async Task<string?> OfAsync(string meal, CancellationToken ct)
    {
        await using var c = data.CreateCommand("SELECT amount, pg_sleep($2) FROM beta.costs_v1 WHERE meal = $1");
        c.Parameters.Add(new NpgsqlParameter { Value = meal });
        c.Parameters.Add(new NpgsqlParameter { Value = configuration.GetValue<double>("Alpha:Slow") });
        return await c.ExecuteScalarAsync(ct) as string;
    }
}

/// <summary>Money, open to adults only to start with.</summary>
public sealed class Beta(params string[] features) : IModule, IHasCard
{
    public ModuleInfo Info { get; } = new("beta", "Beta", "Money", "prospera", "light-dark(#9fdcb9,#63c492)",
        [new("/beta/week", "This week", "home"), new("/beta/costs", "Costs", "bank")], features.Length > 0 ? features : ["costs.v1"], AdultsOnly: true);

    public Type Card => typeof(BetaCard);

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<IAttention, Bills>();

    public void Map(IEndpointRouteBuilder routes) => routes.MapGet("/v1/costs", () => new[] { "$38" });

    public Task MigrateAsync(IServiceProvider services, CancellationToken ct) => Sql.RunAsync(services, """
        CREATE SCHEMA IF NOT EXISTS beta;
        CREATE TABLE IF NOT EXISTS beta.costs (meal text PRIMARY KEY, amount text NOT NULL);
        INSERT INTO beta.costs VALUES ('Roast chicken', '$38') ON CONFLICT DO NOTHING;
        CREATE OR REPLACE VIEW beta.costs_v1 AS SELECT meal, amount FROM beta.costs;
        """, ct);

    private sealed class Bills : IAttention
    {
        public string Module => "beta";
        public Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AttentionItem>>([new("Home insurance is due", "$214.60 on Thursday", "/beta/costs")]);
    }
}

internal static class Sql
{
    public static async Task RunAsync(IServiceProvider services, string sql, CancellationToken ct)
    {
        await using var c = services.GetRequiredService<NpgsqlDataSource>().CreateCommand(sql);
        await c.ExecuteNonQueryAsync(ct);
    }
}
