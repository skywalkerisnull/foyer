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

        var (block, found, offsets, periods) = await new InterestRun(db, clock.Today()).CheckAsync(loan, new([.. terms.RateSteps.Select(s => new EnteredRate(s.From, s.RateBp))], terms.Offsets, terms.ChargeDay ?? 1, terms.FixedUntil), ct);
        return found is null ? new() { Block = block } : ToMessage(found, terms.RateSteps.Min(s => s.From), offsets, periods);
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
