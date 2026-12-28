using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Notifications;

/// <summary>Wakes this container's own <see cref="HeardBackReader"/>, when it was this container that had the news. Each part that runs here has one of its own to wait for.</summary>
internal sealed class HeardBackBell(params string[] parts) : IDisposable
{
    public IReadOnlyList<string> Parts => parts;

    private readonly Dictionary<string, SemaphoreSlim> rung = parts.ToDictionary(p => p, _ => new SemaphoreSlim(0, 1));

    public void Ring()
    {
        foreach (var each in rung.Values)
        {
            try
            {
                each.Release();
            }
            catch (SemaphoreFullException)
            {
                // It's about to look already.
            }
        }
    }

    public Task WaitAsync(string part, TimeSpan most, CancellationToken ct) => rung[part].WaitAsync(most, ct);

    public void Dispose()
    {
        foreach (var each in rung.Values) each.Dispose();
    }
}

/// <summary>
/// What people did with what a part told them, for the part to be told (<see cref="IHearsBack"/>, ADR-0018). Written with the press itself, so a press neither waits for a part nor fails
/// because of one, and read by the container the part runs in.
/// </summary>
internal sealed class HeardBackQueue(HomeDbContext db, ModuleSet modules, HeardBackBell bell, TimeProvider clock)
{
    /// <summary>How long a part that keeps failing is asked again.</summary>
    public static readonly TimeSpan Tried = TimeSpan.FromDays(1);

    /// <summary>In the transaction the press is saved in. Only for a part that wants to know, and things it gave a name. Whether there was any: then <see cref="Wake"/>, once it's committed.</summary>
    public async Task<bool> AddAsync(Guid person, Did what, IReadOnlyList<AttentionKey> keys, CancellationToken ct)
    {
        var heard = keys.Where(k => k.About is not null && modules.Known.Any(m => m.Id == k.Part && m.HearsBack)).ToList();
        if (heard.Count == 0) return false;
        var now = clock.GetUtcNow();
        var (ids, parts, items) = (heard.Select(_ => Guid.CreateVersion7()).ToArray(), heard.Select(k => k.Part).ToArray(), heard.Select(k => k.Item).ToArray());
        var (abouts, occasions) = (heard.Select(k => k.About!).ToArray(), heard.Select(k => k.Occasion ?? "").ToArray());
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO home.heard_back (id, person_id, part, what, kind, about, occasion, at, tries, next_at)
            SELECT k.id, {person}, k.part, {(short)what}, (SELECT n.kind FROM home.notices n WHERE n.person_id = {person} AND n.part = k.part AND n.item = k.item LIMIT 1), k.about, k.occasion, {now}, 0, {now}
            FROM unnest({ids}, {parts}, {items}, {abouts}, {occasions}) AS k(id, part, item, about, occasion)
            """, ct);
        return true;
    }

    public void Wake() => bell.Ring();

    /// <summary>5 seconds, then twice as long each time, up to an hour.</summary>
    internal static TimeSpan Gap(int tries) => TimeSpan.FromSeconds(Math.Min(3600, 5 * Math.Pow(2, Math.Clamp(tries - 1, 0, 20))));
}

/// <summary>
/// Tells the parts that run here. It looks when this container had the news itself, and every few seconds for what another wrote. Each part is told by itself, so one that's slow keeps no other waiting. It isn't started where no part wants to know.
/// </summary>
internal sealed class HeardBackReader(IServiceScopeFactory scopes, PartsStore parts, HeardBackBell bell, TimeProvider clock, ILogger<HeardBackReader> log) : BackgroundService
{
    internal static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(bell.Parts.Select(p => ReadAsync(p, stoppingToken)));

    private async Task ReadAsync(string part, CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try
                {
                    while (await NextAsync(part, stoppingToken))
                    {
                        // Until there's none.
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Couldn't look for what to tell {Part}; trying again shortly", part);
                }

                await bell.WaitAsync(part, Idle, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down. What was being told is told again.
        }
    }

    /// <summary>Whether there was one for this part. It's held while the part is told, and deleted afterwards: a container that stops between the two leaves it to be told again.</summary>
    internal async Task<bool> NextAsync(string part, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The first about each thing for each person: what came later waits for it, even while another container has it.
        var news = await db.HeardBack.FromSql($"""
            SELECT h.* FROM home.heard_back h WHERE h.part = {part} AND h.next_at <= {now}
                AND NOT EXISTS (SELECT 1 FROM home.heard_back e WHERE e.person_id = h.person_id AND e.part = h.part AND e.about = h.about AND e.turn < h.turn)
            ORDER BY h.turn LIMIT 1 FOR UPDATE OF h SKIP LOCKED
            """).FirstOrDefaultAsync(ct);
        if (news is null) return false;
        if (now - news.At < HeardBackQueue.Tried)
        {
            try
            {
                await TellAsync(db, news, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                news.Tries++;
                news.NextAt = now + HeardBackQueue.Gap(news.Tries);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                log.LogWarning(e, "{Part} couldn't be told what someone did with a notice; trying again", news.Part);
                return true;
            }
        }
        else log.LogWarning("{Part} was never told what someone did with a notice: it failed for a day", news.Part);

        db.HeardBack.Remove(news);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task TellAsync(HomeDbContext db, HeardBackEntity news, CancellationToken ct)
    {
        var who = await db.People.AsNoTracking().Where(p => p.Id == news.PersonId)
            .Select(p => new { p.Subject, p.SignedInAsAdult, LetIn = db.PersonAccess.Where(a => a.PersonId == p.Id && a.What == news.Part).Select(a => (bool?)a.Allowed).FirstOrDefault() }).FirstOrDefaultAsync(ct);
        // Closed to them since, the part isn't told of them.
        if (who?.Subject is not { } subject || (await parts.AllAsync(ct)).GetValueOrDefault(news.Part) is not { On: true } part || !Notifier.MayOpen(part, who.SignedInAsAdult, who.LetIn)) return;
        await Telemetry.RoundAsync(news.Part, "heard back", async () =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Longest);
            // A scope of its own: what the part does is no part of the transaction this is held in.
            await using var scope = scopes.CreateAsyncScope();
            foreach (var hears in scope.ServiceProvider.GetServices<IHearsBack>().Where(h => h.Module == news.Part))
            {
                await hears.HeardAsync(new(news.Id, subject, (Did)news.What, news.Kind, news.About, news.Occasion, news.At), limit.Token);
            }
        });
    }
}
