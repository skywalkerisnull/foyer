using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Due;

/// <summary>Brings work that's due forward (<c>home.due</c>), and wakes this container's loop. Another container's sees it at its next look: in 5 seconds with somebody there, and otherwise in 30.</summary>
internal sealed class DueTimes(IServiceScopeFactory scopes, TimeProvider clock)
{
    private static readonly TimeSpan Noted = TimeSpan.FromHours(1);
    private readonly Lock turn = new();
    private TaskCompletionSource rung = New();
    private readonly Dictionary<Guid, DateTimeOffset> used = [];

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Done once something may be due sooner than was thought. Taken before looking, so nothing is missed between the two.</summary>
    public Task Rung
    {
        get
        {
            lock (turn) return rung.Task;
        }
    }

    public void Ring()
    {
        lock (turn)
        {
            rung.TrySetResult();
            rung = New();
        }
    }

    /// <summary>Something has changed in the home it's asked in that a part's work may go by: all of that home's runs at <paramref name="at"/>, or sooner.</summary>
    /// <param name="part">Null for what the whole home goes by, such as its settings, its people and what they may do.</param>
    public async Task TouchAsync(string? part, DateTimeOffset at, CancellationToken ct)
    {
        var its = CurrentHome.Id;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await ForwardAsync(db, db.Due.Where(d => d.HouseholdId == its && !d.Tidy && (part == null || d.Part == part)), at, ct);
        Ring();
    }

    /// <summary>One piece of work has more to do at <paramref name="at"/>, which the caller is saving in its own transaction. Then <see cref="Ring"/>, once that's committed.</summary>
    public async Task NoLaterThanAsync(HomeDbContext db, string part, string job, DateTimeOffset at, CancellationToken ct)
    {
        var its = CurrentHome.Id;
        // One that's under way may have looked already, whenever it's due.
        await db.Due.Where(d => d.HouseholdId == its && d.Part == part && d.Job == job && (d.At > at || d.TakenUntil != null)).ExecuteUpdateAsync(d => d.SetProperty(x => x.At, x => x.At < at ? x.At : at).SetProperty(x => x.Turn, x => x.Turn + 1), ct);
    }

    /// <summary>Each piece of work has its row in each of these homes, and one of the installation's own has one. What's new is due now.</summary>
    public async Task AddAsync(HomeDbContext db, IEnumerable<IDueWork> work, IReadOnlyList<Guid> homes, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.InsertAllMissingAsync(work.SelectMany(w => w.OfInstallation ? new Guid?[] { null } : homes.Select(h => (Guid?)h), (w, h) => new DueEntity { Id = Guid.CreateVersion7(), HouseholdId = h, Part = w.Part, Job = w.Name, Tidy = w.IsTidy, At = now }), ct);
        Ring();
    }

    /// <summary>In one order, so two at once wait for each other and don't lock each other out.</summary>
    internal static async Task ForwardAsync(HomeDbContext db, IQueryable<DueEntity> which, DateTimeOffset at, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ids = await which.OrderBy(d => d.Id).ForUpdate().Select(d => d.Id).ToListAsync(ct);
        await db.Due.Where(d => ids.Contains(d.Id)).ExecuteUpdateAsync(d => d.SetProperty(x => x.At, x => x.At < at ? x.At : at).SetProperty(x => x.Turn, x => x.Turn + 1), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Somebody is using their home. It's written down once an hour; one that nobody had used for a day has all its work looked at, as that had been left alone, and is cleared up in the coming night.</summary>
    public async Task UsedAsync(CancellationToken ct)
    {
        var (now, its) = (clock.GetUtcNow(), CurrentHome.Id);
        lock (turn)
        {
            if (used.TryGetValue(its, out var last) && now - last < Noted) return;
            used[its] = now;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var (hour, day) = (now - Noted, now - DueLoop.UsedFor);
        var back = await db.Households.Where(h => h.Id == its && (h.UsedAt == null || h.UsedAt < day)).ExecuteUpdateAsync(h => h.SetProperty(x => x.UsedAt, now), ct) == 1;
        if (back)
        {
            // Clearing up that was done while it was quiet isn't due for a month. It's for the coming night again.
            var night = new Moments(now);
            night.LookAgainTonight(scope.ServiceProvider.GetRequiredService<IZones>().Home);
            await ForwardAsync(db, db.Due.Where(d => d.HouseholdId == its && d.Tidy), night.Next!.Value, ct);
            await TouchAsync(null, now, ct);
        }
        else await db.Households.Where(h => h.Id == its && h.UsedAt < hour).ExecuteUpdateAsync(h => h.SetProperty(x => x.UsedAt, now), ct);
    }
}
