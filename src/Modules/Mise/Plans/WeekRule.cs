using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>
/// Which day the home's weeks start on, kept beside the plans it's about (<c>week_changes</c>) and changed only by <see cref="WeekChange"/>. The API reads it as it answers;
/// a page goes by what was last read, and any day of a week finds that week.
/// </summary>
/// <param name="read">Reads it from the database, for a page in a home nobody has asked about yet, or for so long that it's been forgotten.</param>
public sealed class WeekRule(HomeMemory memory, Func<WeekRule.InForce> read)
{
    private const string Turn = "mise.week";

    private sealed class Known
    {
        public InForce? Last;
    }

    public WeekRule(HomeMemory memory, IServiceScopeFactory scopes) : this(memory, () => Read(scopes))
    {
    }

    /// <param name="Number">Goes up by one with each change.</param>
    public sealed record InForce(DayOfWeek Starts, int Number);

    /// <summary>This home's.</summary>
    private Known Mine => memory.Of("mise.week", () => new Known());

    public DayOfWeek Starts
    {
        get
        {
            var mine = Mine;
            return (Volatile.Read(ref mine.Last) ?? Newest(mine, read())).Starts;
        }
    }

    public async Task<InForce> ReadAsync(MiseDbContext db, CancellationToken ct)
    {
        var now = await InForceIn(db).FirstOrDefaultAsync(ct) ?? Usual;
        Newest(Mine, now);
        return now;
    }

    private static readonly InForce Usual = new(DayOfWeek.Saturday, 0);

    private static IQueryable<InForce> InForceIn(MiseDbContext db) => db.WeekChanges.AsNoTracking().OrderByDescending(c => c.Number).Select(c => new InForce((DayOfWeek)c.Starts, c.Number));

    private static InForce Read(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        return InForceIn(scope.ServiceProvider.GetRequiredService<MiseDbContext>()).FirstOrDefault() ?? Usual;
    }

    /// <summary>Keeps it unless a later one is known: one that read before a change may only now get here.</summary>
    private static InForce Newest(Known mine, InForce now)
    {
        for (var seen = Volatile.Read(ref mine.Last); seen is null || now.Number > seen.Number; seen = Volatile.Read(ref mine.Last))
            if (Interlocked.CompareExchange(ref mine.Last, now, seen) == seen) return now;
        return Volatile.Read(ref mine.Last)!;
    }

    /// <summary>For whatever writes a week: first in its transaction, so the day can't change until that's done.</summary>
    public async Task<DayOfWeek> HoldAsync(MiseDbContext db, CancellationToken ct)
    {
        await db.ShareTurnAsync(Turn, ct);
        return (await ReadAsync(db, ct)).Starts;
    }

    /// <summary>For changing it: waits until nobody is writing a week, and keeps others from it.</summary>
    internal async Task<InForce> TakeAsync(MiseDbContext db, CancellationToken ct)
    {
        await db.TakeTurnAsync(Turn, ct);
        return await ReadAsync(db, ct);
    }
}
