using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>A week's "shopped" mark.</summary>
/// <param name="Number">Its start; null for one from before there were any (<c>shopped_weeks</c>), which is never written again.</param>
public sealed record ShoppedMark(DateTimeOffset At, short Via, int? Number);

/// <summary>Which weeks are marked shopped: the last thing said of each.</summary>
public static class ShoppedMarks
{
    /// <param name="db">Mise's.</param>
    /// <param name="weeks">Null for all of them.</param>
    /// <param name="ct">Stops it.</param>
    public static async Task<IReadOnlyDictionary<DateOnly, ShoppedMark>> ReadAsync(MiseDbContext db, IReadOnlyCollection<DateOnly>? weeks, CancellationToken ct)
    {
        var old = await db.ShoppedWeeks.AsNoTracking().Where(w => weeks == null || weeks.Contains(w.WeekStart)).ToListAsync(ct);
        var said = await db.ShoppingStarts.AsNoTracking().Where(s => s.WeekStart != null && s.UndoneAt == null && (weeks == null || weeks.Contains(s.WeekStart.Value))).ToListAsync(ct);
        var marks = old.ToDictionary(w => w.WeekStart, w => new ShoppedMark(w.ShoppedAt, w.Via, null));
        foreach (var last in said.GroupBy(s => s.WeekStart!.Value).Select(g => g.MaxBy(s => s.Number)!))
        {
            if (last.Kind == ShoppingStartEntity.Done) marks[last.WeekStart!.Value] = new ShoppedMark(last.At, last.Via ?? 1, last.Number);
            else marks.Remove(last.WeekStart!.Value);
        }

        return marks;
    }
}
