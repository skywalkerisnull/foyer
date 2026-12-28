using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>
/// Reads which accounts a loan's terms name as its offsets, and when. The accounts and the closed loans that still have them are
/// locked by the caller, so what is found here holds until it saves.
/// </summary>
internal sealed class OffsetsReader(ProsperaDbContext db, DateOnly today)
{
    private const string Ids = "offset_account_ids", Periods = "offset_periods.periods";

    /// <param name="Field">The field of the request it is from, whose parts have errors of their own. Null for an account that is only named.</param>
    private sealed record Asked(string? Field, Guid OffsetId, DateOnly? From, DateOnly? To)
    {
        public Forecasting.DaySpan Days => new(From, To);

        public string At(string part) => Field is null ? Ids : $"{Field}.{part}";
    }

    /// <summary>Every account the terms name as an offset. Empty for an id that isn't one.</summary>
    public static IEnumerable<Guid> Named(LoanTerms loan) =>
        (loan.OffsetPeriods?.Periods.Select(p => p.AccountId) ?? loan.OffsetAccountIds).Select(IdOf);

    private static Guid IdOf(string text) => Guid.TryParse(text, out var id) ? id : Guid.Empty;

    /// <param name="others">What each open account but the loan is.</param>
    public async Task<List<AccountOffsetEntity>> ReadAsync(Fields read, LoanTerms loan, Guid loanId, Dictionary<Guid, AccountKind> others, CancellationToken ct)
    {
        if (IsTooMany(loan.OffsetPeriods?.Periods.Count ?? loan.OffsetAccountIds.Count)) return [];
        var stored = await db.AccountOffsets.AsNoTracking().Where(o => o.LoanId == loanId).ToListAsync(ct);
        var asked = loan.OffsetPeriods is { } given ? Read(read, given) : Read(read, loan.OffsetAccountIds, stored);
        // Accounts that are only named are added to those that are over.
        if (IsTooMany(asked.Count)) return [];
        var ids = asked.Select(a => a.OffsetId).ToHashSet();
        var kinds = await db.Accounts.Where(a => ids.Contains(a.Id) && a.Id != loanId).ToDictionaryAsync(a => a.Id, a => a.Kind, ct);
        var elsewhere = await (from o in db.AccountOffsets.AsNoTracking()
                               join a in db.Accounts on o.LoanId equals a.Id
                               where o.LoanId != loanId && ids.Contains(o.OffsetId)
                               select new { Offset = o, a.ClosedOn }).ToListAsync(ct);

        var wanted = new List<Asked>();
        foreach (var one in asked)
        {
            // An open everyday or savings account becomes an offset account by being linked (see BecomingOffset). What it was before may
            // since have been closed or become something else, and its dates can still be put right.
            if (!others.GetValueOrDefault(one.OffsetId).HoldsCash() && !stored.Exists(o => o.OffsetId == one.OffsetId)
                && !(one.To < today && kinds.GetValueOrDefault(one.OffsetId).HoldsCash()))
            {
                read.Wrong(one.At("account_id"), "Choose open everyday, savings or offset accounts.");
                continue;
            }

            // A closed loan gives its offset accounts up from the day this one begins; an open one keeps them.
            var there = elsewhere.FindAll(e => e.Offset.OffsetId == one.OffsetId);
            var ends = there.Select(e => e.Offset.StillHeldBy(e.ClosedOn) ? e.ClosedOn : e.Offset.To?.AddDays(1))
                .Concat(asked.Where(a => a != one && a.OffsetId == one.OffsetId).Select(a => a.To?.AddDays(1)));
            var dated = one with { From = one.From ?? ends.Where(end => !(end > one.To)).Max() };
            if (there.Exists(e => e.Offset.Days.Overlaps(dated.Days) && (dated.From is null || !e.Offset.StillHeldBy(e.ClosedOn))))
                read.Wrong(one.At("from"), one.Field is null ? "One of these is already the offset of another loan." : "It was another loan's offset on some of these days. Change that first.");
            if (wanted.Exists(w => w.OffsetId == one.OffsetId && w.Days.Overlaps(dated.Days)))
                read.Wrong(one.At("from"), one.Field is null ? "Choose each offset account once." : "It is this loan's offset twice on some of these days.");
            wanted.Add(dated);
        }

        return [.. wanted.Select(w => new AccountOffsetEntity { Id = Guid.CreateVersion7(), LoanId = loanId, OffsetId = w.OffsetId, From = w.From, To = w.To })];

        bool IsTooMany(int count)
        {
            if (count <= AccountOffsetEntity.MaxPeriods) return false;
            read.Wrong(loan.OffsetPeriods is null ? Ids : Periods, $"A loan can have at most {AccountOffsetEntity.MaxPeriods} offset periods.");
            return true;
        }
    }

