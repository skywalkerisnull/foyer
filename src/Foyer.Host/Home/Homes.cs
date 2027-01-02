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

    /// <summary>The one home there is, which every address leads to.</summary>
    public Guid One => one ?? throw new InvalidOperationException("Foyer hasn't started yet: it isn't known which home is here.");

    /// <summary>For what's the whole installation's and has to ask each home. One that's missing here would have its files taken for nobody's.</summary>
    public IReadOnlyList<Guid> All => [One, .. more.Keys];

    public bool Has(Guid home) => home == One || more.ContainsKey(home);

    /// <summary>Whether there's nothing to tell apart. Then nobody is asked which home, and nothing is looked up for it.</summary>
    public bool OnlyOne => more.IsEmpty;

    /// <summary>
    /// What a phone or a browser keeps a home's things by: its id, and for any but the first what goes behind the name of each thing kept. The first home's keep the names they had when it was the only
    /// one, so nothing that's saved is lost, and the version before finds it.
    /// </summary>
    public string NameOnDevices(Guid home, System.Security.Claims.ClaimsPrincipal user) => home == One ? home.ToString() : $"{home} .{home:N}.{SignInKey.Of(user)}";

    /// <summary>A second is refused. Before that changes, nothing may be begun in the one home as Foyer starts (StartFoyerAsync).</summary>
    public void Is(Guid home) => one = one is null || one == home ? home : throw new InvalidOperationException("There's a home here already, and Foyer can't hold a second yet.");

    /// <summary>The home that what comes from outside is for, where it needn't be asked: the only one. Null when there are several, and the sign-in says it.</summary>
    public Guid? Told(HttpRequest request) => told?.Invoke(request) is { } said && Has(said) ? said : OnlyOne ? One : null;

    /// <summary>For tests alone, so that what keeps homes apart can be tried before Foyer may hold two: a unit test fails if anything of Foyer's own calls this.</summary>
    /// <param name="by">Which home a request is for. Null, or one that isn't here, leaves it to the sign-in.</param>
    internal void HoldMoreInTests(Func<HttpRequest, Guid?> by) => told = by;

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
    }
}
