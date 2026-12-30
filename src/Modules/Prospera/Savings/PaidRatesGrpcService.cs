using System.Data;
using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Loans;
using Prospera.Server.Transactions;
using PaidMove = Prospera.Contracts.V1.PaidMove;
using PaidRate = Prospera.Contracts.V1.PaidRate;
using Shown = Prospera.Forecasting.Checks.PaidRate;

namespace Prospera.Server.Savings;

/// <summary>
/// Offers an account the rate its own interest shows. Nothing of it is stored but in the change record, which is read back for what undoing
/// puts back and for what somebody has already answered, as <see cref="LoanNotesGrpcService"/> does.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class PaidRatesGrpcService(ProsperaDbContext db, CurrentPerson current, HouseholdClock clock, ChangeRecorder changes, ForecastGrpcService forecast, ISettings home)
    : PaidRatesService.PaidRatesServiceBase
{
    internal const string Used = "paid_rate_used", Undone = "paid_rate_undone", Dismissed = "paid_rate_dismissed";
    /// <summary>The field with the rate that was shown when somebody answered.</summary>
    internal const string Field = "paid_rate";

    /// <summary>The account's own field, and what it holds when somebody said that it is paid none.</summary>
    internal const string NoInterest = "no_interest", Yes = "Yes";
    /// <summary>The field with the day from which it is to be paid none, once somebody has said that what still comes is right.</summary>
    internal const string StillPaid = "still_paid";
    /// <summary>Interest and a bonus this many days apart are one payment.</summary>
    private const int OnePayment = 4;
    /// <summary>One older than this doesn't go on.</summary>
    private const int PaidLately = 100;

    /// <summary>Interest that goes on coming to an account that is to be paid none.</summary>
    /// <param name="Since">The first day it is to be paid none.</param>
    private sealed record Still(DateOnly On, DateOnly Since);

    /// <param name="Paid">Null when the records show no rate, or one that nothing of the bank's bears out.</param>
    /// <param name="Undo">The rates to put back, none for no terms. Null when there is nothing to undo.</param>
    private sealed record Look(AccountEntity Account, AccountTermsEntity? Terms, EnteredTerms Entered, Shown? Paid, PaidRateComparison Beside, IReadOnlyList<EnteredRate>? Undo, Still? Still, int LimitBp)
    {
        public string Offer => Still is { } still ? string.Create(CultureInfo.InvariantCulture, $"none-{still.Since:yyyyMMdd}") : Paid is null ? "" : string.Create(CultureInfo.InvariantCulture, $"{Paid.RateBp}-{Paid.From:yyyyMMdd}");

        public bool IsAsked => Beside.State is PaidRateState.Offered or PaidRateState.Differs;
    }

    public override async Task<GetPaidRateResponse> GetPaidRate(GetPaidRateRequest request, ServerCallContext context) =>
        new() { Rate = await ReadAsync(RpcErrors.ParseId("account_id", request.AccountId), context.CancellationToken) };

    public override async Task<ListPaidRatesResponse> ListPaidRates(ListPaidRatesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.ClosedOn == null && (a.Kind == AccountKind.Savings || a.Kind == AccountKind.Offset) && a.Source == BalanceSource.Transactions && db.AccountTerms.Any(t => t.AccountId == a.Id && t.Kind == TermsKind.Savings))
            .OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);
        return new() { Rates = { (await LookAsync(accounts, ct)).Where(l => l.Beside.State == PaidRateState.Differs).Select(l => ToMessage(l, withMonths: false)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UsePaidRateResponse> UsePaidRate(UsePaidRateRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var look = await LockedAsync(id, ct);
            if ((look.Terms?.Version ?? 0) != request.Version || look.Offer.Length == 0 || look.Offer != request.Offer) throw RpcErrors.Stale();
            if (look.Beside.UseBp is not { } rate) throw RpcErrors.Precondition("This rate can't be used as it is. Change the account's interest rate instead.");
            await SaveAsync(look, PaidRateComparison.Taking(look.Entered.Rates, look.Paid!.From, rate), Used, ct);
            await transaction.CommitAsync(ct);
        }

        return new() { Rate = await ReadAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UndoPaidRateResponse> UndoPaidRate(UndoPaidRateRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var look = await LockedAsync(id, ct);
            if ((look.Terms?.Version ?? 0) != request.Version) throw RpcErrors.Stale();
            if (look.Undo is not { } before) throw RpcErrors.Precondition("The account's rate has changed since, so there is nothing to undo.");
            await SaveAsync(look, before, Undone, ct);
            await transaction.CommitAsync(ct);
        }

        return new() { Rate = await ReadAsync(id, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DismissPaidRateResponse> DismissPaidRate(DismissPaidRateRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Of two at once, the second finds it done.
            var look = await LockedAsync(id, ct);
            if (look.Offer.Length == 0 || look.Offer != request.Offer) throw RpcErrors.Stale();
            if (look.Still is { } still)
            {
                changes.Record(RecordTypes.Account, id, Dismissed, [new(StillPaid, null, RecordedField.Date(StillPaid, still.Since).Value)]);
                await db.SaveChangesAsync(ct);
            }
            else if (look.IsAsked)
            {
                changes.Record(RecordTypes.Account, id, Dismissed, [Answered(look.Paid!)]);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        return new() { Rate = await ReadAsync(id, ct) };
    }

    private async Task<Look> LockedAsync(Guid id, CancellationToken ct)
    {
        (await db.LockAccountAsync(id, ct)).RequireOpen();
        return await LookAsync(id, ct);
    }

    /// <summary>Saves other rates as the terms' own form would, with the bonus as it is. None takes the terms away.</summary>
    private async Task SaveAsync(Look look, IReadOnlyList<EnteredRate> rates, string action, CancellationToken ct)
    {
        var request = new SetAccountTermsRequest { AccountId = look.Account.Id.ToString(), Version = look.Terms?.Version ?? 0 };
        if (rates.Count > 0) request.Savings = new() { Rates = { ToMessages(rates) }, BonusBp = look.Entered.BonusBp, BonusRule = look.Entered.Bonus };
        await forecast.SaveTermsAsync(look.Account.Id, request, ct, (action, look.Paid is { } paid ? [Answered(paid)] : []));
    }

    private static FieldChange Answered(Shown paid) => new(Field, null, RecordedRates.Write([new(paid.From, paid.RateBp)]));

    private async Task<PaidRate> ReadAsync(Guid id, CancellationToken ct)
    {
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        return ToMessage(await LookAsync(id, ct), withMonths: true);
    }

    private async Task<Look> LookAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (account?.Kind.HoldsCash() != true) throw RpcErrors.NotFound("Account");
        return (await LookAsync([account], ct))[0];
    }

    private async Task<IReadOnlyList<Look>> LookAsync(IReadOnlyList<AccountEntity> accounts, CancellationToken ct)
    {
        if (accounts.Count == 0) return [];
        var (today, limit) = (clock.Today(), home.Get(ProsperaSettings.PaidRateFits));
        var ids = accounts.Select(a => a.Id).ToArray();
        var ledgers = await AccountLedgers.ReadAsync(db, ids, today, ct);
        var lines = (await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date <= today && t.TransferId == null && t.TransferAccountId == null))
                            join t in db.Transactions on l.TransactionId equals t.Id
                            join c in db.Categories on l.CategoryId equals c.Id into sorted
                            from c in sorted.DefaultIfEmpty()
                            orderby l.Date, l.TransactionId, l.Part
                            select new { t.AccountId, Line = new LoanLine(l.TransactionId, l.Part > 0, l.Date, l.AmountCents, t.MatchText, c!.Name) }).ToListAsync(ct)).ToLookup(l => l.AccountId, l => l.Line);
        var linked = await db.LinkedAsync(ids, ct);
        var banks = await BankBalances.ReadAsync(db, accounts, ledgers, ct);
        var terms = await db.AccountTerms.AsNoTracking().Include(t => t.RateSteps).Where(t => ids.Contains(t.AccountId)).ToDictionaryAsync(t => t.AccountId, ct);
        var told = (await db.Changes.AsNoTracking().Include(c => c.Fields).Where(c => c.RecordType == RecordTypes.Account && ids.Contains(c.RecordId) && c.Fields.Any(f => f.Field == RecordedRates.Field || f.Field == Field || f.Field == NoInterest || f.Field == StillPaid))
            .OrderBy(c => c.Id).ToListAsync(ct)).ToLookup(c => c.RecordId);

        return [.. accounts.Select(account =>
        {
            // Terms from when it was another kind of account count for their version only.
            var stored = terms.GetValueOrDefault(account.Id);
            var takesRate = account.Kind.Terms() == TermsKind.Savings;
            var entered = stored is { Kind: TermsKind.Savings } && takesRate
                ? new EnteredTerms([.. stored.RateSteps.OrderBy(s => s.From).Select(s => new EnteredRate(s.From, s.RateBp))], stored.BonusBp ?? 0, stored.BonusRule ?? BonusRule.Never) : EnteredTerms.None;
            if (account.ClosedOn is null && (account.NoInterest || linked[account.Id].On(today) is not null))
                return new Look(account, stored, entered, null, new(PaidRateState.NoInterest, null, null), null, StillOf(account), limit);
            var shown = account is { ClosedOn: null, Source: BalanceSource.Transactions } ? PaidOf(account) : null;
            var paid = shown is { IsProven: true } ? shown : null;
            var beside = paid is null ? new(shown is null ? PaidRateState.Unspecified : PaidRateState.Unproven, null, null) : PaidRateComparison.Of(paid, entered, takesRate, LastAnswer(told[account.Id]), limit);
            return new Look(account, stored, entered, paid, beside, account.ClosedOn is null && takesRate ? UndoOf(entered, told[account.Id]) : null, null, limit);
        })];

        Shown? PaidOf(AccountEntity account)
        {
            var (paid, doubtful) = InterestReceived.Find(lines[account.Id]);
            return paid.Count == 0 ? null : InterestChecker.Paid(new(ledgers.Of(account), paid, doubtful, today, [.. banks[account.Id]], [.. linked[account.Id].Select(l => l.Days)]));
        }

        // The first payment after it stops is for the nights before, so only one that has another before it, since then too, is a sign that it goes on.
        Still? StillOf(AccountEntity account)
        {
            if (account.Source != BalanceSource.Transactions) return null;
            var since = linked[account.Id].On(today) is { } link ? link.Days.From ?? account.OpeningDate
                : told[account.Id].LastOrDefault(c => c.Fields.Exists(f => f is { Field: NoInterest, New: Yes })) is { } said ? DateOnly.FromDateTime(clock.Local(said.At)) : today;
            var days = InterestReceived.Find(lines[account.Id]).Paid.Select(p => p.On).Where(d => d >= since).Order().ToList();
            if (days.Count == 0 || days[^1] < today.AddDays(-PaidLately) || days[^1].DayNumber - days[0].DayNumber <= OnePayment) return null;
            var isRight = told[account.Id].SelectMany(c => c.Fields).Any(f => f.Field == StillPaid && f.New == RecordedField.Date(StillPaid, since).Value);
            return isRight ? null : new(days[^1], since);
        }
    }

    private static EnteredRate? LastAnswer(IEnumerable<ChangeEntity> told) =>
        told.SelectMany(c => c.Fields).LastOrDefault(f => f.Field == Field) is { } last && RecordedRates.Read(last.New) is [var rate] ? rate : null;

    /// <summary>The rates there were before the last change to them, if that accepted what was paid and they are still just as it left them.</summary>
    private static IReadOnlyList<EnteredRate>? UndoOf(EnteredTerms entered, IEnumerable<ChangeEntity> told)
    {
        if (told.LastOrDefault(c => c.Fields.Exists(f => f.Field == RecordedRates.Field)) is not { Action: Used } last) return null;
        var rates = last.Fields.Find(f => f.Field == RecordedRates.Field)!;
        if (RecordedRates.Read(rates.New) is not { } after || !after.SequenceEqual(entered.Rates)) return null;
        // There were no terms, and a bonus entered since would go with them.
        if (string.IsNullOrEmpty(rates.Old)) return entered.BonusBp == 0 ? [] : null;
        return RecordedRates.Read(rates.Old);
    }

    private static PaidRate ToMessage(Look look, bool withMonths)
    {
        var message = new PaidRate { AccountId = look.Account.Id.ToString(), State = look.Beside.State, Version = look.Terms?.Version ?? 0, Offer = look.Offer, BonusBp = look.Entered.Added };
        if (look.Undo is { } undo) message.Undo = new() { Rates = { ToMessages(undo) } };
        if (look.Still is { } still) message.StillPaidOn = still.On.ToProto();
        if (look.Paid is not { } paid) return message;
        message.SaidSince = PaidRateComparison.SaidSince(paid, look.LimitBp).ToProto();
        (message.RateBp, message.From, message.Through, message.Agreeing, message.Less) = (paid.RateBp, paid.From.ToProto(), paid.Through.ToProto(), paid.Agreeing, paid.Less);
        message.Earlier.Add(paid.Earlier.Select(e => new RateStep { From = e.From.ToProto(), RateBp = e.RateBp }));
        message.Moving.Add(paid.Moving.Select(m => new PaidMove { From = m.From.ToProto(), RateBp = m.RateBp, IsBetween = m.IsBetween }));
        if (look.Beside.EnteredBp is { } entered) message.EnteredBp = entered;
        if (look.Beside.UseBp is { } use) message.UseBp = use;
        if (withMonths) message.Months.Add(paid.Periods.Select(ToMessage));
        return message;
    }

    private static PaidMonth ToMessage(PaidPeriod period)
    {
        var month = new PaidMonth
        {
            PaidOn = period.On.ToProto(), From = period.From.ToProto(), To = period.To.ToProto(), PaidCents = period.Cents,
            State = period.State switch { PaidState.Agrees => PaidMonthState.Agrees, PaidState.Less => PaidMonthState.Less, PaidState.Other => PaidMonthState.Other, _ => PaidMonthState.Unknown },
        };
        if (period.LowestBp is { } lowest) month.LowestBp = lowest;
        if (period.HighestBp is { } highest) month.HighestBp = highest;
        return month;
    }

    private static IEnumerable<RateStep> ToMessages(IEnumerable<EnteredRate> rates) => rates.Select(r => new RateStep { From = r.From.ToProto(), RateBp = r.RateBp });
}