    private static List<Asked> Read(Fields read, OffsetPeriods given)
    {
        var asked = new List<Asked>();
        foreach (var (i, period) in given.Periods.Index())
        {
            var one = new Asked($"{Periods}[{i}]", IdOf(period.AccountId), null, null);
            one = one with { From = read.Day(one.At("from"), period.From), To = read.Day(one.At("to"), period.To) };
            // The day after the last must be a day too.
            if (one.To == DateOnly.MaxValue) read.Wrong(one.At("to"), "Leave this empty when it has no end.");
            else if (one.To < one.From) read.Wrong(one.At("to"), "This is before its first day.");
            else asked.Add(one);
        }

        return asked;
    }

    /// <summary>For a request that only says which accounts are offsets today: those that are keep their days.</summary>
    private List<Asked> Read(Fields read, IReadOnlyCollection<string> named, List<AccountOffsetEntity> stored)
    {
        var ids = named.Select(IdOf).ToList();
        if (ids.Distinct().Count() != ids.Count) read.Wrong(Ids, "Choose each offset account once.");
        var kept = stored.Where(o => !o.Days.Has(today) || ids.Contains(o.OffsetId)).Select(o => new Asked(null, o.OffsetId, o.From, o.To)).ToList();
        foreach (var id in ids.Distinct().Where(id => !stored.Exists(o => o.OffsetId == id && o.Days.Has(today))))
        {
            // Up to the day before it is to be one again.
            var next = kept.Where(k => k.OffsetId == id && k.From > today).Min(k => k.From);
            kept.Add(new(null, id, null, next?.AddDays(-1)));
        }

        return kept;
    }
}

internal static class OffsetPeriodsOf
{
    /// <summary>
    /// The accounts among these that aren't offset accounts yet and are linked for a day that isn't over, so they become one: a bank file
    /// doesn't say that an account is an offset. One that only was an offset stays what it is.
    /// </summary>
    public static IEnumerable<AccountEntity> BecomingOffset(this IEnumerable<AccountOffsetEntity> wanted, IEnumerable<AccountEntity> accounts, DateOnly today)
    {
        var ids = wanted.Where(o => !(o.To < today)).Select(o => o.OffsetId).ToHashSet();
        return accounts.Where(a => ids.Contains(a.Id) && a.ClosedOn is null && a.Kind != AccountKind.Offset && a.Kind.HoldsCash());
    }

    /// <summary>Whether an account that becomes an offset needs an answer of its own to stay in its budget. One that someone gave stands.</summary>
    public static bool StaysInBudget(AccountEntity account, bool isAnswered) =>
        !isAnswered && Budgets.BudgetLines.IsInBudget(account.Source, account.Kind, null) && !Budgets.BudgetLines.IsInBudget(account.Source, AccountKind.Offset, null);

    /// <summary>By account, and then by date.</summary>
    public static IEnumerable<OffsetPeriod> ToMessages(this IEnumerable<AccountOffsetEntity> offsets) => offsets.OrderBy(o => o.OffsetId).ThenBy(o => o.From is not null).ThenBy(o => o.From)
        .Select(o => new OffsetPeriod { AccountId = o.OffsetId.ToString(), From = o.From.ToProto(), To = o.To.ToProto() });

    /// <summary>Whether a loan closed on this day has it still. Null for a loan that is open.</summary>
    public static bool StillHeldBy(this AccountOffsetEntity offset, DateOnly? closedOn) => closedOn is not null && !(offset.To < closedOn);

    /// <summary>Ends it the night before a day, or removes it when it hadn't begun.</summary>
    public static void EndBefore(this AccountOffsetEntity offset, DateOnly day, ProsperaDbContext db)
    {
        if (offset.From >= day) db.AccountOffsets.Remove(offset);
        else offset.To = day.AddDays(-1);
    }

    /// <summary>For the change record: <c>Rainy day since 14 Mar 2025, Trip saver until 30 Jun 2025</c>. Null when there are none.</summary>
    public static string? InWords(this IReadOnlyCollection<AccountOffsetEntity> offsets, IReadOnlyDictionary<Guid, string> names) => offsets.Count == 0 ? null
        : string.Join(", ", offsets.Select(o => (Name: names.GetValueOrDefault(o.OffsetId), o.From, o.To)).OrderBy(o => o.Name, StringComparer.Ordinal).ThenBy(o => o.From is not null).ThenBy(o => o.From).Select(o => o.Name + (o.From, o.To) switch
        {
            (null, null) => "",
            ({ } from, null) => $" since {Day(from)}",
            (null, { } to) => $" until {Day(to)}",
            ({ } from, { } to) => $" from {Day(from)} to {Day(to)}",
        }));

    private static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
