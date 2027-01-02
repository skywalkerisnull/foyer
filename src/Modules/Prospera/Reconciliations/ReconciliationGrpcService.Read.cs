using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Reconciliations;

/// <summary>What the pages show: how far each account is reconciled, and one reconciliation with its transactions.</summary>
public sealed partial class ReconciliationGrpcService
{
    private const int LinesPerPage = 100;

    public override async Task<ListReconcileAccountsResponse> ListReconcileAccounts(ListReconcileAccountsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.Source == BalanceSource.Transactions && a.ClosedOn == null)
            .OrderBy(a => a.Name).ThenBy(a => a.Id).Select(a => a.Id).ToListAsync(ct);
        var statements = await db.StatementsAsync(accounts, ct);
        // The last statement of each account first, and not for each payment that's counted.
        var last = db.Reconciliations.Where(r => r.IsFinished).GroupBy(r => r.AccountId).Select(g => new { AccountId = g.Key, Date = (DateOnly?)g.Max(r => r.StatementDate) });
        var counts = await (from t in db.Unreconciled()
                            where accounts.Contains(t.AccountId)
                            join l in last on t.AccountId equals l.AccountId into its
                            from l in its.DefaultIfEmpty()
                            group t.Date <= l.Date by t.AccountId into g
                            select new { g.Key, Count = g.Count(), Earlier = g.Count(isEarlier => isEarlier) })
            .ToDictionaryAsync(g => g.Key, ct);
        var open = await db.Reconciliations.Where(r => !r.IsFinished && accounts.Contains(r.AccountId)).ToDictionaryAsync(r => r.AccountId, r => r.StatementDate, ct);

