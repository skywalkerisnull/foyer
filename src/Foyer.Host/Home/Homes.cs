using System.Collections.Concurrent;
using Foyer.Host.Data;
using Foyer.Host.Due;

namespace Foyer.Host.Home;

/// <summary>Which homes are here: one, until Foyer can hold more (ADR-0028). Known before anything is answered.</summary>
internal sealed class Homes
{
    private readonly ConcurrentDictionary<Guid, bool> more = [];
    private Func<HttpRequest, Guid?>? told;
    private Guid? one;
    private bool unheld;

    /// <summary>The one home there is, which every address leads to.</summary>
    public Guid One => one ?? throw new InvalidOperationException("Foyer hasn't started yet: it isn't known which home is here.");

    /// <summary>For what's the whole installation's and has to ask each home. One that's missing here would have its files taken for nobody's.</summary>
    public IReadOnlyList<Guid> All => [One, .. more.Keys];

    public bool Has(Guid home) => home == One || more.ContainsKey(home);

    /// <summary>A second is refused. Before that changes, nothing may be begun in the one home as Foyer starts (StartFoyerAsync).</summary>
    public void Is(Guid home) => one = one is null || one == home ? home : throw new InvalidOperationException("There's a home here already, and Foyer can't hold a second yet.");

    /// <summary>The home that what comes from outside is for. Until the sign-in says (step 15 of docs/design/homes-apart.md), that's the one there is.</summary>
    public Guid For(HttpRequest request) => told?.Invoke(request) is { } said && Has(said) ? said : One;

    /// <summary>Why there can be no more than one: the database doesn't keep homes apart for whoever Foyer is connected as (ADR-0028, section 3). Null when it does.</summary>
    public string? WhyOne { get; private set; } = "Foyer hasn't started yet.";

    /// <summary>Looked at each time Foyer starts, once the tables are as they should be.</summary>
    public async Task MayHoldMoreAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var asking = await services.GetRequiredService<Npgsql.NpgsqlDataSource>().OpenConnectionAsync(ct);
        WhyOne = await HomePolicies.WhyOneHomeAsync(asking, services.GetRequiredService<HomesTables>().BySchema, ct);
    }

    /// <summary>For tests alone, so that what keeps homes apart can be tried before Foyer may hold two: a unit test fails if anything of Foyer's own calls this.</summary>
    /// <param name="by">Which home a request is for. Null, or one that isn't here, is the first.</param>
    /// <param name="unheld">Even where no policy holds Foyer, to try the filter by itself.</param>
    internal void HoldMoreInTests(Func<HttpRequest, Guid?> by, bool unheld = true) => (told, this.unheld) = (by, unheld);

    /// <summary>Makes a home, with the first rows of each part that runs here. Until it has them all nothing is answered for it. Refused, except in tests.</summary>
    public async Task<Guid> BeginAsync(IServiceProvider services, string name, CancellationToken ct)
    {
        OnlyInTests();
        var home = Guid.CreateVersion7();
        using (CurrentHome.None())
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            db.Households.Add(new HouseholdEntity { Id = home, Name = name, CreatedAt = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }

        await BeginPartsAsync(services, home, ct);
        return home;
    }

    /// <summary>The first rows of each part that runs here, in a home that's been made: in a part's own container, and again where that stopped half way.</summary>
    public async Task BeginPartsAsync(IServiceProvider services, Guid home, CancellationToken ct)
    {
        OnlyInTests();
        using var said = CurrentHome.Be(home);
        await using var scope = services.CreateAsyncScope();
        foreach (var part in scope.ServiceProvider.GetServices<IBeginsAHome>()) await part.BeginAsync(ct);
        more[home] = true;
        // Last, as its work may ask Foyer itself, which answers from now on.
        var work = scope.ServiceProvider.GetServices<IDueWork>().ToList();
        if (work.Count > 0) await scope.ServiceProvider.GetRequiredService<DueTimes>().AddAsync(scope.ServiceProvider.GetRequiredService<HomeDbContext>(), work, [home], ct);
    }

    private void OnlyInTests()
    {
        if (told is null) throw new InvalidOperationException("There's a home here already, and Foyer can't hold a second yet.");
        if (WhyOne is { } why && !unheld) throw new InvalidOperationException("There can be only one home here. " + why);
    }
}
