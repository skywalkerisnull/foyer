using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>What the forecast needs to know beyond the accounts: here, each account's terms.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class ForecastGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, ForecastRunner runner, HouseholdMemory memory, SideBySide sides, HouseholdClock clock, HomeChoices home) : ForecastService.ForecastServiceBase
{
    private const string CashAccountOnly = "Choose an open transaction, savings or offset account.";

    public override async Task<GetAccountTermsResponse> GetAccountTerms(GetAccountTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw RpcErrors.NotFound("Account");
        var terms = await db.AccountTerms.AsNoTracking().Include(t => t.RateSteps).Include(t => t.Offsets).AsSplitQuery().SingleOrDefaultAsync(t => t.AccountId == id, ct);
        return new() { Terms = ToMessage(account, terms, clock.Today()) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetAccountTermsResponse> SetAccountTerms(SetAccountTermsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var saved = await SaveTermsAsync(id, request, ct);
        await transaction.CommitAsync(ct);
        return new() { Terms = ToMessage(saved.Account, saved.Terms, clock.Today()) };
    }

    /// <summary>Checks and saves an account's terms, in a transaction the caller has begun and commits.</summary>
    internal async Task<(AccountEntity Account, AccountTermsEntity? Terms)> SaveTermsAsync(Guid id, SetAccountTermsRequest request, CancellationToken ct)
    {
        var account = await LockWithNamedAsync(id, request, ct);
        var stored = await db.AccountTerms.Include(t => t.RateSteps).Include(t => t.Offsets).AsSplitQuery().SingleOrDefaultAsync(t => t.AccountId == id, ct);
        if ((stored?.Version ?? 0) != request.Version) throw RpcErrors.Stale();

        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var wanted = await ReadAsync(request, account, ct);
        // Terms left from when the account was something else are replaced without being described: their fields are not these.
        var before = stored is not null && stored.Kind == account.Kind.Terms() ? Describe(stored, names) : [];
        var fields = FieldChange.Between(before, wanted is null ? [] : Describe(wanted, names));
        if (wanted is null)
        {
            if (stored is not null) db.AccountTerms.Remove(stored);
        }
        else if (stored is null)
        {
            db.AccountTerms.Add(stored = wanted);
        }
        else if (fields.Count > 0)
        {
            Replace(stored, wanted);
        }

        if (wanted is not null)
        {
            // Locked and read with the loan.
            var becoming = wanted.Offsets.BecomingOffset(db.Accounts.Local, clock.Today()).ToList();
            var ids = becoming.Select(a => a.Id).ToList();
            var answered = await db.BudgetAccounts.Where(a => ids.Contains(a.AccountId)).Select(a => a.AccountId).ToListAsync(ct);
            foreach (var offset in becoming)
            {
                List<FieldChange> changed = [new("kind", offset.Kind.ToString(), nameof(AccountKind.Offset))];
                // An offset account isn't in a budget unless someone says so, and linking it to a loan doesn't change what it is spent on.
                if (OffsetPeriodsOf.StaysInBudget(offset, answered.Contains(offset.Id)))
                {
                    db.BudgetAccounts.Add(new() { AccountId = offset.Id, InBudget = true });
                    changed.Add(new("in_budget", null, "Yes"));
                }

                changes.Record(RecordTypes.Account, offset.Id, "changed", changed);
                offset.Kind = AccountKind.Offset;
            }

            fields = [.. fields, .. await TakeOffsetsAsync(wanted.Offsets, account, names, ct)];
        }

        if (fields.Count > 0) changes.Record(RecordTypes.Account, id, wanted is null ? "terms_removed" : "terms_changed", fields);
        await db.SaveChangesAsync(ct);
        return (account, wanted is null ? null : stored);
    }

    /// <summary>
    /// Locks an account whose terms are changing with every account the change touches: those the terms name, and the closed loans
    /// its offset accounts would come from. They are locked together, in the one order, so two saves never wait for each other.
    /// </summary>
    private async Task<AccountEntity> LockWithNamedAsync(Guid id, SetAccountTermsRequest request, CancellationToken ct)
    {
        List<Guid> ids = [id];
        if (request.TermsCase == SetAccountTermsRequest.TermsOneofCase.Loan)
        {
            var offsets = OffsetsReader.Named(request.Loan).ToArray();
            ids.AddRange(offsets);
            ids.AddRange(await ClosedHolders(offsets, id).Select(o => o.LoanId).ToListAsync(ct));
        }

        if (Guid.TryParse(request.Loan?.PaidFromAccountId ?? request.Card?.PaidFromAccountId ?? request.Growth?.IncomePaidToAccountId, out var pays)) ids.Add(pays);
        return ((await db.LockAccountsAsync(ids, ct)).GetValueOrDefault(id) ?? throw RpcErrors.NotFound("Account")).RequireOpen();
    }

    /// <summary>The offset accounts among these that closed loans still have.</summary>
    private IQueryable<AccountOffsetEntity> ClosedHolders(Guid[] offsets, Guid but) => db.AccountOffsets.Where(o =>
        offsets.Contains(o.OffsetId) && o.LoanId != but && db.Accounts.Any(a => a.Id == o.LoanId && a.ClosedOn != null && (o.To == null || o.To >= a.ClosedOn)));

    /// <summary>
    /// Takes the offset accounts a loan asks for from the closed loans that still have them, and records it for each of those. They keep
    /// the time before. Gives what the loan's own change is to say.
    /// </summary>
    private async Task<IReadOnlyList<FieldChange>> TakeOffsetsAsync(IEnumerable<AccountOffsetEntity> wanted, AccountEntity loan, Dictionary<Guid, string> names, CancellationToken ct)
    {
        var starts = wanted.GroupBy(o => o.OffsetId).ToDictionary(g => g.Key, g => g.ToList());
        var taken = (await ClosedHolders([.. starts.Keys], loan.Id).ToListAsync(ct)).FindAll(o => starts[o.OffsetId].Exists(w => w.Days.Overlaps(o.Days)));
        if (taken.Count == 0) return [];
        // One closed since the lock was taken isn't locked, so it could be reopened meanwhile.
        if (taken.Any(o => db.Accounts.Local.All(a => a.Id != o.LoanId))) throw RpcErrors.Stale();

        var from = taken.GroupBy(o => o.LoanId).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(o => names[o.OffsetId]).Order(StringComparer.Ordinal)));
        foreach (var one in taken) one.EndBefore(starts[one.OffsetId].Where(w => w.Days.Overlaps(one.Days)).Min(w => w.From)!.Value, db);
        foreach (var old in await db.AccountTerms.Where(t => from.Keys.Contains(t.AccountId)).ToListAsync(ct)) db.Entry(old).Property(t => t.Kind).IsModified = true;
        foreach (var (old, offsets) in from) changes.Record(RecordTypes.Account, old, "offset_moved", [new("offset_accounts", offsets, null), new("moved_to", null, loan.Name)]);
        return [new("moved_from", null, string.Join(", ", from.Keys.Select(old => names[old]).Order(StringComparer.Ordinal)))];
    }

    private void Replace(AccountTermsEntity stored, AccountTermsEntity wanted)
    {
        wanted.Version = stored.Version;
        db.Entry(stored).CurrentValues.SetValues(wanted);
        // Rates and offsets are rows of their own: this moves the version when only they changed.
        db.Entry(stored).Property(t => t.Kind).IsModified = true;

        stored.RateSteps.RemoveAll(s => wanted.RateSteps.All(w => w.From != s.From));
        foreach (var step in wanted.RateSteps)
        {
            if (stored.RateSteps.Find(s => s.From == step.From) is { } same) same.RateBp = step.RateBp;
            else stored.RateSteps.Add(step);
        }

        static bool IsSame(AccountOffsetEntity a, AccountOffsetEntity b) => (a.OffsetId, a.From, a.To) == (b.OffsetId, b.From, b.To);
        var added = wanted.Offsets.Where(w => !stored.Offsets.Exists(o => IsSame(o, w))).ToList();
        stored.Offsets.RemoveAll(o => !wanted.Offsets.Exists(w => IsSame(o, w)));
        // Their ids are set, so EF would take them for rows that are there.
        db.AccountOffsets.AddRange(added);
    }

    /// <summary>The terms a request asks for, once every field is known to be right; null when it asks for none.</summary>
    private async Task<AccountTermsEntity?> ReadAsync(SetAccountTermsRequest request, AccountEntity account, CancellationToken ct)
    {
        var (field, given) = request.TermsCase switch
        {
            SetAccountTermsRequest.TermsOneofCase.Loan => ("loan", TermsKind.Loan),
            SetAccountTermsRequest.TermsOneofCase.Savings => ("savings", TermsKind.Savings),
            SetAccountTermsRequest.TermsOneofCase.Card => ("card", TermsKind.Card),
            SetAccountTermsRequest.TermsOneofCase.Growth => ("growth", TermsKind.Growth),
            _ => ("", default(TermsKind?)),
        };
        if (given is null) return null;
        if (given != account.Kind.Terms()) throw RpcErrors.Invalid(field, "This kind of account doesn't have these terms.");

        var read = new Fields();
        // The accounts it may name: any open one but itself.
        var others = await db.Accounts.Where(a => a.ClosedOn == null && a.Id != account.Id).ToDictionaryAsync(a => a.Id, a => a.Kind, ct);
        var terms = given switch
        {
            TermsKind.Loan => await ReadAsync(read, request.Loan, account.Id, others, ct),
            TermsKind.Savings => Read(read, request.Savings, account.Id),
            TermsKind.Card => Read(read, request.Card, others),
            _ => Read(read, request.Growth, account.Kind, others),
        };
        read.ThrowIfInvalid();
        terms.AccountId = account.Id;
        terms.Kind = given.Value;
        return terms;
    }

    private async Task<AccountTermsEntity> ReadAsync(Fields read, LoanTerms loan, Guid accountId, Dictionary<Guid, AccountKind> others, CancellationToken ct)
    {
        var interestOnly = loan.RepaymentType == RepaymentType.InterestOnly;
        if (loan.RepaymentType == RepaymentType.Unspecified || !Enum.IsDefined(loan.RepaymentType)) read.Wrong("repayment_type", "Choose what each repayment covers.");
        if (loan.RepaymentFrequency is Frequency.Unspecified or Frequency.Once || !Enum.IsDefined(loan.RepaymentFrequency)) read.Wrong("repayment_frequency", "Choose how often it is repaid.");
        var first = read.Day("first_repayment", loan.FirstRepayment, "Enter the date of a repayment.");
        var termEnds = read.Day("term_ends", loan.TermEnds, "Enter the date the loan must be cleared by.");
        if (termEnds <= first) read.Wrong("term_ends", "The term must end after the first repayment.");
        var interestOnlyUntil = interestOnly ? read.Day("interest_only_until", loan.InterestOnlyUntil) : null;
        if (interestOnlyUntil > termEnds) read.Wrong("interest_only_until", "This is after the term ends.");
        if (loan.ChargeDay is < 0 or > 31) read.Wrong("charge_day", "Enter a day from 1 to 31.");

        return new()
        {
            RateSteps = Read(read, loan.Rates, accountId),
            RepaymentType = loan.RepaymentType,
            InterestOnlyUntil = interestOnlyUntil,
            TermEnds = termEnds,
            RepaymentFrequency = loan.RepaymentFrequency,
            FirstRepayment = first,
            SetRepaymentCents = NotNegative(read, "set_repayment_cents", loan.SetRepaymentCents),
            PaidFromAccountId = CashAccount(read, "paid_from_account_id", loan.PaidFromAccountId, others),
            ChargeDay = loan.ChargeDay == 0 ? 1 : loan.ChargeDay,
            FixedUntil = read.Day("fixed_until", loan.FixedUntil),
            Offsets = await new OffsetsReader(db, clock.Today()).ReadAsync(read, loan, accountId, others, ct),
        };
    }

    private static AccountTermsEntity Read(Fields read, SavingsTerms savings, Guid accountId)
    {
        Rate(read, "bonus_bp", savings.BonusBp);
        var rule = savings.BonusRule == BonusRule.Unspecified && savings.BonusBp == 0 ? BonusRule.Never : savings.BonusRule;
        if (rule == BonusRule.Unspecified || !Enum.IsDefined(rule)) read.Wrong("bonus_rule", "Choose when the bonus is paid.");
        return new() { RateSteps = Read(read, savings.Rates, accountId), BonusBp = savings.BonusBp, BonusRule = rule };
    }

    private static AccountTermsEntity Read(Fields read, CardTerms card, Dictionary<Guid, AccountKind> others)
    {
        Rate(read, "rate_bp", card.RateBp);
        if (card.StatementDay is < 1 or > 31) read.Wrong("statement_day", "Enter a day from 1 to 31.");
        if (card.DueDay is < 1 or > 31) read.Wrong("due_day", "Enter a day from 1 to 31.");
        var payment = card.PaidInFull ? 0 : read.Cents("set_payment_cents", card.SetPaymentCents);
        if (!card.PaidInFull && payment <= 0) read.Wrong("set_payment_cents", "Enter what is paid each month.");
        return new()
        {
            CardRateBp = card.RateBp,
            StatementDay = card.StatementDay,
            DueDay = card.DueDay,
            PaidInFull = card.PaidInFull,
            SetPaymentCents = payment,
            PaidFromAccountId = CashAccount(read, "paid_from_account_id", card.PaidFromAccountId, others),
        };
    }

    private static AccountTermsEntity Read(Fields read, GrowthTerms growth, AccountKind kind, Dictionary<Guid, AccountKind> others)
    {
        GrowthRate(read, "yearly_rate_bp", growth.YearlyRateBp);
        Rate(read, "income_yield_bp", growth.IncomeYieldBp);
        if (kind != AccountKind.Shares && growth.IncomeYieldBp != 0) read.Wrong("income_yield_bp", "Only shares have an income yield.");
        if (kind != AccountKind.Shares && growth.IncomePaidToAccountId.Length > 0) read.Wrong("income_paid_to_account_id", "Only shares have an income yield.");
        return new()
        {
            YearlyRateBp = growth.YearlyRateBp,
            IncomeYieldBp = growth.IncomeYieldBp,
            IncomePaidToAccountId = growth.IncomePaidToAccountId.Length == 0 ? null : CashAccount(read, "income_paid_to_account_id", growth.IncomePaidToAccountId, others),
        };
    }

    private static List<AccountRateStepEntity> Read(Fields read, IReadOnlyCollection<RateStep> rates, Guid accountId)
    {
        if (rates.Count == 0) read.Wrong("rates", "Enter the rate.");
        if (rates.Count > AccountRateStepEntity.MaxSteps)
        {
            read.Wrong("rates", $"There can be at most {AccountRateStepEntity.MaxSteps} rates.");
            return [];
        }

        var days = new List<DateOnly?>();
        foreach (var (i, step) in rates.Index())
        {
            Rate(read, $"rates[{i}].rate_bp", step.RateBp);
            var day = read.Day($"rates[{i}].from", step.From, "Enter the date the rate starts.");
            if (day is not null && days.Contains(day)) read.Wrong($"rates[{i}].from", "Enter one rate for each date.");
            days.Add(day);
        }

        return [.. rates.Zip(days, (s, day) => new AccountRateStepEntity { AccountId = accountId, From = day.GetValueOrDefault(), RateBp = s.RateBp }).OrderBy(s => s.From)];
    }

    private static void Rate(Fields read, string field, int bp)
    {
        if (bp is < 0 or > AccountRateStepEntity.MaxBp) read.Wrong(field, "Enter a rate from 0% to 50%.");
    }

    private static void GrowthRate(Fields read, string field, int bp)
    {
        if (bp is < -AccountRateStepEntity.MaxBp or > AccountRateStepEntity.MaxBp) read.Wrong(field, "Enter a rate from -50% to 50%.");
    }

    private static long NotNegative(Fields read, string field, long cents)
    {
        if (cents < 0) read.Wrong(field, "This can't be less than zero.");
        return read.Cents(field, cents);
    }

    private static Guid? CashAccount(Fields read, string field, string value, Dictionary<Guid, AccountKind> others)
    {
        if (Guid.TryParse(value, out var id) && others.TryGetValue(id, out var kind) && kind.HoldsCash()) return id;
        read.Wrong(field, CashAccountOnly);
        return null;
    }

    /// <summary>What the change record keeps about an account's terms.</summary>
    private static RecordedField[] Describe(AccountTermsEntity terms, Dictionary<Guid, string> names)
    {
        string? Name(Guid? id) => id is { } known ? names.GetValueOrDefault(known) : null;
        // The first rate also covers the days before it, so its date is kept like the rest.
        var rates = new RecordedField("rates", string.Join(", ", terms.RateSteps.OrderBy(s => s.From).Select(s =>
            $"{RecordedField.Percent("", s.RateBp).Value} from {s.From.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}")));
        return terms.Kind switch
        {
            TermsKind.Loan =>
            [
                rates,
                new("repayment_type", terms.RepaymentType == RepaymentType.InterestOnly ? "Interest only" : "Principal and interest"),
                RecordedField.Date("interest_only_until", terms.InterestOnlyUntil),
                RecordedField.Date("term_ends", terms.TermEnds),
                new("repayment_frequency", Words(terms.RepaymentFrequency)),
                RecordedField.Date("first_repayment", terms.FirstRepayment),
                RecordedField.Cents("set_repayment_cents", terms.SetRepaymentCents),
                new("paid_from", Name(terms.PaidFromAccountId)),
                new("offset_accounts", terms.Offsets.InWords(names)),
                new("charge_day", $"{terms.ChargeDay}"),
                RecordedField.Date("fixed_until", terms.FixedUntil),
            ],
            TermsKind.Savings =>
            [
                rates,
                RecordedField.Percent("bonus_rate", terms.BonusBp),
                new("bonus_paid", terms.BonusRule switch { BonusRule.Always => "Always", BonusRule.WhenBalanceGrew => "When the balance grew", _ => "Never" }),
            ],
            TermsKind.Card =>
            [
                RecordedField.Percent("rate", terms.CardRateBp),
                new("statement_day", $"{terms.StatementDay}"),
                new("due_day", $"{terms.DueDay}"),
                new("paid_in_full", terms.PaidInFull == true ? "Yes" : "No"),
                RecordedField.Cents("set_payment_cents", terms.PaidInFull == true ? null : terms.SetPaymentCents),
                new("paid_from", Name(terms.PaidFromAccountId)),
            ],
            _ =>
            [
                RecordedField.Percent("yearly_growth", terms.YearlyRateBp),
                RecordedField.Percent("income_yield", terms.IncomeYieldBp),
                new("income_paid_to", Name(terms.IncomePaidToAccountId)),
            ],
        };
    }

    private static string? Words(Frequency? frequency) => frequency switch
    {
        Frequency.FourWeekly => "Every four weeks",
        Frequency.HalfYearly => "Half-yearly",
        _ => frequency?.ToString(),
    };

    /// <summary>The account's terms. Those of what it used to be are left out, though the version still counts.</summary>
    private static AccountTerms ToMessage(AccountEntity account, AccountTermsEntity? terms, DateOnly today)
    {
        var message = new AccountTerms { AccountId = account.Id.ToString(), Version = terms?.Version ?? 0 };
        if (terms is null || terms.Kind != account.Kind.Terms()) return message;

        var rates = terms.RateSteps.OrderBy(s => s.From).Select(s => new RateStep { From = s.From.ToProto(), RateBp = s.RateBp });
        switch (terms.Kind)
        {
            case TermsKind.Loan:
                message.Loan = new()
                {
                    Rates = { rates },
                    RepaymentType = terms.RepaymentType!.Value,
                    InterestOnlyUntil = terms.InterestOnlyUntil.ToProto(),
                    TermEnds = terms.TermEnds.ToProto(),
                    RepaymentFrequency = terms.RepaymentFrequency!.Value,
                    FirstRepayment = terms.FirstRepayment.ToProto(),
                    SetRepaymentCents = terms.SetRepaymentCents!.Value,
                    PaidFromAccountId = $"{terms.PaidFromAccountId}",
                    OffsetAccountIds = { terms.Offsets.Where(o => o.Days.Has(today)).Select(o => o.OffsetId).Order().Select(id => id.ToString()) },
                    OffsetPeriods = new() { Periods = { terms.Offsets.ToMessages() } },
                    ChargeDay = terms.ChargeDay!.Value,
                    FixedUntil = terms.FixedUntil.ToProto(),
                };
                break;
            case TermsKind.Savings:
                message.Savings = new() { Rates = { rates }, BonusBp = terms.BonusBp!.Value, BonusRule = terms.BonusRule!.Value };
                break;
            case TermsKind.Card:
                message.Card = new()
                {
                    RateBp = terms.CardRateBp!.Value,
                    StatementDay = terms.StatementDay!.Value,
                    DueDay = terms.DueDay!.Value,
                    PaidInFull = terms.PaidInFull!.Value,
                    SetPaymentCents = terms.SetPaymentCents!.Value,
                    PaidFromAccountId = $"{terms.PaidFromAccountId}",
                };
                break;
            default:
                message.Growth = new()
                {
                    YearlyRateBp = terms.YearlyRateBp!.Value,
                    IncomeYieldBp = terms.IncomeYieldBp!.Value,
                    IncomePaidToAccountId = $"{terms.IncomePaidToAccountId}",
                };
                break;
        }

        return message;
    }
}
