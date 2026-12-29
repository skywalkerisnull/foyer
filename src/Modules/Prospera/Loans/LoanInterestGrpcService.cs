using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Reconciliations;
using Prospera.Server.Transactions;
using DaySpan = Prospera.Forecasting.DaySpan;
using RateStep = Prospera.Forecasting.RateStep;

namespace Prospera.Server.Loans;

/// <summary>Checks the interest charged on loans. It only reads.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class LoanInterestGrpcService(ProsperaDbContext db, HouseholdClock clock) : LoanInterestService.LoanInterestServiceBase
{
    public override async Task<CheckLoanInterestResponse> CheckLoanInterest(CheckLoanInterestRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var loan = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (loan?.Kind.Terms() != TermsKind.Loan) throw RpcErrors.NotFound("Loan");
        if (loan.Source == BalanceSource.Values) return new() { Block = InterestCheckBlock.FromValues };
        var terms = await db.AccountTerms.AsNoTracking().Include(t => t.RateSteps).Include(t => t.Offsets).AsSplitQuery().SingleOrDefaultAsync(t => t.AccountId == id && t.Kind == TermsKind.Loan, ct);
        if (terms is null || terms.RateSteps.Count == 0) return new() { Block = InterestCheckBlock.NoRate };

        var today = clock.Today();
        // Its offsets at any time. One that is closed since still held what it held, and one that became something else was one for its time.
        var named = terms.Offsets.Where(o => !(o.From > today)).Select(o => o.OffsetId).ToHashSet();
        var ended = terms.Offsets.Where(o => o.To is not null).Select(o => o.OffsetId).ToHashSet();
        var offsets = await db.Accounts.AsNoTracking().Where(a => named.Contains(a.Id) && (a.Kind == AccountKind.Transaction || a.Kind == AccountKind.Savings || a.Kind == AccountKind.Offset || ended.Contains(a.Id)) && a.Source == BalanceSource.Transactions).OrderBy(a => a.Id).ToListAsync(ct);
        var elsewhere = (await db.AccountOffsets.AsNoTracking().Where(o => named.Contains(o.OffsetId) && o.LoanId != id).ToListAsync(ct)).ToLookup(o => o.OffsetId, o => o.Days);
        var ids = offsets.Select(o => o.Id).Append(id).ToList();
        var entries = (await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date <= today).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => new Entry(t.Date, t.AmountCents));

        var stated = (await db.RecordedValues.AsNoTracking().Where(v => ids.Contains(v.AccountId) && v.Date <= today).OrderBy(v => v.Date).Select(v => new { v.AccountId, v.Date, v.AmountCents }).ToListAsync(ct))
            .ToLookup(v => v.AccountId, v => new Entry(v.Date, v.AmountCents));
        // The check holds a statement against the end of its day. What a reconciliation left for the next statement, though
        // dated by then, is added back, or the two would look apart when they aren't.
        var carried = new Dictionary<(Guid, DateOnly), long>();
        foreach (var statement in (await db.StatementsAsync(ids, ct)).SelectMany(s => s))
        {
            var from = DateOnly.FromDayNumber(Math.Max(0, statement.Date.DayNumber - DifferenceFinder.RepeatDays));
            carried[(statement.AccountId, statement.Date)] = await db.Transactions
                .Where(t => t.AccountId == statement.AccountId && t.Date >= from && t.Date <= statement.Date
                    && db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished && r.StatementDate > statement.Date && t.Date <= r.StatementDate)))
                .SumAsync(t => (long?)t.AmountCents, ct) ?? 0;
        }

        var lines = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => t.AccountId == id && t.Date <= today && t.TransferId == null && t.TransferAccountId == null))
                           join t in db.Transactions on l.TransactionId equals t.Id
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           orderby l.Date, l.TransactionId, l.Part
                           select new LoanLine(l.TransactionId, l.Part > 0, l.Date, l.AmountCents, t.MatchText, c!.Name)).ToListAsync(ct);
        var (charges, corrections) = InterestTransactions.Find(lines);
        if (charges.Count == 0) return new() { Block = InterestCheckBlock.NoCharges };

        var check = InterestChecker.Check(new(Ledger(loan), [.. offsets.Select(o => Ledger(o) with { Linked = [.. DaysOf(o)], Elsewhere = [.. elsewhere[o.Id]] })], [.. terms.RateSteps.OrderBy(s => s.From).Select(s => new RateStep(s.From, s.RateBp))],
            terms.ChargeDay ?? 1, charges, corrections, entries[id].Max(e => e.On), terms.FixedUntil));
        return ToMessage(check, terms.RateSteps.Min(s => s.From), offsets, terms.Offsets.Where(o => named.Contains(o.OffsetId)));

        IEnumerable<DaySpan> DaysOf(AccountEntity account) => terms.Offsets.Where(o => o.OffsetId == account.Id && (account.Kind.HoldsCash() || o.To is not null)).Select(o => o.Days);

        Ledger Ledger(AccountEntity account)
        {
            var own = entries[account.Id].ToList();
            // Even a few days after an open account's last transaction, its next file may have something.
            return new(account.Id, account.OpeningDate, account.OpeningBalanceCents, own,
                account.ClosedOn is null ? own.Select(e => e.On).Concat(stated[account.Id].Select(s => s.On)).Append(account.OpeningDate).Max() : null,
                [.. stated[account.Id].Select(s => s with { Cents = s.Cents + carried.GetValueOrDefault((account.Id, s.On)) })]);
        }
    }

    private static CheckLoanInterestResponse ToMessage(InterestCheck check, DateOnly firstRate, IReadOnlyCollection<AccountEntity> offsets, IEnumerable<AccountOffsetEntity> periods)
    {
        var response = new CheckLoanInterestResponse
        {
            HasTotal = check.HasTotal, OverchargedCents = check.OverchargedCents, CountsOwnNight = check.CountsOwnNight, CountsLeapYears = check.CountsLeapYears, FirstRateFrom = firstRate.ToProto(),
            OffsetAccountIds = { offsets.Select(o => o.Id.ToString()) }, OffsetPeriods = { periods.Where(p => offsets.Any(o => o.Id == p.OffsetId)).ToMessages() },
        };
        response.Charges.AddRange(check.Charges.Select(ToMessage));
        response.Gaps.AddRange(check.Gaps.Select(g => new InterestGap { From = g.From.ToProto(), To = g.To.ToProto() }));
        response.Patterns.AddRange(check.Patterns.Select(p => new InterestPattern
        {
            Kind = p.Kind == PatternKind.Rate ? InterestPatternKind.Rate : InterestPatternKind.RecordsOut, From = p.From.ToProto(), To = p.To.ToProto(), ChargeCount = p.Charges, BalanceCents = p.BalanceCents, RateBp = p.RateBp, EnteredBp = p.EnteredBp, DifferenceCents = p.DifferenceCents,
        }));
        response.Corrections.AddRange(check.Corrections.Select(c => new InterestCorrection { Date = c.On.ToProto(), AmountCents = c.Cents }));
        return response;
    }

    private static InterestCharge ToMessage(CheckedCharge charge) => new()
    {
        ChargedOn = charge.On.ToProto(), From = charge.From.ToProto(), To = charge.From.AddDays(charge.Days - 1).ToProto(), Days = charge.Days,
        ChargedCents = charge.ChargedCents, TransactionCount = charge.Count, CorrectedCents = charge.CorrectedCents, CorrectedOn = charge.CorrectedOn.ToProto(),
        State = charge.State switch { ChargeState.Right => InterestChargeState.Right, ChargeState.Out => InterestChargeState.Out, ChargeState.Timing => InterestChargeState.Timing, _ => InterestChargeState.Unknown },
        UnknownReason = charge.Reason switch
        {
            null => InterestUnknownReason.Unspecified,
            UnknownReason.BeforeRecords => InterestUnknownReason.BeforeRecords,
            UnknownReason.FirstCharge => InterestUnknownReason.FirstCharge,
            UnknownReason.ChargeMissing => InterestUnknownReason.ChargeMissing,
            UnknownReason.ExtraCharge => InterestUnknownReason.ExtraCharge,
            UnknownReason.OffsetBeforeRecords => InterestUnknownReason.OffsetBeforeRecords,
            UnknownReason.OffsetRecordsStop => InterestUnknownReason.OffsetRecordsStop,
            UnknownReason.RecordsIncomplete => InterestUnknownReason.RecordsIncomplete,
            UnknownReason.StatementDiffers => InterestUnknownReason.StatementDiffers,
            UnknownReason.FixedRate => InterestUnknownReason.FixedRate,
            UnknownReason.CountingUndecided => InterestUnknownReason.CountingUndecided,
            UnknownReason.RecordsOut => InterestUnknownReason.RecordsOut,
            UnknownReason.RateDoubtful => InterestUnknownReason.RateDoubtful,
            UnknownReason.OffsetStart => InterestUnknownReason.OffsetStart,
            _ => InterestUnknownReason.NoRate,
        },
        HasExpected = charge.ExpectedCents is not null, ExpectedCents = charge.ExpectedCents ?? 0, DifferenceCents = charge.DifferenceCents ?? 0, ToleranceCents = charge.ToleranceCents,
        RateAssumed = charge.RateAssumed, ImpliedRateBp = charge.ImpliedRateBp ?? 0, Cause = charge.Cause is { } cause ? ToMessage(cause) : null,
        QuietOffsets = { charge.QuietOffsets.Select(q => new InterestQuietOffset { AccountId = q.Account.ToString(), Since = q.Since.ToProto() }) },
        Stretches = { charge.Stretches.Select(s => new InterestStretch { From = s.From.ToProto(), To = s.To.ToProto(), Days = s.Days, OwedCents = s.OwedCents, OffsetCents = s.OffsetCents, RateBp = s.RateBp, DaysInYear = s.DaysInYear, InterestUnits = s.Units }) },
    };

    private static InterestCause ToMessage(Cause cause) => new()
    {
        Kind = cause.Kind switch
        {
            CauseKind.RateDate => InterestCauseKind.RateDate,
            CauseKind.OffsetIgnored => InterestCauseKind.OffsetIgnored,
            CauseKind.LeapYear => InterestCauseKind.LeapYear,
            CauseKind.OtherDays => InterestCauseKind.OtherDays,
            CauseKind.TransactionDay => InterestCauseKind.TransactionDay,
            CauseKind.Weekend => InterestCauseKind.Weekend,
            CauseKind.OffsetStart => InterestCauseKind.OffsetStart,
            _ => InterestCauseKind.OtherRate,
        },
        ExpectedCents = cause.ExpectedCents, RateBp = cause.RateBp, From = cause.From.ToProto(), To = cause.To.ToProto(),
        AccountIds = { (cause.Accounts ?? []).Select(a => a.ToString()) }, TransactionDate = cause.Moved?.On.ToProto(), TransactionCents = cause.Moved?.Cents ?? 0, DaysMoved = cause.Days, DaysInYear = cause.DaysInYear,
    };
}
