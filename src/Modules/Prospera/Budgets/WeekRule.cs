using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Budgets;

/// <summary>
/// Which day the home's budget weeks start on. It's kept beside the records (<see cref="WeekChangeEntity"/>) and changed only by <see cref="BudgetGrpcService.ChangeWeekStart"/>; the setting
/// <see cref="ProsperaSettings.WeekStarts"/> only leads there. No record depends on it: every stored day stays the day it is, and only the weeks are cut elsewhere. It's read each time, so
/// what is worked out in one transaction goes by the day that was in force then.
/// </summary>
public sealed class WeekRule(ProsperaDbContext db)
{
    private const long Lock = 0x50726F73_5765656B; // "ProsWeek"

    private DayOfWeek? supposed;

    /// <param name="Starts">The day weeks start on.</param>
    /// <param name="Number">Goes up by one with each change; 0 before the first.</param>
    public sealed record InForce(DayOfWeek Starts, int Number);

    public async Task<InForce> ReadAsync(CancellationToken ct)
    {
        var read = await db.WeekChanges.AsNoTracking().OrderByDescending(c => c.Number).Select(c => new InForce(c.Starts, c.Number)).FirstOrDefaultAsync(ct) ?? new(DayOfWeek.Monday, 0);
        return supposed is { } other ? read with { Starts = other } : read;
    }

    /// <summary>The first day of the week a day is in.</summary>
    public async Task<DateOnly> WeekStartAsync(DateOnly day, CancellationToken ct) => BudgetCalendar.WeekStart(day, (await ReadAsync(ct)).Starts);

    /// <summary>Works everything in this request out as if weeks started on another day, to show what that would do. Never for something that is saved.</summary>
    internal void Suppose(DayOfWeek? starts) => supposed = starts;

    /// <summary>For whatever writes the first day of a week: first in its transaction, so the day can't change until that's done.</summary>
    public async Task<DayOfWeek> HoldAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({Lock})", ct);
        return (await ReadAsync(ct)).Starts;
    }

    /// <summary>The same for a request that names a week. Refused when weeks have been cut elsewhere since it was drawn up: it would begin on another day than the person saw.</summary>
    /// <param name="number">The number that what they saw had.</param>
    /// <param name="ct">Stops it.</param>
    public async Task<DayOfWeek> HoldAsync(uint number, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({Lock})", ct);
        var now = await ReadAsync(ct);
        return now.Number == number ? now.Starts : throw RpcErrors.Precondition($"Weeks start on {now.Starts} now, which has changed since you opened this. Check the week, then save again.");
    }

    /// <summary>For changing it: waits until nobody is writing a week, and keeps others from it.</summary>
    internal async Task<InForce> TakeAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Lock})", ct);
        return await ReadAsync(ct);
    }
}
