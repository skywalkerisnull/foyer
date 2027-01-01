using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tablinum.Bins;
using Tablinum.Contracts.Things.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Upkeep;

namespace Tablinum.Things;

/// <summary>
/// The house when the household moves (Foyer's ADR-0027). Things that stay or are sold keep their papers and history with the old home, and their jobs stop. So do jobs that are for no thing, as they
/// were the old house's, and its bins, which are its council's. Everything that comes goes on as it was.
/// </summary>
internal sealed class HouseMove(TablinumDbContext db, INotifier notifier, ISettings settings, HomeClock clock) : IMovesHome
{
    public string Module => TablinumModule.Id;

    /// <summary>People who do work are asked about together.</summary>
    public const string TradesRoom = "People you call";

    /// <summary>What's likely: gutters and the lawn stay.</summary>
    public static MovingWay Guess(ThingKind kind) => kind is ThingKind.Building or ThingKind.Outdoors ? MovingWay.Stays : MovingWay.Unsaid;

    public async Task<IReadOnlyList<MovingThing>> ThingsAsync(HomeMove move, CancellationToken ct)
    {
        var said = await db.MovingAnswersAsync(move, ct);
        var things = await db.Things.AsNoTracking().OrderBy(t => t.Name).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Name, t.Place, t.Kind, Papers = t.Papers.Count, Jobs = t.Jobs.Count(j => !(j.Once && j.NextDue == null)) }).ToListAsync(ct);
        var trades = await db.Trades.AsNoTracking().OrderBy(t => t.Name).ThenBy(t => t.Id).Select(t => new { t.Id, t.Name, t.Does }).ToListAsync(ct);
        return
        [
            .. things.Select(t => new MovingThing(t.Id.ToString(), t.Name, About(t.Papers, t.Jobs), t.Place, said.GetValueOrDefault(t.Id), Guess((ThingKind)t.Kind))),
            .. trades.Select(t => new MovingThing(t.Id.ToString(), t.Name, t.Does, TradesRoom, said.GetValueOrDefault(t.Id), Kept: true)),
        ];
    }

    /// <summary>"3 papers, 1 job".</summary>
    public static string About(int papers, int jobs) => string.Join(", ", new[] { Count(papers, "paper"), Count(jobs, "job") }.Where(c => c.Length > 0));

    private static string Count(int n, string of) => n == 0 ? "" : $"{n.ToString(CultureInfo.InvariantCulture)} {of}{(n == 1 ? "" : "s")}";

    public async Task SayAsync(HomeMove move, IReadOnlyDictionary<string, MovingWay> said, CancellationToken ct) =>
        await db.SayMovingAsync(move, said, [.. await db.Things.Select(t => t.Id).ToListAsync(ct), .. await db.Trades.Select(t => t.Id).ToListAsync(ct)], ct);

    public async Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct)
    {
        var all = await ThingsAsync(move, ct);
        var left = all.Where(t => !t.Kept && Leaves(t)).Select(t => Guid.Parse(t.Id)).ToList();
        var jobs = await db.Jobs.AsNoTracking().Where(j => !(j.Once && j.NextDue == null)).Select(j => new { j.Name, j.ThingId, Also = j.Also.Select(a => a.ThingId).ToList() }).ToListAsync(ct);
        var stop = jobs.Where(j => j.ThingId is not { } thing || (left.Contains(thing) && j.Also.All(left.Contains))).Select(j => j.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
        List<MovingChange> changes = [];
        foreach (var (way, after) in ((MovingWay, string)[])[(MovingWay.Stays, $"Kept under {move.From}"), (MovingWay.Gone, $"Kept under {move.From}")])
            if (all.Where(t => !t.Kept && t.Way == way).Select(t => t.Name).ToList() is { Count: > 0 } names) changes.Add(new($"{Count(names.Count, "thing")} {(way == MovingWay.Stays ? names.Count == 1 ? "that stays" : "that stay" : "sold or gone")}", "In your list", after, Some(names) + " With their papers and history."));
        if (stop.Count > 0) changes.Add(new($"{Count(stop.Count, "job")}", "Going", $"{(stop.Count == 1 ? "Stops" : "Stop")}", Some(stop)));
        if (jobs.Count - stop.Count is > 0 and var on) changes.Add(new($"{Count(on, "job")} on what you’re taking", "Going", "Carry on"));
        if (all.Where(t => t.Kept && Leaves(t)).Select(t => t.Name).ToList() is { Count: > 0 } trades) changes.Add(new(trades.Count == 1 ? "1 person you call" : $"{trades.Count} people you call", "In your list", $"Kept under {move.From}", Some(trades)));
        if (await db.Bins.CountAsync(ct) is > 0 and var bins) changes.Add(new(Count(bins, "bin"), "On your calendar", $"{(bins == 1 ? "Stops" : "Stop")}", "Another council has its own days. You say them when you know them."));
        return new(changes, ["Every paper and photo", "What you have left of filters, batteries and the like"]);
    }

    /// <summary>"Gutters, pest control and 3 more."</summary>
    public static string Some(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0] + ".",
        <= 3 => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}.",
        _ => $"{names[0]}, {names[1]} and {names.Count - 2} more.",
    };

    private static bool Leaves(MovingThing thing) => thing.Way is MovingWay.Stays or MovingWay.Gone;

    public async Task SwitchAsync(HomeMove move, CancellationToken ct)
    {
        List<Guid> stopped = [];
        var bins = 0;
        await db.ChangeOverAsync(move, async () =>
        {
            var (id, at) = (move.Id, move.SwitchedAt!.Value);
            var all = await ThingsAsync(move, ct);
            // What's been added since they moved is the new home's.
            var said = all.Where(t => !t.Kept && Leaves(t)).Select(t => Guid.Parse(t.Id)).ToList();
            // Held, as deleting one holds it: nobody finishes a job of it meanwhile.
            var left = await db.Things.Where(t => said.Contains(t.Id) && t.CreatedAt <= at).OrderBy(t => t.Id).ForUpdate().Select(t => t.Id).ToListAsync(ct);
            // A round of several things goes on for those that come.
            foreach (var round in await db.Jobs.Where(j => j.ThingId != null && left.Contains(j.ThingId.Value) && j.RoomId == null && j.Also.Any(a => !left.Contains(a.ThingId))).OrderBy(j => j.Id).ForUpdate().ToListAsync(ct))
            {
                var next = await db.JobThings.Where(a => a.JobId == round.Id && !left.Contains(a.ThingId)).OrderBy(a => a.Thing.Name).ThenBy(a => a.ThingId).FirstAsync(ct);
                db.RoundsBeforeMove.Add(new() { MoveId = id, JobId = round.Id, ThingId = round.ThingId!.Value });
                db.JobThings.Remove(next);
                (round.ThingId, round.Revision) = (next.ThingId, round.Revision + 1);
            }

            await db.SaveChangesAsync(ct);
            stopped = await db.Jobs.Where(j => j.CreatedAt <= at && (j.ThingId == null || left.Contains(j.ThingId.Value))).Select(j => j.Id).ToListAsync(ct);
            await db.Jobs.Where(j => stopped.Contains(j.Id)).ExecuteUpdateAsync(j => j.SetProperty(x => x.LeftWith, id), ct);
            await db.Rooms.Where(r => left.Contains(r.ThingId)).ExecuteUpdateAsync(r => r.SetProperty(x => x.LeftWith, id), ct);
            // Before the work, which says whether a paper about no thing was this house's.
            await db.Papers.Where(p => p.ThingId == null ? p.AddedAt <= at : left.Contains(p.ThingId.Value)).ExecuteUpdateAsync(p => p.SetProperty(x => x.LeftWith, id), ct);
            await db.Work.Where(w => w.ThingId == null ? w.RecordedAt <= at : left.Contains(w.ThingId.Value)).ExecuteUpdateAsync(w => w.SetProperty(x => x.LeftWith, id), ct);
            var trades = all.Where(t => t.Kept && Leaves(t)).Select(t => Guid.Parse(t.Id)).ToList();
            await db.Trades.Where(t => trades.Contains(t.Id)).ExecuteUpdateAsync(t => t.SetProperty(x => x.LeftWith, id), ct);
            var day = (short)settings.Get(BinSettings.Day);
            bins = await db.Bins.Where(b => b.CreatedAt <= at).ExecuteUpdateAsync(b => b.SetProperty(x => x.LeftWith, id).SetProperty(x => x.LeftDay, day), ct);
            await db.Things.Where(t => left.Contains(t.Id)).ExecuteUpdateAsync(t => t.SetProperty(x => x.LeftWith, id), ct);
        }, ct);
        foreach (var job in stopped) await notifier.WithdrawAsync(TablinumModule.Id, Reminders.About(job.ToString()), ct: CancellationToken.None);
        if (bins == 0) return;
        foreach (var on in new[] { clock.Today, clock.Today.AddDays(1) })
        {
            await notifier.WithdrawAsync(TablinumModule.Id, BinWords.About(on), ct: CancellationToken.None);
            await notifier.WithdrawAsync(TablinumModule.Id, BinWords.AboutIn(on), ct: CancellationToken.None);
        }
    }

    public Task TakeBackAsync(HomeMove move, CancellationToken ct) => db.PutBackAsync(move, async () =>
    {
        var id = move.Id;
        await BackAsync<ThingEntity>();
        await BackAsync<RoomEntity>();
        await BackAsync<JobEntity>();
        await BackAsync<PaperEntity>();
        await BackAsync<WorkEntity>();
        await BackAsync<TradeEntity>();
        // One that went by the home's usual day goes by the day that was, if it's been changed since.
        var day = (short)settings.Get(BinSettings.Day);
        var old = db.Bins.IgnoreQueryFilters([TablinumDbContext.Here]).Where(b => b.LeftWith == id);
        await old.Where(b => b.EveryWeeks != null && b.OnDay == null && b.LeftDay != day).ExecuteUpdateAsync(b => b.SetProperty(x => x.OnDay, x => x.LeftDay), ct);
        await old.ExecuteUpdateAsync(b => b.SetProperty(x => x.LeftDay, (short?)null), ct);
        await BackAsync<BinEntity>();
        foreach (var was in await db.RoundsBeforeMove.Where(r => r.MoveId == id).ToListAsync(ct))
        {
            db.RoundsBeforeMove.Remove(was);
            // One whose things have been changed by hand since stays as they have it, with this one in it again.
            if (await db.Jobs.Include(j => j.Also).SingleOrDefaultAsync(j => j.Id == was.JobId, ct) is not { ThingId: { } now } round || now == was.ThingId) continue;
            if (round.Also.FirstOrDefault(a => a.ThingId == was.ThingId) is { } also) db.JobThings.Remove(also);
            db.JobThings.Add(new() { JobId = round.Id, ThingId = now });
            (round.ThingId, round.Revision) = (was.ThingId, round.Revision + 1);
        }

        Task BackAsync<T>() where T : class, IMayBeLeft => db.Set<T>().IgnoreQueryFilters([TablinumDbContext.Here]).Where(x => x.LeftWith == id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LeftWith, (Guid?)null), ct);
    }, ct);

    public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => db.HasMovedAsync(move, ct);

    public async Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct) => move.SwitchedAt is not { } at ? [] :
    [
        new("Smoke alarms, by room", "So you’re reminded to test them", "/tablinum/things/new", await db.Things.AnyAsync(t => t.CreatedAt > at && t.Rooms.Any(), ct)),
        .. await db.Bins.IgnoreQueryFilters([TablinumDbContext.Here]).AnyAsync(b => b.LeftWith == move.Id, ct) ? [new MovingNeed("Which bins go out, and when", "So they’re on the calendar", "/tablinum/bins/setup", await db.Bins.AnyAsync(ct))] : Array.Empty<MovingNeed>(),
    ];

    public async Task<IReadOnlyList<LeftBehind>> LeftAsync(HomeMove move, ClaimsPrincipal user, CancellationToken ct)
    {
        var (id, costs) = (move.Id, user.May(TablinumPermissions.Costs));
        var said = await db.MovingAnswersAsync(move, ct);
        var things = await Left<ThingEntity>().OrderBy(t => t.Place).ThenBy(t => t.Name).ToListAsync(ct);
        var names = things.ToDictionary(t => t.Id, t => t.Name);
        string Of(Guid? thing, string other) => thing is { } t ? names.GetValueOrDefault(t, other) : other;
        var papers = await Left<PaperEntity>().Where(p => costs || p.Kind != (short)PaperKind.Receipt).OrderBy(p => p.Name).ToListAsync(ct);
        var work = await Left<WorkEntity>().OrderByDescending(w => w.DoneOn).ThenByDescending(w => w.RecordedAt).ToListAsync(ct);
        var trades = await Left<TradeEntity>().OrderBy(t => t.Name).ToListAsync(ct);
        return
        [
            new("Things", [.. things.Select(t => new LeftThing(t.Name, Joined(t.Place, said.GetValueOrDefault(t.Id) == MovingWay.Gone ? "Sold or gone" : "", $"{t.Make} {t.Model}".Trim())))]),
            new("Papers", [.. papers.Select(p => new LeftThing(p.Name, Of(p.ThingId, "The house"), $"/tablinum/papers/{p.Id}/file"))]),
            new("Work done", [.. work.Select(w => new LeftThing(w.What, Joined(w.DoneOn.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), Of(w.ThingId, w.Place), w.TradeName)))]),
            new("Bins", [.. (await Left<BinEntity>().OrderBy(b => b.CreatedAt).ThenBy(b => b.Id).ToListAsync(ct)).Select(b => new LeftThing(b.Name, b.Holds))]),
            new(TradesRoom, [.. trades.Select(t => new LeftThing(t.Name, Joined(t.Does, t.Phone)))]),
        ];

        IQueryable<T> Left<T>() where T : class, IMayBeLeft => db.Set<T>().IgnoreQueryFilters([TablinumDbContext.Here]).AsNoTracking().Where(x => x.LeftWith == id);
    }

    private static string Joined(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));
}
