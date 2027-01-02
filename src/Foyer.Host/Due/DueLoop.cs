using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Due;

/// <summary>
/// Runs what's due (<see cref="IDueWork"/>) of the parts in this container, for every home, from one list (<c>home.due</c>, ADR-0030): one short question each time it looks, and none about what isn't due. A row is taken for two minutes,
/// so of two containers one runs it, and one that stops in the middle is made up for. Whatever is changed while it runs has it run again (<see cref="DueEntity.Turn"/>).
/// </summary>
internal sealed class DueLoop(IServiceScopeFactory scopes, DueTimes due, Presence presence, TimeProvider clock, IHostApplicationLifetime host, ILogger<DueLoop> log) : BackgroundService
{
    /// <summary>At once, in one container. A slow one holds up none but when all are.</summary>
    private const int Most = 4;
    internal static readonly TimeSpan Taken = TimeSpan.FromMinutes(2), UsedFor = TimeSpan.FromDays(1);
    /// <summary>However far off the next time is said to be: a home that's used is looked through each hour, in case something was missed, and one that isn't each month.</summary>
    private static readonly TimeSpan Hourly = TimeSpan.FromHours(1), Monthly = TimeSpan.FromDays(30);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(5), Away = TimeSpan.FromSeconds(30), LongestAgain = TimeSpan.FromMinutes(15), Least = TimeSpan.FromSeconds(1), Ending = TimeSpan.FromSeconds(5);
    private string[] mine = [];

    private sealed record Row(Guid Id, Guid? Household, string Part, string Job, long Turn, int Failures, bool Used)
    {
        public DateTimeOffset Until { get; set; }
    }

    private static string KeyOf(IDueWork work) => $"{work.Part}/{work.Name}";

    protected override Task ExecuteAsync(CancellationToken stopping) => BackgroundWork.UntilStoppedAsync(WorkAsync(stopping), stopping);

    private async Task WorkAsync(CancellationToken stopping)
    {
        // Looking is for every home at once. What Foyer was started in goes no further than here.
        using var nobody = CurrentHome.None();
        // A part's work may ask Foyer's own API, which has to be there first: a client that's made before then may be no good from then on.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (host.ApplicationStarted.Register(started.SetResult)) await started.Task.WaitAsync(stopping);
        var running = new List<Task>();
        var (begun, failing) = (false, false);
        try
        {
            while (true)
            {
                stopping.ThrowIfCancellationRequested();
                var rung = due.Rung;
                running.RemoveAll(r => r.IsCompleted);
                var wait = Away;
                try
                {
                    if (!begun) await BeginAsync(stopping);
                    begun = true;
                    if (mine.Length == 0) return;
                    var now = clock.GetUtcNow();
                    var next = await NextAsync(stopping);
                    failing = false;
                    wait = presence.Keep(Look);
                    if (next <= now && running.Count < Most)
                    {
                        var rows = await TakeAsync(Most - running.Count, stopping);
                        running.AddRange(rows.Select(r => RunAsync(r, stopping)));
                        if (rows.Count > 0) continue;
                        // Somebody is just touching it.
                        wait = TimeSpan.FromMilliseconds(250);
                    }
                    else if (next > now && next - now < wait) wait = next.Value - now;
                }
                catch (Exception e) when (!stopping.IsCancellationRequested)
                {
                    if (!failing) log.LogWarning(e, "Couldn't see what's due; trying again shortly");
                    failing = true;
                }

                using var enough = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                // Never quite nothing, as a timer may be early.
                await Task.WhenAny(rung, Task.Delay(wait + TimeSpan.FromMilliseconds(20), clock, enough.Token));
                await enough.CancelAsync();
            }
        }
        finally
        {
            await Task.WhenAll(running);
        }
    }

