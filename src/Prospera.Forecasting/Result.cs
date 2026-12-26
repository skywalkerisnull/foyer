namespace Prospera.Forecasting;

public enum EventKind
{
    PayIn, IncomeIn, InterestEarned, DividendIn, TaxRefund, SuperContribution, ContributionsTax, TransferOut, TransferIn,
    InterestCharged, Repayment, BillOut, Spending, CardPayment, TaxBill, Growth,
}

public enum SourceKind { Pay, Flow, Spending, Account, TaxYear }

/// <summary>One change to one balance, with what caused it. The amount is signed. For a tax year the source is the person.</summary>
/// <param name="OtherAccountId">The other account of a transfer that spending makes, because one source can pay several accounts.</param>
public sealed record Event(int Sequence, DateOnly Date, EventKind Kind, Guid AccountId, long AmountCents, long BalanceAfterCents,
    SourceKind Source, Guid SourceId, Guid? ChangeId, string Label, Guid? OtherAccountId = null);

/// <summary>Something the household should know. For a shortfall the cents are the lowest balance, which is negative.</summary>
/// <param name="OfCents">The amount that bills pass.</param>
public sealed record Warning(WarningKind Kind, DateOnly Date, Guid? AccountId, long Cents, string Label, long OfCents = 0);

public enum WarningKind { Shortfall, LoanNotCleared, InterestOnlyEnded, ConcessionalCapPassed, AssumedTaxYear, ChangeLeftOut, LastTaxYearLeftOut, TaxNotSettled, EnvelopeFreed, BillsPassAmount, LoanPaidOff }

/// <summary>What the plan's spending on one thing comes to a week when it first runs.</summary>
/// <param name="WeeklyCents">What its bills and repayments leave, which is what a percentage changes.</param>
/// <param name="IntoAccountsCents">The part of that which goes into accounts, which a change to all spending leaves.</param>
/// <param name="WholeCents">All of it, with the bills and repayments it pays.</param>
public sealed record WeeklySpending(Guid Id, string Name, long WeeklyCents, long IntoAccountsCents, long WholeCents);

/// <summary>One person's tax for a financial year that ends in the run.</summary>
/// <param name="EndsIn">The year it ends in: 2027 is 1 July 2026 to 30 June 2027.</param>
/// <param name="SettledCents">Tax for the year less what was withheld: negative for a refund. It may fall after the run ends.</param>
/// <param name="PartEstimated">Whether the days before the start were worked out from the plan's schedules.</param>
/// <param name="AssumedSinceJuly">The pays, rents and costs taken to have run since 1 July, though nothing shows it.</param>
/// <param name="Assumed">Whether its rates stand in for some that are not published.</param>
public sealed record TaxYearResult(Guid PersonId, int EndsIn, IReadOnlyList<TaxLine> Lines, TaxAssessment Assessment,
    long WithheldCents, long SettledCents, DateOnly SettledOn, bool PartEstimated, bool Assumed,
    IReadOnlyList<string>? AssumedSinceJuly = null);

/// <summary>What a plan leads to: every event in order, and what is worked out from them.</summary>
public sealed record ForecastResult(Plan Plan, IReadOnlyList<Event> Events, IReadOnlyList<TaxYearResult> TaxYears, IReadOnlyList<Warning> Warnings)
{
    private BalanceIndex? _index;

    /// <summary>Its week-to-week spending, in the plan's order.</summary>
    public IReadOnlyList<WeeklySpending> Spending { get; init; } = [];

    /// <summary>The balance at the close of a day: the opening balance plus the events to then.</summary>
    public long BalanceOn(Guid accountId, DateOnly date) => Index.BalanceOn(accountId, date);

    /// <summary>The events on one account, in order.</summary>
    internal IReadOnlyList<Event> On(Guid accountId) => Index.On(accountId);

    private BalanceIndex Index
    {
        get
        {
            // A copy made with other events or accounts brings this index along, so check whose it is.
            if (_index is not { } index || index.Events != Events || index.Accounts != Plan.Accounts)
                _index = index = new(Plan.Accounts, Events);
            return index;
        }
    }

    public bool Equals(ForecastResult? other) =>
        other is not null && Plan == other.Plan && Events == other.Events && TaxYears == other.TaxYears && Warnings == other.Warnings;

    public override int GetHashCode() => HashCode.Combine(Plan, Events, TaxYears, Warnings);

    private sealed class BalanceIndex(IReadOnlyList<PlanAccount> accounts, IReadOnlyList<Event> events)
    {
        private readonly Dictionary<Guid, List<Event>> _byAccount = events.GroupBy(e => e.AccountId).ToDictionary(g => g.Key, g => g.ToList());

        public IReadOnlyList<PlanAccount> Accounts => accounts;

        public IReadOnlyList<Event> Events => events;

        public IReadOnlyList<Event> On(Guid accountId) => _byAccount.GetValueOrDefault(accountId, []);

        public long BalanceOn(Guid accountId, DateOnly date)
        {
            var account = accounts.FirstOrDefault(a => a.Id == accountId)
                ?? throw new ArgumentException($"The plan has no account {accountId}.", nameof(accountId));
            var list = _byAccount.GetValueOrDefault(accountId, []);
            var (low, high) = (0, list.Count);   // the number of events up to the date
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (list[middle].Date <= date) low = middle + 1;
                else high = middle;
            }

            return low == 0 ? account.OpeningCents : list[low - 1].BalanceAfterCents;
        }
    }
}
