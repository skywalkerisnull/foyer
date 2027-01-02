using System.Globalization;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.Host.TakingHome;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <summary>
/// Deletes homes that were closed once their days are up (ADR-0028, section 11), when the server's files turn that on. First each part is asked whether it can; if one can't, nothing goes anywhere. Then the home is marked,
/// outside the database and in it, and from then on it can't be opened again. Then each part's files and rows, then Foyer's own, then it's counted, and its line in the list of homes goes last: while that's there, it isn't done.
/// </summary>
internal sealed class HomeDeleting(IServiceScopeFactory scopes, PartDeletes parts, ModuleSet modules, Homes homes, DeletedMarks marks, ClosedHomes closed, HomeExports exports, IConfiguration configuration, TimeProvider clock, ILogger<HomeDeleting> log)
{
    /// <summary>What was last said of why not, so that it isn't said every minute.</summary>
    private string? said;

    /// <summary>Only the server's files say so, as it can't be undone. Off stops one that's half done too.</summary>
    public bool IsOn { get; } = bool.TryParse(configuration[DeletedMarks.Section + ":On"], out var on) && on;

    /// <summary>What's marked is known to both places, and what's here of it goes, before anybody is answered. It can't be opened meanwhile: a home that's marked is shut (<see cref="ClosedGate"/>).</summary>
    public async Task AtStartAsync(CancellationToken ct)
    {
        await InAsync(db => marks.UniteAsync(db, ct));
        closed.Forget();
        await GoOnAsync(ct);
        if (!await InAsync(db => db.Households.AnyAsync(h => h.Id == homes.One, ct))) throw new InvalidOperationException("The one home in this database was deleted, and now is again. Start Foyer once more, and it begins with a new one.");
    }

    public async Task RoundAsync(CancellationToken ct)
    {
        if (!IsOn) return;
        var now = clock.GetUtcNow();
        foreach (var due in await InAsync(db => db.Households.Where(h => h.ClosedAt != null && h.DeletesAt <= now && !db.DeletedHomes.Any(d => d.Home == h.Id)).Select(h => h.Id).ToListAsync(ct)))
        {
            if (await CanAsync(due, ct)) await MarkAsync(due, ct);
        }

        await GoOnAsync(ct);
    }

    /// <summary>Those that are marked and still here.</summary>
    private async Task GoOnAsync(CancellationToken ct)
    {
        var here = await InAsync(db => db.Households.Where(h => db.DeletedHomes.Any(d => d.Home == h.Id)).Select(h => h.Id).ToListAsync(ct));
        if (here.Count > 0 && !IsOn)
        {
            log.LogWarning("{Count} deleted homes are still in this database, as from a backup. They're shut, and stay until Deleting__On is true.", here.Count);
            return;
        }

        foreach (var home in here)
        {
            try
            {
                if (await CanAsync(home, ct)) await DeleteAsync(home, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError("A home couldn't be deleted whole. It's shut, and it's gone on with in a minute. {Why}", e is FilesAwayException or StillThereException ? e.Message : e.GetType().Name);
            }
        }
    }

    /// <summary>Asked of every part before the first row goes, and again each time it's gone on with.</summary>
    internal async Task<IReadOnlyList<string>> WhyNotAsync(Guid home, CancellationToken ct)
    {
        using var _ = CurrentHome.Be(home);
        List<string> why = [];
        if (!marks.AreOutside && await InAsync(db => db.Households.CountAsync(ct)) > 1) why.Add("There's more than one home, and no place outside the database to keep which are deleted (Deleting__Store, or a volume at " + DeletedMarks.UsualFolder + ").");
        why.AddRange(await InAsync(db => HomesRows.LookAsync(db, HomeDbContext.Schema, ct)));
        var installed = modules.Known.Where(m => modules.IsInstalled(m.Id)).Select(m => m.Id).ToList();
        foreach (var part in installed)
        {
            try
            {
                why.AddRange(await parts.LookAsync(part, ct));
            }
            catch (HttpRequestException)
            {
                why.Add($"{part} didn't answer.");
            }
        }

        // One that ran here once has its tables still, and nobody here who knows them.
        why.AddRange((await InAsync(db => HomesRows.LeftAsync(db, ct))).Where(l => l.Schema != HomeDbContext.Schema && !installed.Contains(l.Schema)).Select(l => l.Schema).Distinct().Select(s => $"{s} has records of it, and isn't running here."));
        return why;
    }

    private async Task<bool> CanAsync(Guid home, CancellationToken ct)
    {
        var why = string.Join(" ", await WhyNotAsync(home, ct));
        if (why.Length > 0 && why != said) log.LogWarning("A closed home's days are up, and nothing of it was deleted. {Why}", why);
        said = why;
        return why.Length == 0;
    }

    /// <summary>Outside first. Held meanwhile, so it's either opened again or deleted.</summary>
    private async Task MarkAsync(Guid home, CancellationToken ct)
    {
        await InAsync(async db =>
        {
            var now = clock.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.Households.Where(h => h.Id == home && h.ClosedAt != null && h.DeletesAt <= now).ForUpdate().SingleOrDefaultAsync(ct) is null) return false;
            await marks.AddOutsideAsync(home, now, ct);
            db.DeletedHomes.Add(new() { Home = home, At = now });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        });
        closed.Forget();
    }

    private async Task DeleteAsync(Guid home, CancellationToken ct)
    {
        using var _ = CurrentHome.Be(home);
        var gone = 0L;
        foreach (var part in modules.Known.Where(m => modules.IsInstalled(m.Id))) gone += await parts.DeleteAsync(part.Id, ct);
        foreach (var export in await InAsync(db => db.Exports.Select(e => e.Id).ToListAsync(ct))) await exports.RemoveAsync(export, ct);
        gone += await InAsync(db => HomesRows.DeleteAsync(db, HomeDbContext.Schema, ct));
        if (await InAsync(db => HomesRows.LeftAsync(db, ct)) is { Count: > 0 } left) throw new StillThereException(left);
        await InAsync(db => db.Households.Where(h => h.Id == home).ExecuteDeleteAsync(ct));
        log.LogInformation("A home that was closed is deleted: {Rows} rows, and its files.", gone);
    }

    private async Task<T> InAsync<T>(Func<HomeDbContext, Task<T>> ask)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<HomeDbContext>());
    }

    /// <summary>Said by table and number alone.</summary>
    private sealed class StillThereException(IReadOnlyList<(string Schema, string Table, long Rows)> left)
        : Exception("Still there: " + string.Join(", ", left.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Schema}.{l.Table} {l.Rows}"))));
}

/// <summary>The front's. To be one of what's due once one loop does that (ADR-0030).</summary>
internal sealed class HomeDeletingWatch(HomeDeleting deleting, Homes homes, TimeProvider clock, ILogger<HomeDeletingWatch> log) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => deleting.IsOn ? BackgroundWork.UntilStoppedAsync(GoOnAsync(stoppingToken), stoppingToken) : Task.CompletedTask;

    private async Task GoOnAsync(CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(Look, clock, ct);
            try
            {
                using var _ = CurrentHome.Be(homes.One);
                await Telemetry.RoundAsync("home", "delete closed homes", () => deleting.RoundAsync(ct));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Couldn't look for closed homes whose days are up; trying again in a minute. {Why}", e.GetType().Name);
            }
        }
    }
}
