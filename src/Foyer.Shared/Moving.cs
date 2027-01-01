using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Foyer;

/// <summary>What becomes of a thing when the household moves.</summary>
public enum MovingWay
{
    /// <summary>Nobody has said. On the day it counts as coming, as that changes nothing.</summary>
    Unsaid = 0,
    Comes = 1,
    /// <summary>It's left with the house.</summary>
    Stays = 2,
    /// <summary>Sold, given away or thrown out.</summary>
    Gone = 3,
}

/// <summary>A move between two homes (ADR-0027), as Foyer has it.</summary>
/// <param name="SwitchedAt">When it was changed over. Null while it's to come, and once it's been taken back.</param>
/// <param name="ToClimate">What the new place is like, or <see cref="Climate.Unknown"/>.</param>
/// <param name="ToNorth">It's north of the equator.</param>
public sealed record HomeMove(Guid Id, string From, string To, DateTimeOffset? SwitchedAt, Climate FromClimate, Climate ToClimate, bool ToNorth = false);

/// <summary>Something to say whether it's coming.</summary>
/// <param name="Id">The part's own.</param>
/// <param name="About">What goes with it: "3 papers, 2 jobs".</param>
/// <param name="Room">As somebody typed it. Foyer puts those of a room together, whichever part they're from.</param>
/// <param name="Said">What an adult has said.</param>
/// <param name="Guess">What's likely when nobody has: gutters stay.</param>
/// <param name="Kept">It isn't a thing but something they go on using or don't, such as a plumber: it comes or stays.</param>
public sealed record MovingThing(string Id, string Name, string About, string Room, MovingWay Said, MovingWay Guess = MovingWay.Unsaid, bool Kept = false)
{
    public MovingWay Way => Said != MovingWay.Unsaid ? Said : Guess;
}

/// <summary>One thing that changes, now and after.</summary>
public sealed record MovingChange(string What, string Now, string After, string Note = "");

/// <summary>What a move does to a part, and what it leaves just as it is, in words.</summary>
public sealed record MovingLook(IReadOnlyList<MovingChange> Changes, IReadOnlyList<string> Same);

/// <summary>What the new home still needs, once they've moved.</summary>
/// <param name="Path">The part's own page for it, starting with the part's id.</param>
/// <param name="Done">It's there now, as far as the part can see.</param>
public sealed record MovingNeed(string Title, string Detail, string Path, bool Done = false);

/// <summary>Someone who may have to be told the new address: whoever sends a bill. Only a name. Whoever may open the part is shown it, and nobody is written to.</summary>
/// <param name="Id">The part's own, up to 60 characters, and the same each time.</param>
public sealed record WhoToTell(string Id, string Name);

/// <summary>One thing that was left with an old home. <paramref name="Path"/>, if there is one, is the part's own.</summary>
public sealed record LeftThing(string Name, string About, string? Path = null);

/// <summary>What was left with an old home, by what it is: "Things", "Papers", "Work done".</summary>
public sealed record LeftBehind(string Title, IReadOnlyList<LeftThing> Of);

/// <summary>
/// What a part does when the household moves. Register one. Nothing is deleted: what doesn't come is marked with the move, which hides it from everything but <see cref="LeftAsync"/>, and taking the
/// move back takes the mark off.
/// </summary>
/// <remarks>
/// <see cref="SwitchAsync"/> and <see cref="TakeBackAsync"/> are told again until they've been done, with nobody asking, so each does nothing the second time: see <see cref="MovingParts.ChangeOverAsync"/>.
/// The rest is for an adult's pages.
/// </remarks>
public interface IMovesHome
{
    string Module { get; }
    Task<IReadOnlyList<MovingThing>> ThingsAsync(HomeMove move, CancellationToken ct) => Task.FromResult<IReadOnlyList<MovingThing>>([]);
    /// <param name="said">By <see cref="MovingThing.Id"/>. One that isn't there any more is passed over.</param>
    Task SayAsync(HomeMove move, IReadOnlyDictionary<string, MovingWay> said, CancellationToken ct) => Task.CompletedTask;
    Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct);
    Task SwitchAsync(HomeMove move, CancellationToken ct);
    Task TakeBackAsync(HomeMove move, CancellationToken ct);
    /// <summary>Whether it has changed over for this move.</summary>
    Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct);
    Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct) => Task.FromResult<IReadOnlyList<MovingNeed>>([]);
    Task<IReadOnlyList<WhoToTell>> TellAsync(HomeMove move, ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<WhoToTell>>([]);
    /// <summary>What was left with the old home, as much of it as they may see.</summary>
    Task<IReadOnlyList<LeftBehind>> LeftAsync(HomeMove move, ClaimsPrincipal user, CancellationToken ct) => Task.FromResult<IReadOnlyList<LeftBehind>>([]);
}