        return new()
        {
            Accounts =
            {
                accounts.OrderBy(id => statements[id].LastOrDefault()?.Date ?? DateOnly.MinValue).Select(id =>
                {
                    var row = new ReconcileAccount { AccountId = id.ToString(), ReconciledTo = statements[id].LastOrDefault()?.Date.ToProto() };
                    if (counts.GetValueOrDefault(id) is { } count) (row.UnreconciledCount, row.EarlierCount) = (count.Count, count.Earlier);
                    if (statements[id].FirstOrDefault(s => s.DifferenceCents != 0) is { } wrong)
                    {
                        (row.DisagreesOn, row.DisagreesCents) = (wrong.Date.ToProto(), wrong.DifferenceCents);
                    }

                    if (open.TryGetValue(id, out var date)) row.OpenStatementDate = date.ToProto();
                    return row;
                }),
            },
        };
    }

    public override async Task<GetReconciliationResponse> GetReconciliation(GetReconciliationRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var accountId = read.Id("account_id", request.AccountId);
        if (request.Page < 0) read.Wrong("page", "Ask for page 1 or later.");
        read.ThrowIfInvalid();

        var account = RequireReconcilable(await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct) ?? throw RpcErrors.NotFound("Account"));
        var statements = (await db.StatementsAsync([account.Id], ct))[account.Id].ToList();
        var response = new AccountReconciliation { AccountId = account.Id.ToString(), Page = 1, PageSize = LinesPerPage };
        response.Finished.AddRange(statements.AsEnumerable().Reverse().Select(s => new FinishedStatement
        {
            Id = s.Id.ToString(), StatementDate = s.Date.ToProto(), ClosingCents = s.ClosingCents, DifferenceCents = s.DifferenceCents, Version = s.Version, TransactionCount = s.Count,
        }));

        var row = await db.Reconciliations.AsNoTracking().SingleOrDefaultAsync(r => r.AccountId == account.Id && !r.IsFinished, ct);
        if (row is null) return new() { Reconciliation = response };

        response.Open = await ToMessageAsync(account, row, ct);
        var lines = db.Unreconciled().Where(t => t.AccountId == account.Id && t.Date <= row.StatementDate);
        response.LineCount = await lines.CountAsync(ct);
        // A page that has gone, because transactions did, gives the last there is.
        response.Page = Math.Clamp(request.Page, 1, Math.Max(1, (response.LineCount + LinesPerPage - 1) / LinesPerPage));
        response.Lines.AddRange(await lines.OrderBy(t => t.Date).ThenBy(t => t.Id).Skip((response.Page - 1) * LinesPerPage).Take(LinesPerPage)
            .Select(t => t.Id).ToListAsync(ct) is var shown ? await LinesAsync(shown, row.Id, ct) : []);
        response.Hints.AddRange(await HintsAsync(account, row, response.Open.DifferenceCents, statements, ct));
        return new() { Reconciliation = response };
    }

    /// <summary>These transactions as lines, oldest first.</summary>
    private async Task<IReadOnlyList<ReconcileLine>> LinesAsync(IReadOnlyCollection<Guid> ids, Guid reconciliationId, CancellationToken ct)
    {
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new
            {
                t.Id, t.Date, t.AmountCents, t.Description,
                Ticked = db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && k.ReconciliationId == reconciliationId),
                Other = t.TransferAccountId ?? db.Transactions.Where(o => o.TransferId != null && o.TransferId == t.TransferId && o.Id != t.Id).Select(o => (Guid?)o.AccountId).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return [.. rows.Select(t => new ReconcileLine
        {
            TransactionId = t.Id.ToString(), Date = t.Date.ToProto(), AmountCents = t.AmountCents, Description = t.Description, Ticked = t.Ticked,
            TransferAccountId = t.Other?.ToString() ?? "",
        })];
    }

    private async Task<Reconciliation> ToMessageAsync(AccountEntity account, ReconciliationEntity row, CancellationToken ct)
    {
        var before = (await db.StatementsAsync([account.Id], ct))[account.Id].LastOrDefault(s => s.Date < row.StatementDate);
        var start = before?.ReconciledCents ?? account.OpeningBalanceCents;
        var ticked = await (from k in db.ReconciliationTicks
                            join t in db.Transactions on k.TransactionId equals t.Id
                            where k.ReconciliationId == row.Id && t.Date <= row.StatementDate
                            group t.AmountCents by k.ReconciliationId into g
                            select new { Cents = g.Sum(), Count = g.Count() }).SingleOrDefaultAsync(ct);
        return new()
        {
            Id = row.Id.ToString(),
            StatementDate = row.StatementDate.ToProto(),
            ClosingCents = row.ClosingCents,
            Version = row.Version,
            StartCents = start,
            TickedCents = start + (ticked?.Cents ?? 0),
            DifferenceCents = row.ClosingCents - start - (ticked?.Cents ?? 0),
            TickedCount = ticked?.Count ?? 0,
        };
    }

    private async Task<IReadOnlyList<DifferenceHint>> HintsAsync(AccountEntity account, ReconciliationEntity row, long difference, IReadOnlyList<Statement> statements, CancellationToken ct)
    {
        if (difference == 0) return [];
        var until = row.StatementDate;
        var own = db.Unreconciled().Where(t => t.AccountId == account.Id);
        var lines = await own.Where(t => t.Date <= until)
            .Select(t => new Line(t.Id, t.Date, t.AmountCents, t.MatchText, db.ReconciliationTicks.Any(k => k.TransactionId == t.Id), false)).ToListAsync(ct);
        var after = await own.Where(t => t.Date > until && t.Date <= until.AddDays(DifferenceFinder.AfterDays))
            .Select(t => new Line(t.Id, t.Date, t.AmountCents, t.MatchText, false, false)).ToListAsync(ct);
        List<Line> reconciled = [];
        if (lines.Count > 0 && statements.Count > 0)
        {
            // Only what is near enough to be the same thing as one of those still to be reconciled.
            var from = DateOnly.FromDayNumber(Math.Max(0, lines.Min(l => l.Date).DayNumber - DifferenceFinder.RepeatDays));
            var unreconciled = own.Select(t => t.Id);
            reconciled = await db.Transactions.Where(t => t.AccountId == account.Id && t.Date >= from && t.Date <= until && !unreconciled.Contains(t.Id))
                .Select(t => new Line(t.Id, t.Date, t.AmountCents, t.MatchText, false, true)).ToListAsync(ct);
        }

        var found = DifferenceFinder.Find(new(difference, until, lines, reconciled, after,
            await EarlierAsync(account, until, statements, ct), statements.Count == 0, account.OpeningDate, account.OpeningBalanceCents));

        var named = found.SelectMany(h => new[] { h.Line?.Id, h.Other?.Id }).OfType<Guid>().Distinct().ToList();
        var shown = (await LinesAsync(named, row.Id, ct)).ToDictionary(l => Guid.Parse(l.TransactionId));
        var settled = reconciled.Select(l => l.Id).ToHashSet();
        return [.. found.Select(h => new DifferenceHint
        {
            Kind = h.Type switch
            {
                HintType.TickExact => HintKind.TickExact,
                HintType.UntickExact => HintKind.UntickExact,
                HintType.WrongSign => HintKind.WrongSign,
                HintType.Repeat => HintKind.Repeat,
                HintType.JustAfter => HintKind.JustAfter,
                HintType.EarlierStatement => HintKind.EarlierStatement,
                _ => HintKind.OpeningBalance,
            },
            Line = h.Line is { } line ? shown[line.Id] : null,
            Other = h.Other is { } other ? shown[other.Id] : null,
            Date = h.Date?.ToProto(),
            Cents = h.Cents,
            OneReconciled = h.Line is { } first && settled.Contains(first.Id) || h.Other is { } second && settled.Contains(second.Id),
        })];
    }

    /// <summary>The first statement before this one that doesn't come to its transactions, reconciled or only recorded.</summary>
    private async Task<(DateOnly, long)?> EarlierAsync(AccountEntity account, DateOnly until, IReadOnlyList<Statement> statements, CancellationToken ct)
    {
        var first = statements.Where(s => s.Date < until && s.DifferenceCents != 0).Select(s => ((DateOnly Date, long Cents)?)(s.Date, s.DifferenceCents)).FirstOrDefault();
        var reconciled = statements.Select(s => s.Date).ToList();
        var recorded = await db.RecordedValues.AsNoTracking()
            .Where(v => v.AccountId == account.Id && v.Date < until && !reconciled.Contains(v.Date))
            .OrderBy(v => v.Date)
            .Select(v => new { v.Date, Out = v.AmountCents - account.OpeningBalanceCents - (db.Transactions.Where(t => t.AccountId == v.AccountId && t.Date <= v.Date).Sum(t => (long?)t.AmountCents) ?? 0) })
            .ToListAsync(ct);
        return recorded.FirstOrDefault(v => v.Out != 0 && (first is null || v.Date < first.Value.Date)) is { } check ? (check.Date, check.Out) : first;
    }
}
