using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;

namespace Prospera.Server.Savings;

/// <summary>A time that an account is an offset of a loan that has it still: its balance takes interest off that loan, and it is paid none itself.</summary>
internal sealed record LinkedTime(Guid LoanId, DaySpan Days);

/// <summary>
/// The only place that says when an account is paid no interest by itself: on the nights it is linked to a loan as an offset. On others it may be, unless somebody
/// said that it never is (<see cref="AccountEntity.NoInterest"/>). So one that was linked for a time goes back by itself.
/// </summary>
internal static class InterestElsewhere
{
    /// <summary>These accounts' times. A closed loan has none after the day it closed.</summary>
    public static async Task<ILookup<Guid, LinkedTime>> LinkedAsync(this ProsperaDbContext db, IReadOnlyCollection<Guid> accounts, CancellationToken ct) =>
        (await (from o in db.AccountOffsets.AsNoTracking()
                join l in db.Accounts on o.LoanId equals l.Id
                where accounts.Contains(o.OffsetId) && (l.Kind == AccountKind.Mortgage || l.Kind == AccountKind.CarLoan || l.Kind == AccountKind.OtherLoan)
                    && (l.ClosedOn == null || o.From == null || o.From <= l.ClosedOn)
                select new { o.OffsetId, o.LoanId, o.From, To = l.ClosedOn != null && (o.To == null || o.To > l.ClosedOn) ? l.ClosedOn : o.To }).ToListAsync(ct))
        .ToLookup(o => o.OffsetId, o => new LinkedTime(o.LoanId, new(o.From, o.To)));

    /// <summary>The time that has a night; null when it is linked to nothing then.</summary>
    public static LinkedTime? On(this IEnumerable<LinkedTime> times, DateOnly night) => times.FirstOrDefault(t => t.Days.Has(night));
}
