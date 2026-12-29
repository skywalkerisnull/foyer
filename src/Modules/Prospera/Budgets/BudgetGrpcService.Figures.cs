using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Budgets;

/// <summary>What a budget comes to. Each answer reads the database as it was at one moment, so its figures agree with each other.</summary>
public sealed partial class BudgetGrpcService
{
    private const int WeeksShown = 53;
    private const int WeeksSuggestedFrom = 13;

    /// <summary>A week or a month, and the day its figures are up to.</summary>
    private readonly record struct Period(DateOnly From, DateOnly To, DateOnly AsAt);

    [AssistantMayRead]
    public override async Task<GetBudgetPeriodResponse> GetBudgetPeriod(GetBudgetPeriodRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, day) = ReadDay("budget_id", request.BudgetId, request.View, request.Date);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var period = await PeriodAsync(id, request.View, day, ct);
        // Any budget made by the way is kept.
        await moment.CommitAsync(ct);
        return new() { Period = period };
    }

    /// <summary>A budget's week or month. In one transaction, so its figures agree with each other.</summary>
    private async Task<BudgetPeriod> PeriodAsync(Guid id, BudgetView view, DateOnly day, CancellationToken ct)
    {
        var starts = (await weekRule.ReadAsync(ct)).Starts;
        var period = PeriodOf(view, day, starts);
        var scheme = await SchemeAsync(id, ct);
        var weeks = view == BudgetView.Month ? BudgetCalendar.WeeksOf(period.From, period.To, starts) : [];
        var today = clock.Today();
        var totals = await lines.TotalsAsync(scheme, [period.From, BudgetCalendar.WeekStart(period.AsAt, starts), .. weeks.Select(w => w.From)], period.AsAt, ct);
        var moves = await MovesAsync(scheme, ct);
        var spending = scheme.Envelopes.Where(e => e.Kind == EnvelopeKind.Spending).Select(e => Input(e, scheme, totals, moves)).ToList();
        var outlook = period.From <= today && today <= period.To ? await OutlookAsync(scheme, totals, moves, period.From, ct) : null;
        if (outlook is not null) await WarnAsync(outlook.Safe, scheme, ct);
        var planned = (outlook?.Dues ?? await DuesAsync(scheme, period.From, period.To, ct))
            .Where(d => d.Date >= period.From && d.Date <= period.To && d.Date >= scheme.Budget.StartWeek && d.State != OccurrenceState.Skipped).ToList();
        var bills = planned.Where(d => d.IsBill).ToList();
        var owed = (await OwedAsync(scheme, period.AsAt, ct)).ToDictionary(o => o.BudgetId, o => o.Cents);
        var weekly = WeeklyPlanOf(scheme, await occurrences.ItemsAsync(ct));

        return new()
        {
            BudgetId = id.ToString(),
            From = period.From.ToProto(),
            To = period.To.ToProto(),
            AsAt = period.AsAt.ToProto(),
            Envelopes =
            {
                scheme.Envelopes.Where(e => Runs(e, scheme, period.From, period.To))
                    .Select(e => WithBills(ToLine(e, EnvelopeLedger.Figures(Input(e, scheme, totals, moves), period.From, period.To, period.AsAt)), outlook)),
            },
            IncomeActualCents = Sum(LineKind.Income),
            ContributionsInActualCents = Sum(LineKind.ContributionIn),
            ContributionsOutActualCents = -Sum(LineKind.ContributionOut),
            NoEnvelopeCents = -Sum(LineKind.NoEnvelope),
            UnsortedCents = -Sum(LineKind.Unsorted),
            UnsortedCount = Of(LineKind.Unsorted).Sum(t => t.Count),
            Weeks = { weeks.Select(w => ToWeek(w, [.. spending.Select(e => EnvelopeLedger.Figures(e, w.From, w.To, period.AsAt))])) },
            IncomePlannedCents = Planned(LineKind.Income),
            ContributionsInPlannedCents = Planned(LineKind.ContributionIn),
            ContributionsOutPlannedCents = -Planned(LineKind.ContributionOut),
            BillsPlannedCents = -bills.Sum(d => d.Cents),
            BillsActualCents = -bills.Sum(d => d.ActualCents ?? 0),
            WeeklyPlan = weekly,
            SafeToSpend = outlook?.Safe,
            Between =
            {
                totals.Where(t => t.From >= period.From && t.OtherBudgetId is not null).Select(t => t.OtherBudgetId!.Value).Union(owed.Keys).Order().Select(other => new BudgetBetween
                {
                    BudgetId = other.ToString(), PaidByCents = With(other, LineKind.PaidBy), PaidForCents = -With(other, LineKind.PaidFor), PaidBackCents = With(other, LineKind.PaidBack),
                    OwedCents = owed.GetValueOrDefault(other),
                }),
            },
        };

        IEnumerable<BudgetTotal> Of(LineKind kind) => totals.Where(t => t.Kind == kind && t.From >= period.From);
        long With(Guid other, LineKind kind) => Of(kind).Where(t => t.OtherBudgetId == other).Sum(t => t.AmountCents);
        long Sum(LineKind kind) => Of(kind).Sum(t => t.AmountCents);
        long Planned(LineKind kind) => planned.Where(d => d.Counted.Kind == kind).Sum(d => d.Cents);
        static PeriodWeek ToWeek((DateOnly From, DateOnly To) week, List<EnvelopeFigures> figures) => new()
        {
            From = week.From.ToProto(), To = week.To.ToProto(), BudgetCents = figures.Sum(f => f.BudgetCents), SpentCents = figures.Sum(f => f.SpentCents),
        };
    }

    public override async Task<SuggestEnvelopesResponse> SuggestEnvelopes(SuggestEnvelopesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("budget_id", request.BudgetId);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var scheme = await SchemeAsync(id, ct);
        var response = new SuggestEnvelopesResponse();
        var starts = (await weekRule.ReadAsync(ct)).Starts;
        var thisWeek = BudgetCalendar.WeekStart(clock.Today(), starts);
        if (await lines.FirstDateAsync(scheme, ct) is { } first && first < thisWeek)
        {
            var (from, to) = (BudgetCalendar.WeekStart(first, starts), thisWeek.AddDays(-1));
            if (from < thisWeek.AddDays(-7 * WeeksSuggestedFrom)) from = thisWeek.AddDays(-7 * WeeksSuggestedFrom);
            var closed = await db.Accounts.Where(a => a.ClosedOn != null).Select(a => a.Id).ToListAsync(ct);
            var archived = await db.Categories.Where(c => c.Archived).Select(c => c.Id).ToListAsync(ct);
            var paying = (await occurrences.ItemsAsync(ct)).Where(i => i.AmountNext(clock.Today()).AmountCents < 0 && scheme.IsOurs(i.AccountId) && i.Schedule.NextAfter(clock.Today().AddDays(-1)) is not null).ToList();
            var found = (await lines.UncoveredAsync(scheme, from, to, ct))
                .Where(s => s.Cents > 0 && !(s.CategoryId is { } category && archived.Contains(category)) && !(s.AccountId is { } account && closed.Contains(account)));
            var count = (thisWeek.DayNumber - from.DayNumber) / 7;
            (response.From, response.To) = (from.ToProto(), to.ToProto());
            response.Suggestions.AddRange(found.Select(s => ToSuggestion(s, count, paying)).OrderByDescending(s => s.WeeklyCents).ThenBy(s => s.CategoryId, StringComparer.Ordinal).ThenBy(s => s.AccountId, StringComparer.Ordinal));
        }

        await moment.CommitAsync(ct);
        return response;

        static EnvelopeSuggestion ToSuggestion(BudgetSpending spent, int weeks, List<RecurringItemEntity> paying)
        {
            var inLumps = spent.Weeks * 3 < weeks
                || paying.Exists(i => i.Kind == RecurringKind.Transfer ? spent.AccountId is { } account && i.OtherAccountId == account : spent.CategoryId is { } category && i.CategoryId == category);
            var perDollar = 100L * weeks;
            return new()
            {
                CategoryId = spent.CategoryId?.ToString() ?? "",
                AccountId = spent.AccountId?.ToString() ?? "",
                Kind = inLumps ? EnvelopeKind.SetAside : EnvelopeKind.Spending,
                WeeklyCents = (spent.Cents + perDollar - 1) / perDollar * 100,
                SpentCents = spent.Cents,
                TransactionCount = spent.Count,
            };
        }
    }

    public override async Task<ListBudgetLinesResponse> ListBudgetLines(ListBudgetLinesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, day) = ReadDay("budget_id", request.BudgetId, request.View, request.Date);
        if (!Enum.IsDefined(request.Kind)) throw RpcErrors.Invalid("kind", "Choose what the transactions count as.");
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var period = PeriodOf(request.View, day, (await weekRule.ReadAsync(ct)).Starts);
        var found = await lines.ForAsync(await SchemeAsync(id, ct), period.From, period.AsAt, ct);
        var messages = await ToMessagesAsync([.. found.Where(l => request.Kind == LineKind.Unspecified || l.Kind == request.Kind)], ct);
        await moment.CommitAsync(ct);
        return new() { Lines = { messages } };
    }

    public override async Task<GetEnvelopeResponse> GetEnvelope(GetEnvelopeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (id, day) = ReadDay("id", request.Id, request.View, request.Date);
        var today = clock.Today();
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var budgetId = await db.Envelopes.Where(e => e.Id == id).Select(e => (Guid?)e.BudgetId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Envelope");
        var scheme = await SchemeAsync(budgetId, ct);
        var envelope = scheme.Envelopes.Single(e => e.Id == id);

        var starts = (await weekRule.ReadAsync(ct)).Starts;
        var (period, thisWeek) = (PeriodOf(request.View, day, starts), BudgetCalendar.WeekStart(today, starts));
        var weeks = Enumerable.Range(0, WeeksShown).Select(back => thisWeek.AddDays(-7 * back)).Where(week => Runs(envelope, scheme, week, week.AddDays(6))).ToList();
        var totals = await lines.TotalsAsync(scheme, [period.From, period.To.AddDays(1), .. weeks], today, ct);
        var input = Input(envelope, scheme, totals, await MovesAsync(scheme, ct));
        var figures = Runs(envelope, scheme, period.From, period.To) ? EnvelopeLedger.Figures(input, period.From, period.To, period.AsAt) : new EnvelopeFigures(0, 0, 0, 0, 0);
        var spending = (await lines.ForAsync(scheme, period.From, period.AsAt, ct)).Where(l => l.EnvelopeId == id).ToList();
        var response = new GetEnvelopeResponse
        {
            Envelope = ToMessage(envelope, scheme, await occurrences.ItemsAsync(ct)),
            From = period.From.ToProto(),
            To = period.To.ToProto(),
            Figures = ToLine(envelope, figures),
            Weeks = { weeks.Select(week => new EnvelopeWeek { Week = week.ToProto(), Figures = ToLine(envelope, EnvelopeLedger.Figures(input, week, week.AddDays(6), today)) }) },
            Lines = { await ToMessagesAsync(spending, ct) },
        };
        await moment.CommitAsync(ct);
        return response;
    }

    private (Guid Id, DateOnly Day) ReadDay(string idField, string idText, BudgetView view, Google.Type.Date? date)
    {
        var (read, today) = (new Fields(), clock.Today());
        var id = read.Id(idField, idText);
        var day = read.PlanDay("date", date, today) ?? today;
        if (!Enum.IsDefined(view)) read.Wrong("view", "Choose a week or a month.");
        read.ThrowIfInvalid();
        return (id!.Value, day);
    }

    private Period PeriodOf(BudgetView view, DateOnly day, DayOfWeek starts)
    {
        var (from, to) = view == BudgetView.Month ? BudgetCalendar.MonthOf(day) : (BudgetCalendar.WeekStart(day, starts), BudgetCalendar.WeekStart(day, starts).AddDays(6));
        return new(from, to, to < clock.Today() ? to : clock.Today());
    }

    /// <summary>Whether an envelope is in a budget at some time between two dates.</summary>
    private static bool Runs(EnvelopeEntity envelope, BudgetScheme scheme, DateOnly from, DateOnly to) =>
        scheme.StartOf(envelope) <= to && !(envelope.ArchivedFrom <= from);

    /// <summary>
    /// What the ledger needs to know about an envelope. Each total stands on the first day of its stretch, so the totals must
    /// have been asked for with every period's first day, and the day after its last one unless they stop there.
    /// </summary>
    private static EnvelopeInput Input(EnvelopeEntity envelope, BudgetScheme scheme, IReadOnlyList<BudgetTotal> totals, IReadOnlyList<EnvelopeMoveEntity> moves) => new(
        scheme.StartOf(envelope),
        envelope.OpeningCents,
        [.. envelope.Amounts.Select(a => (a.FromWeek, a.WeeklyCents))],
        [.. totals.Where(t => t.EnvelopeId == envelope.Id).Select(t => (t.From, -t.AmountCents))],
        [
            .. moves.Where(m => m.ToEnvelopeId == envelope.Id).Select(m => (m.Date, m.AmountCents)),
            .. moves.Where(m => m.FromEnvelopeId == envelope.Id).Select(m => (m.Date, -m.AmountCents)),
        ],
        envelope.ArchivedFrom);

    private Task<List<EnvelopeMoveEntity>> MovesAsync(BudgetScheme scheme, CancellationToken ct) =>
        db.EnvelopeMoves.AsNoTracking().Where(m => m.BudgetId == scheme.Budget.Id && m.Date >= scheme.Budget.StartWeek).ToListAsync(ct);

    private static EnvelopeLine ToLine(EnvelopeEntity envelope, EnvelopeFigures figures) => new()
    {
        EnvelopeId = envelope.Id.ToString(),
        Name = envelope.Name,
        Kind = envelope.Kind,
        CarriedInCents = figures.CarriedInCents,
        BudgetCents = figures.BudgetCents,
        SpentCents = figures.SpentCents,
        MovedCents = figures.MovedCents,
        LeftCents = figures.LeftCents,
        OverCents = Math.Max(0, -figures.LeftCents),
    };

    private async Task<IReadOnlyList<Contracts.V1.BudgetLine>> ToMessagesAsync(IReadOnlyList<BudgetLine> found, CancellationToken ct)
    {
        var ids = found.Select(l => l.TransactionId).Distinct().ToList();
        var transactions = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.AccountId, t.Description }).ToDictionaryAsync(t => t.Id, ct);
        return [.. found.Select(l => new Contracts.V1.BudgetLine
        {
            TransactionId = l.TransactionId.ToString(),
            Part = l.Part,
            Date = l.Date.ToProto(),
            AmountCents = l.AmountCents,
            Kind = l.Kind,
            EnvelopeId = l.EnvelopeId?.ToString() ?? "",
            CategoryId = l.CategoryId?.ToString() ?? "",
            AccountId = transactions[l.TransactionId].AccountId.ToString(),
            Description = transactions[l.TransactionId].Description,
            OtherBudgetId = l.OtherBudgetId?.ToString() ?? "",
        })];
    }
}
