using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Loans;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;

namespace Prospera.Server.Flows;

/// <summary>How money moved through the accounts. Everything is worked out from one moment's records when asked for.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class FlowGrpcService(ProsperaDbContext db, HouseholdClock clock, RecurringOccurrences occurrences, HomeChoices home) : FlowService.FlowServiceBase
{
    /// <summary>How far either side of a day to look for pays: a yearly one is still found.</summary>
    private const int PayDays = 400;

    /// <summary>A line as it is read, with what tells a loan's interest from its other transactions.</summary>
    private sealed record Row(Guid TransactionId, int Part, Guid AccountId, DateOnly Date, long Cents, string MatchText, Guid? CategoryId, Guid? PairAccountId, DateOnly? PairDate, Guid? MarkedAccountId);

    public override async Task<GetFlowResponse> GetFlow(GetFlowRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var today = clock.Today();
        var read = new Fields();
        if (!Enum.IsDefined(request.Period)) read.Wrong("period", "Choose one of the periods.");
        var date = read.Day("date", request.Date) ?? today;
        var day = DayOfMonth(read, request, date);
        var payId = read.OptionalId("pay_item_id", request.PayItemId);
        var follow = read.OptionalId("account_id", request.AccountId);
        read.ThrowIfInvalid();
        // One that is still to come is the one that ends today, whatever day it was to end on.
        if (date > today) (date, day) = (today, today.Day);

        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        var pays = (await db.RecurringItems.AsNoTracking().Include(i => i.Account).Include(i => i.Category).Where(i => i.Kind == RecurringKind.Income).ToListAsync(ct))
            .OrderBy(i => i.Schedule.Last < today).ThenByDescending(i => i.AmountNext(today).AmountCents * i.Schedule.PerYear).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).ToList();
        if (follow is not null && accounts.All(a => a.Id != follow || a.Source != BalanceSource.Transactions)) throw RpcErrors.NotFound("Account");
        if (payId is not null && pays.All(p => p.Id != payId)) throw RpcErrors.NotFound("Income");

        var pay = request.Period != FlowPeriod.PayCycle ? null : pays.Find(p => p.Id == payId) ?? pays.Find(p => p.PersonId is not null) ?? pays.Find(IsPay);
        var cycle = pay is null ? null : FlowDates.PayCycle(date, today, await ArrivedAsync(pay, date, ct));
        var first = accounts.Where(a => a.Source == BalanceSource.Transactions).Select(a => (DateOnly?)a.OpeningDate).Min();
        var isUpToADate = FlowDates.IsUpToADate(request.Period);
        var dates = cycle ?? (isUpToADate ? FlowDates.UpTo(request.Period, date, today, first, day) : FlowDates.Month(date, today, first));

        var flow = await FlowAsync(accounts, dates.From, dates.To, ct);
        var response = new GetFlowResponse
        {
            Period = cycle is not null ? FlowPeriod.PayCycle : isUpToADate ? request.Period : FlowPeriod.Month, From = dates.From.ToProto(), To = dates.To.ToProto(), Ongoing = dates.Ongoing,
            Earlier = dates.Earlier.ToProto(), Later = dates.Later.ToProto(), EarlierFrom = dates.EarlierFrom.ToProto(),
            DayOfMonth = request.Period == FlowPeriod.MonthToDate ? day : 0, PayItemId = cycle is null ? "" : pay!.Id.ToString(),
            Accounts = { flow.Accounts.Select(a => ToMessage(a, dates)) },
            Movements = { flow.Movements.Select(ToMessage) },
            Loops = { flow.Loops.Select(ToMessage) },
            Pays = { pays.Where(p => IsPay(p) || p.Id == payId).Select(p => new FlowPay { ItemId = p.Id.ToString(), Name = p.Name, Past = !IsPay(p) || p.Schedule.Last < today }) },
        };
        var moved = flow.Accounts.Select(a => a.Account.Id).ToHashSet();
        var names = await db.OnlyNamesAsync(today, ct);
        response.QuietAccountIds.AddRange(accounts.Where(a => !names.Contains(a.Id) && a.Source == BalanceSource.Transactions && !moved.Contains(a.Id) && a.OpeningDate <= dates.To && (a.ClosedOn is null || a.ClosedOn >= dates.From))
            .Select(a => a.Id.ToString()));
        (response.UnlinkedCount, response.UnlinkedCents) = await UnlinkedAsync(dates.From, dates.To, ct);
        if (request.IncludePlanned) response.Planned = await PlannedAsync(cycle is null ? null : pay, isUpToADate && dates.Ongoing ? FlowDates.Coming(request.Period, today) : PlannedDays(cycle is null ? null : pay, dates, today), ct);
        if (follow is { } one && moved.Contains(one)) response.Followed = ToMessage(one, AccountPath.Of(flow, one, await PaidToCardsAsync(dates.From, dates.To, ct), dates.From), flow);
        return response;
    }

    /// <summary>The day of the month that months to a date end on; the date's own when none is said.</summary>
    private static int DayOfMonth(Fields read, GetFlowRequest request, DateOnly date)
    {
        if (request.DayOfMonth == 0) return date.Day;
        if (request.Period != FlowPeriod.MonthToDate) read.Wrong("day_of_month", "Only a month to a date goes by a day of the month.");
        else if (request.DayOfMonth is < 1 or > 31) read.Wrong("day_of_month", "Choose a day from 1 to 31.");
        else if (!FlowDates.EndsOn(date, request.DayOfMonth)) read.Wrong("day_of_month", "The date must be this day of its month, or its last day when it has no such day.");
        return request.DayOfMonth;
    }

    /// <summary>The payments from an account to a card with both sides in the period, each with the lines of the purchases it settled, as far as it can have paid for them.</summary>
    private async Task<IReadOnlyList<CardPaid>> PaidToCardsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var payments = await (from t in db.Transactions.AsNoTracking()
                              join card in db.Accounts on t.AccountId equals card.Id
                              join p in db.Transactions on t.TransferId equals p.TransferId
                              where t.TransferId != null && p.Id != t.Id && t.AmountCents > 0 && card.Kind == AccountKind.CreditCard && t.Date >= @from && t.Date <= to && p.Date >= @from && p.Date <= to
                              select new { t.Id, t.AccountId, FromId = p.AccountId, t.AmountCents, t.Date }).ToListAsync(ct);
        var ids = payments.Select(p => p.Id).ToArray();
        var bought = await CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => t.SettledBy != null && ids.Contains(t.SettledBy.Value))).ToListAsync(ct);
        var categories = bought.Count == 0 ? [] : await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var byPayment = bought.Where(l => PaymentSettler.CanPayFor(l.SettledFor, l.SaidForId, l.CategoryId is { } id && categories[id].Kind == CategoryKind.Income)).ToLookup(l => l.SettledBy!.Value, l => new FlowLine(l.AccountId, l.Date, l.AmountCents, l.CategoryId is { } id ? categories[id] : null));
        return [.. payments.Select(p => new CardPaid(p.AccountId, p.FromId, p.Date, p.AmountCents, [.. byPayment[p.Id]]))];
    }

    /// <summary>Whether months can go by it: anything that comes in regularly but interest, which comes each month on its own.</summary>
    internal static bool IsPay(RecurringItemEntity item) => item.PersonId is not null || !new[] { item.Category?.Name, item.Name, item.MatchText }.Any(t => t?.Contains("Interest", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The period's own days. A cycle that isn't over goes on to the day before its next pay. That one may be late already, and the last may have come early.</summary>
    /// <param name="pay">The income the period goes by; null for any but a pay cycle.</param>
    private (DateOnly From, DateOnly To) PlannedDays(RecurringItemEntity? pay, FlowDates dates, DateOnly today) =>
        (dates.From, pay is not null && dates.Ongoing && pay.Schedule.NextAfter(dates.From.AddDays(occurrences.Match.DaysBefore)) is { } next && next > today ? next.AddDays(-1) : dates.To);

    /// <param name="pay">The income the period goes by; null for any but a pay cycle.</param>
    private async Task<PlannedFlow> PlannedAsync(RecurringItemEntity? pay, (DateOnly From, DateOnly To) days, CancellationToken ct)
    {
        var (match, from, to) = (occurrences.Match, days.From, days.To);
        var dues = await occurrences.BetweenAsync(from.AddDays(-match.DaysAfter), to.AddDays(match.DaysBefore), ct);
        var planned = PlannedRoute.Of(dues.Where(d => DayOf(d) >= from && DayOf(d) <= to), await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct));
        return new()
        {
            From = from.ToProto(), To = to.ToProto(),
            Movements =
            {
                planned.Movements.Select(m => new PlannedMovement
                {
                    Movement = new()
                    {
                        From = ToMessage(m.From), To = ToMessage(m.To), AmountCents = m.Cents, OneWayCents = m.OneWayCents, Count = m.Dues.Count,
                        FirstDate = m.Dues.Min(d => d.Occurrence.Due).ToProto(), LastDate = m.Dues.Max(d => d.Occurrence.Due).ToProto(),
                    },
                    Dues = { m.Dues.Select(RecurringGrpcService.ToMessage) },
                }),
            },
            Loops = { planned.Loops.Select(ToMessage) },
        };

        // The cycle began when its pay arrived, which may not be the day it was due.
        DateOnly DayOf(ItemOccurrence due) => due.Item.Id == pay?.Id && due.Occurrence.PaidOn is { } arrived ? arrived : due.Occurrence.Due;
    }

    private async Task<MoneyFlow> FlowAsync(IReadOnlyList<AccountEntity> accounts, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var before = await db.Transactions.Where(t => t.Date < from).GroupBy(t => t.AccountId).Select(g => new { g.Key, Cents = g.Sum(t => t.AmountCents) }).ToDictionaryAsync(g => g.Key, g => g.Cents, ct);
        var rows = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => t.Date >= @from && t.Date <= to))
                          join t in db.Transactions on l.TransactionId equals t.Id
                          from pair in db.Transactions.Where(p => p.TransferId != null && p.TransferId == t.TransferId && p.Id != t.Id).DefaultIfEmpty()
                          orderby l.Date, l.TransactionId, l.Part
                          select new Row(l.TransactionId, l.Part, l.AccountId, l.Date, l.AmountCents, t.MatchText, l.CategoryId, (Guid?)pair.AccountId, (DateOnly?)pair.Date, t.TransferAccountId)).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var loans = accounts.Where(a => a.Kind.IsLoan()).Select(a => a.Id).ToHashSet();
        var charged = rows.Where(r => loans.Contains(r.AccountId) && r.PairAccountId is null && r.MarkedAccountId is null).GroupBy(r => r.TransactionId)
            .SelectMany(g => InterestIn([.. g])).Select(r => (r.TransactionId, r.Part)).ToHashSet();
        return MoneyFlow.Of(
            [.. accounts.Select(a => new FlowingAccount(a.Id, a.Name, a.Kind, a.Source != BalanceSource.Transactions, a.OpeningDate, a.ClosedOn, a.OpeningBalanceCents + before.GetValueOrDefault(a.Id)))],
            [.. rows.Select(r => new FlowLine(r.AccountId, r.Date, r.Cents, CategoryOf(r), r.PairAccountId is { } id ? (id, r.PairDate!.Value) : null, r.MarkedAccountId, charged.Contains((r.TransactionId, r.Part))))],
            from, to);

        CategoryEntity? CategoryOf(Row row) => row.CategoryId is { } id ? categories[id] : null;

        // The same words and categories as the interest check goes by. Of a split one, the parts with a category for interest.
        IEnumerable<Row> InterestIn(IReadOnlyList<Row> transaction)
        {
            var lines = transaction.Select(r => new LoanLine(r.TransactionId, r.Part > 0, r.Date, r.Cents, r.MatchText, CategoryOf(r)?.Name)).ToList();
            var (charges, corrections) = InterestTransactions.Find(lines);
            if (charges.Count + corrections.Count == 0) return [];
            var sorted = transaction.Where((_, i) => InterestTransactions.IsSortedAsInterest(lines[i])).ToList();
            return sorted.Count > 0 ? sorted : transaction;
        }
    }

    /// <summary>The days an income's pays arrived, whether or not they were before it was first due: by its words and amounts, and as someone said.</summary>
    private async Task<IReadOnlyCollection<DateOnly>> ArrivedAsync(RecurringItemEntity pay, DateOnly date, CancellationToken ct)
    {
        var (from, to) = (date.AddDays(-PayDays), date.AddDays(PayDays));
        var (dues, match) = (RecurringOccurrences.ToDues(pay), occurrences.Match);
        var said = await db.RecurringExceptions.AsNoTracking().Where(x => x.Kind == ExceptionKind.PaidBy && x.TransactionId != null).Select(x => new { x.ItemId, Id = x.TransactionId!.Value }).ToListAsync(ct);
        var own = said.Where(x => x.ItemId == pay.Id).Select(x => x.Id).ToList();
        var others = said.Where(x => x.ItemId != pay.Id).Select(x => x.Id).ToHashSet();
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= from && t.Date <= to && t.TransferId == null && t.TransferAccountId == null
                && (own.Contains(t.Id) || (t.AccountId == pay.AccountId && t.AmountCents > 0 && t.MatchText.Contains(pay.MatchText))))
            .Select(t => new Recurring.Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, null, null, false)).ToListAsync(ct);
        return [.. rows.Where(r => own.Contains(r.Id) || (!others.Contains(r.Id) && dues.Any(d => OccurrenceMatcher.Recognises(d, r, match)))).Select(r => r.Date)];
    }

    /// <summary>How many transfers there may be with a side in the period. One side can be in several suggestions and still be one transfer.</summary>
    private async Task<(int Count, long Cents)> UnlinkedAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var open = (await TransferCandidates.SuggestAsync(db, TransferRules.Of(home), ct)).Where(s => s.IsOpen).ToList();
        var ids = open.SelectMany(s => new[] { s.OutId, s.InId }).Distinct().ToArray();
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.Date, t.AmountCents }).ToDictionaryAsync(t => t.Id, ct);
        var groups = TransferMatcher.Groups(open.Where(s => IsIn(s.OutId) || IsIn(s.InId)));
        return (groups.Sum(g => g.Count), groups.Sum(g => g.Count * rows[g.Ins.First()].AmountCents));

        bool IsIn(Guid id) => rows[id].Date >= from && rows[id].Date <= to;
    }

    private static FlowAccount ToMessage(AccountFlow flow, FlowDates dates) => new()
    {
        AccountId = flow.Account.Id.ToString(), Name = flow.Account.Name, Kind = flow.Account.Kind, StartedCents = flow.StartedCents, InCents = flow.InCents, OutCents = flow.OutCents,
        ChargedCents = flow.ChargedCents, EndedCents = flow.EndedCents, Step = flow.Step,
        OpenedOn = flow.Account.OpenedOn >= dates.From ? flow.Account.OpenedOn.ToProto() : null,
        ClosedOn = flow.Account.ClosedOn is { } closed && closed <= dates.To ? closed.ToProto() : null,
    };

    private static FlowMovement ToMessage(Movement movement) => new()
    {
        From = ToMessage(movement.From), To = ToMessage(movement.To), AmountCents = movement.Cents, Count = movement.Count, FirstDate = movement.First.ToProto(), LastDate = movement.Last.ToProto(),
        OneWayCents = movement.OneWayCents, CategoryId = movement.CategoryId?.ToString() ?? "",
    };

    private static FollowedAccount ToMessage(Guid account, AccountPath path, MoneyFlow flow) => new()
    {
        AccountId = account.ToString(),
        AccountIds = { flow.Accounts.Where(a => path.AccountIds.Contains(a.Account.Id)).Select(a => a.Account.Id.ToString()) },
        Movements = { path.Movements.Select(ToMessage) },
        Cards =
        {
            path.Cards.Select(c => new CardOnTheWay
            {
                AccountId = c.CardId.ToString(), PaidCents = c.PaidCents, MatchedCents = c.MatchedCents, Exact = c.Exact, PaidFor = { c.For.Select(ToMessage) }, BoughtBeforeCents = c.BeforeCents,
            }),
        },
    };

    private static FlowLoop ToMessage(Loop loop) => new() { AmountCents = loop.Cents, AccountIds = { loop.AccountIds.Select(id => id.ToString()) } };

    private static FlowEnd ToMessage(End end) => new() { Kind = end.Kind, AccountId = end.AccountId?.ToString() ?? "", Name = end.Name };
}