/// <summary>What was said of one thing for one move.</summary>
public sealed class MovingAnswerEntity
{
    public Guid MoveId { get; set; }
    public Guid ThingId { get; set; }
    public MovingWay Way { get; set; }
}

/// <summary>A move this part has changed over for.</summary>
public sealed class MovedEntity
{
    public Guid MoveId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>The part's own two tables for <see cref="IMovesHome"/>.</summary>
public static class MovingParts
{
    public static void HasMoving(this ModelBuilder model)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.Entity<MovingAnswerEntity>(e =>
        {
            e.ToTable("moving_answers", t => t.HasCheckConstraint("ck_moving_answers_way", "way BETWEEN 1 AND 3"));
            e.HasKey(a => new { a.MoveId, a.ThingId });
            e.Property(a => a.MoveId).HasColumnName("move_id");
            e.Property(a => a.ThingId).HasColumnName("thing_id");
            e.Property(a => a.Way).HasColumnName("way").HasConversion<short>();
        });
        model.Entity<MovedEntity>(e =>
        {
            e.ToTable("moved");
            e.HasKey(m => m.MoveId);
            e.Property(m => m.MoveId).HasColumnName("move_id").ValueGeneratedNever();
            e.Property(m => m.At).HasColumnName("at");
        });
    }

    public static async Task<Dictionary<Guid, MovingWay>> MovingAnswersAsync(this DbContext db, HomeMove move, CancellationToken ct) =>
        await db.Set<MovingAnswerEntity>().AsNoTracking().Where(a => a.MoveId == move.Id).ToDictionaryAsync(a => a.ThingId, a => a.Way, ct);

    /// <summary>Keeps what's said of those that are there. <see cref="MovingWay.Unsaid"/> takes back what was.</summary>
    public static async Task SayMovingAsync(this DbContext db, HomeMove move, IReadOnlyDictionary<string, MovingWay> said, IReadOnlyCollection<Guid> there, CancellationToken ct)
    {
        foreach (var (id, way) in said)
        {
            if (!Guid.TryParse(id, out var thing) || !there.Contains(thing) || !Enum.IsDefined(way)) continue;
            if (way == MovingWay.Unsaid) await db.Set<MovingAnswerEntity>().Where(a => a.MoveId == move.Id && a.ThingId == thing).ExecuteDeleteAsync(ct);
            else await db.UpsertAsync(new MovingAnswerEntity { MoveId = move.Id, ThingId = thing, Way = way }, ct);
        }
    }

    public static Task<bool> HasMovedAsync(this DbContext db, HomeMove move, CancellationToken ct) => db.Set<MovedEntity>().AnyAsync(m => m.MoveId == move.Id, ct);

    /// <summary>Does <paramref name="change"/> once for this move, all of it or none, whoever asks and however often. In turn, so two containers don't both do it.</summary>
    public static Task ChangeOverAsync(this DbContext db, HomeMove move, Func<Task> change, CancellationToken ct) => OnceAsync(db, move, change, over: true, ct);

    /// <summary>The same for putting it back.</summary>
    public static Task PutBackAsync(this DbContext db, HomeMove move, Func<Task> change, CancellationToken ct) => OnceAsync(db, move, change, over: false, ct);

    /// <summary>A name for what comes back when something added since has it: "Front (Gullhaven)", then "Front (Gullhaven 2)".</summary>
    public static async Task<string> NameAgainAsync(string name, string home, int most, Func<string, Task<bool>> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(taken);
        if (!await taken(name)) return name;
        for (var n = 1; ; n++)
        {
            var number = n == 1 ? "" : $" {n.ToString(CultureInfo.InvariantCulture)}";
            var of = home.Length + number.Length <= most / 2 ? home : home[..(most / 2 - number.Length)].TrimEnd();
            var end = $" ({of}{number})";
            var next = (name.Length + end.Length <= most ? name : name[..(most - end.Length)].TrimEnd()) + end;
            if (!await taken(next)) return next;
        }
    }

    private static async Task OnceAsync(DbContext db, HomeMove move, Func<Task> change, bool over, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(move);
        if (await db.HasMovedAsync(move, ct) == over) return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync($"{db.Model.GetDefaultSchema()}.moving", ct);
        if (await db.HasMovedAsync(move, ct) == over) return;
        await change();
        if (over) db.Add(new MovedEntity { MoveId = move.Id, At = move.SwitchedAt ?? throw new InvalidOperationException("It hasn't been changed over.") });
        else await db.Set<MovedEntity>().Where(m => m.MoveId == move.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
