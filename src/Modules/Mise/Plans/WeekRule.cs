using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>
/// Which day the home's weeks start on, kept beside the plans it's about (<c>week_changes</c>) and changed only by <see cref="WeekChange"/>. The API reads it as it answers;
/// a page goes by what was last read, and any day of a week finds that week.
/// </summary>
public sealed class WeekRule(DayOfWeek starts = DayOfWeek.Saturday)
{
    private const long Lock = 0x4D697365_5765656B; // "MiseWeek"

    private InForce last = new(starts, 0);

    /// <param name="Number">Goes up by one with each change.</param>
    public sealed record InForce(DayOfWeek Starts, int Number);

    public DayOfWeek Starts => Volatile.Read(ref last).Starts;

    public async Task<InForce> ReadAsync(MiseDbContext db, CancellationToken ct)
    {
        var read = await db.WeekChanges.AsNoTracking().OrderByDescending(c => c.Number).Select(c => new InForce((DayOfWeek)c.Starts, c.Number)).FirstOrDefaultAsync(ct) ?? new(DayOfWeek.Saturday, 0);
        // One that read before a change may only now get here.
        for (var seen = Volatile.Read(ref last); read.Number > seen.Number; seen = Volatile.Read(ref last))
            if (Interlocked.CompareExchange(ref last, read, seen) == seen) break;
        return read;
    }

    /// <summary>For whatever writes a week: first in its transaction, so the day can't change until that's done.</summary>
    public async Task<DayOfWeek> HoldAsync(MiseDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({Lock})", ct);
        return (await ReadAsync(db, ct)).Starts;
    }

    /// <summary>For changing it: waits until nobody is writing a week, and keeps others from it.</summary>
    internal async Task<InForce> TakeAsync(MiseDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Lock})", ct);
        return await ReadAsync(db, ct);
    }
}
