using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Moving;

/// <summary>What a part says of a move, between Foyer and its parts. Wrapped, as having nothing to say is an answer too.</summary>
internal sealed record PartLook(MovingLook? Of);

/// <param name="Settled">It's changed over, or put back, as home says.</param>
internal sealed record PartAfter(bool Settled, IReadOnlyList<MovingNeed> Needs);

internal sealed record SaidOfOne(string Part, string Id, MovingWay Way);
internal sealed record PartSaid(bool Kept);

/// <summary>Brings the parts in this container to where home is (ADR-0027). Each has its own data and may be in a container of its own, so they can't all change in one go: home does first, and they follow.</summary>
internal sealed class MovedParts(HomeMover mover, IEnumerable<IMovesHome> parts)
{
    public IMovesHome? Of(string part) => parts.FirstOrDefault(p => p.Module == part);

    /// <summary>The move that's coming, else the last one made.</summary>
    public async Task<HomeMove?> CurrentAsync(CancellationToken ct) => (await mover.AllAsync(ct)) is { Count: > 0 } all ? all[^1] : null;

    public async Task<HomeMove?> OfHomeAsync(Guid home, CancellationToken ct) => await mover.LeftAtAsync(home, ct) is { } id ? (await mover.AllAsync(ct)).FirstOrDefault(m => m.Id == id) : null;

    public static async Task<bool> IsSettledAsync(IMovesHome part, HomeMove move, CancellationToken ct) => await part.HasMovedAsync(move, ct) == move.SwitchedAt is not null;

    /// <summary>Changes one over for every move it hasn't, in turn, and puts back what was taken back.</summary>
    public async Task SettleAsync(IMovesHome part, CancellationToken ct)
    {
        // Looked at again once it's done: somebody may have taken the move back, or made it, while this was changing over.
        for (var (again, looks) = (true, 0); again && looks < 3; looks++)
        {
            again = false;
            foreach (var move in await mover.AllAsync(ct))
            {
                if (await IsSettledAsync(part, move, ct)) continue;
                if (move.SwitchedAt is not null) await part.SwitchAsync(move, ct);
                else await part.TakeBackAsync(move, ct);
                again = true;
            }
        }
    }

    public async Task SettleAllAsync(ILogger log, CancellationToken ct)
    {
        foreach (var part in parts)
        {
            try
            {
                await SettleAsync(part, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // The others do all the same.
                log.LogWarning(e, "{Part} couldn't change over for the move. Trying again shortly.", part.Module);
            }
        }
    }
}

/// <summary>Changes over the parts here that weren't asked, or couldn't finish: one that's turned off, closed to whoever pressed, or wasn't running.</summary>
internal sealed class MovedPartsWatch(IServiceScopeFactory scopes, TimeProvider clock, ILogger<MovedPartsWatch> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Telemetry.RoundAsync("home", "parts changing over", async () =>
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await scope.ServiceProvider.GetRequiredService<MovedParts>().SettleAllAsync(log, stoppingToken);
                    });
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(e, "Couldn't see whether home has moved. Trying again shortly.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}

internal static class MovedPartsRoutes
{
    /// <summary>What Foyer asks a part about a move: an adult's alone. Which move it is comes from home's own tables, never from whoever asks.</summary>
    public static void MapPartsMove(this RouteGroupBuilder routes, string id)
    {
        var moving = routes.MapGroup("/_parts/moving").RequireAuthorization(Policies.Adult);
        moving.MapGet("/things", async (MovedParts moved, CancellationToken ct) =>
            moved.Of(id) is { } part && await moved.CurrentAsync(ct) is { SwitchedAt: null } move ? await part.ThingsAsync(move, ct) : []);
        moving.MapPost("/say", async Task<IResult> ([FromBody] List<SaidOfOne> said, MovedParts moved, CancellationToken ct) =>
        {
            if (moved.Of(id) is not { } part || await moved.CurrentAsync(ct) is not { SwitchedAt: null } move) return Results.Conflict();
            await part.SayAsync(move, said.Where(s => s.Part == id).GroupBy(s => s.Id).ToDictionary(s => s.Key, s => s.Last().Way), ct);
            return Results.Ok(new PartSaid(true));
        });
        moving.MapGet("/look", async (MovedParts moved, CancellationToken ct) =>
            new PartLook(moved.Of(id) is { } part && await moved.CurrentAsync(ct) is { SwitchedAt: null } move ? await part.LookAsync(move, ct) : null));
        moving.MapGet("/after", (MovedParts moved, CancellationToken ct) => AfterAsync(id, moved, ct));
        moving.MapPost("/settle", async (MovedParts moved, CancellationToken ct) =>
        {
            if (moved.Of(id) is { } part) await moved.SettleAsync(part, ct);
            return await AfterAsync(id, moved, ct);
        });
        moving.MapGet("/tell", async (HttpContext http, MovedParts moved, CancellationToken ct) =>
            moved.Of(id) is { } part && await moved.CurrentAsync(ct) is { } move ? await part.TellAsync(move, http.User, ct) : []);
        moving.MapGet("/left", async (Guid home, HttpContext http, MovedParts moved, CancellationToken ct) =>
        {
            var left = moved.Of(id) is { } part && await moved.OfHomeAsync(home, ct) is { } move ? await part.LeftAsync(move, http.User, ct) : [];
            return left.SelectMany(l => l.Of).FirstOrDefault(t => t.Path is { } path && !IsOwn(path, id)) is null ? left : throw new InvalidOperationException($"What {id} left behind has to have links of its own.");
        });
    }

    private static async Task<PartAfter> AfterAsync(string id, MovedParts moved, CancellationToken ct)
    {
        if (moved.Of(id) is not { } part || await moved.CurrentAsync(ct) is not { } move) return new(true, []);
        var needs = move.SwitchedAt is null ? [] : await part.NeedsAsync(move, ct);
        return needs.FirstOrDefault(n => !IsOwn(n.Path, id)) is null ? new(await MovedParts.IsSettledAsync(part, move, ct), needs) : throw new InvalidOperationException($"What the new home needs of {id} has to be on its own pages.");
    }

    private static bool IsOwn(string path, string id) => path == $"/{id}" || path.StartsWith($"/{id}/", StringComparison.Ordinal);
}