    /// <summary>Every piece of work here has its row, and is due now: what came due while nothing ran, and what a new version goes by.</summary>
    internal async Task BeginAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, now) = (scope.ServiceProvider.GetRequiredService<HomeDbContext>(), clock.GetUtcNow());
        var work = scope.ServiceProvider.GetServices<IDueWork>().ToList();
        mine = [.. work.Select(KeyOf)];
        if (mine.Length == 0) return;
        var homes = await db.Households.Select(h => h.Id).ToListAsync(ct);
        await db.InsertAllMissingAsync(work.SelectMany(w => w.OfInstallation ? new Guid?[] { null } : homes.Select(h => (Guid?)h), (w, h) => new DueEntity { Id = Guid.CreateVersion7(), HouseholdId = h, Part = w.Part, Job = w.Name, Tidy = w.IsTidy, At = now }), ct);
        string[] tidy = [.. work.Where(w => w.IsTidy).Select(KeyOf)];
        await db.Due.Where(d => mine.Contains(d.Part + "/" + d.Job) && d.Tidy != tidy.Contains(d.Part + "/" + d.Job)).ExecuteUpdateAsync(d => d.SetProperty(x => x.Tidy, x => !x.Tidy), ct);
        await DueTimes.ForwardAsync(db, db.Due.Where(d => mine.Contains(d.Part + "/" + d.Job)), now, ct);
    }

    /// <summary>When there's next something for this container: one it can take, or one that whoever has it may have left.</summary>
    private async Task<DateTimeOffset?> NextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Due.Where(d => mine.Contains(d.Part + "/" + d.Job))
            .MinAsync(d => (DateTimeOffset?)(d.TakenUntil != null && d.TakenUntil > d.At ? d.TakenUntil.Value : d.At), ct);
    }

    /// <summary>The longest due, whosever they are.</summary>
    private async Task<IReadOnlyList<Row>> TakeAsync(int most, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, now) = (scope.ServiceProvider.GetRequiredService<HomeDbContext>(), clock.GetUtcNow());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Due.Where(d => mine.Contains(d.Part + "/" + d.Job) && d.At <= now && (d.TakenUntil == null || d.TakenUntil <= now)).OrderBy(d => d.At).ThenBy(d => d.Id).Take(most).ForUpdateSkippingHeld().ToListAsync(ct);
        if (rows.Count == 0) return [];
        // To the second, as the database keeps less of a moment than is known here, and this is what says whose it is.
        var until = Second(now + Taken);
        foreach (var row in rows) row.TakenUntil = until;
        await db.SaveChangesAsync(ct);
        var (homes, since) = (rows.Select(r => r.HouseholdId).OfType<Guid>().Distinct().ToList(), now - UsedFor);
        var used = homes.Count == 0 ? [] : await db.Households.Where(h => homes.Contains(h.Id) && h.UsedAt > since).Select(h => h.Id).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return [.. rows.Select(r => new Row(r.Id, r.HouseholdId, r.Part, r.Job, r.Turn, r.Failures, r.HouseholdId is not { } home || used.Contains(home)) { Until = until })];
    }

    private static DateTimeOffset Second(DateTimeOffset at) => new(at.UtcTicks - at.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private async Task RunAsync(Row row, CancellationToken stopping)
    {
        // The loop goes on to the next.
        await Task.Yield();
        var moments = new Moments(clock.GetUtcNow(), row.Used);
        try
        {
            var (tidy, rest) = (false, TimeSpan.Zero);
            await InHomeAsync(row.Household, async services =>
            {
                var work = services.GetServices<IDueWork>().First(w => w.Part == row.Part && w.Name == row.Job);
                (tidy, rest) = (work.IsTidy, work.Rest);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                var (its, began) = (Telemetry.RoundAsync(row.Part, row.Job, () => work.RunAsync(moments, limit.Token)), clock.GetTimestamp());
                while (await Task.WhenAny(its, Task.Delay(Taken / 2, clock, limit.Token)) != its)
                {
                    if (stopping.IsCancellationRequested)
                    {
                        // Not given back while it's still at it, or the next would begin beside it.
                        await its.WaitAsync(Ending, clock, CancellationToken.None);
                        break;
                    }

                    // Kept for as long as it goes on. Lost, somebody else has it, and two would be at the same.
                    if (clock.GetElapsedTime(began) < work.Longest && await KeepAsync(row, stopping)) continue;
                    await limit.CancelAsync();
                    _ = its.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw new TimeoutException($"It went on for longer than {work.Longest}, or was taken over.");
                }

                await its;
                await limit.CancelAsync();
            });
            var (now, longest) = (clock.GetUtcNow(), row.Used && !tidy ? Hourly : Monthly);
            var at = moments.Next is { } next && next < now + longest ? next : now + longest;
            if (at < now + Least) at = now + Least;
            await DoneAsync(row, at, failures: 0, rest > TimeSpan.Zero ? at < now + rest ? at : now + rest : null);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Left as it was, for whoever's next.
            await DoneAsync(row, null, row.Failures);
        }
        catch (Exception e)
        {
            var again = TimeSpan.FromMinutes(Math.Min(LongestAgain.TotalMinutes, Math.Pow(2, Math.Min(row.Failures, 10))));
            log.LogWarning(e, "{Part}'s {Job} couldn't be done; trying again in {Minutes} minutes", row.Part, row.Job, again.TotalMinutes);
            await DoneAsync(row, clock.GetUtcNow() + again, row.Failures + 1);
        }

        due.Ring();
    }

    /// <summary>The one place a home is opened for its work: the row's, never one that's looked up. The installation's own work is in none, and says so for each home it asks about.</summary>
    private async Task InHomeAsync(Guid? household, Func<IServiceProvider, Task> work)
    {
        using var here = household is { } home ? CurrentHome.Be(home) : CurrentHome.None();
        await using var scope = scopes.CreateAsyncScope();
        // As a request does: nobody may have used this home since Foyer started.
        if (household is not null) await scope.ServiceProvider.GetRequiredService<HouseholdSettings>().KnowAsync(CancellationToken.None);
        await work(scope.ServiceProvider);
    }

    private async Task<bool> KeepAsync(Row row, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (was, until) = (row.Until, Second(clock.GetUtcNow() + Taken));
        row.Until = until;
        return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Due.Where(d => d.Id == row.Id && d.TakenUntil == was).ExecuteUpdateAsync(d => d.SetProperty(x => x.TakenUntil, until), ct) == 1;
    }

    /// <summary>Gives it back, with its next time where nothing was changed meanwhile: otherwise it's still due. One that somebody took over is theirs to say.</summary>
    /// <param name="next">Null to leave it as it was.</param>
    /// <param name="failures">In a row.</param>
    /// <param name="rested">It isn't taken before this, whatever is changed.</param>
    private async Task DoneAsync(Row row, DateTimeOffset? next, int failures, DateTimeOffset? rested = null)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HomeDbContext>().Due.Where(d => d.Id == row.Id && d.TakenUntil == row.Until).ExecuteUpdateAsync(d => d
                .SetProperty(x => x.At, x => x.Turn == row.Turn && next != null ? next.Value : x.At).SetProperty(x => x.TakenUntil, rested).SetProperty(x => x.Failures, failures), CancellationToken.None);
        }
        catch (Exception e)
        {
            // It's free again once its two minutes are over.
            log.LogWarning("Couldn't say when {Part}'s {Job} is next due: {Why}", row.Part, row.Job, e.GetType().Name);
        }
    }
}
