namespace Prospera.Forecasting;

public enum EventKind
{
    PayIn, IncomeIn, InterestEarned, DividendIn, TaxRefund, SuperContribution, ContributionsTax, TransferOut, TransferIn,
    InterestCharged, Repayment, BillOut, Spending, CardPayment, TaxBill, Growth,
}

public enum SourceKind { Pay, Flow, Spending, Account, TaxYear }

/// <summary>One change to one balance, with what caused it. The amount is signed. For a tax year the source is the person.</summary>
public sealed record Event(int Sequence, DateOnly Date, EventKind Kind, Guid AccountId, long AmountCents, long BalanceAfterCents,
    SourceKind Source, Guid SourceId, Guid? ChangeId, string Label);

/// <summary>Something the household should know. For a shortfall the cents are the lowest balance, which is negative.</summary>
public sealed record Warning(WarningKind Kind, DateOnly Date, Guid? AccountId, long Cents, string Label);

public enum WarningKind { Shortfall, LoanNotCleared, InterestOnlyEnded, ConcessionalCapPassed, AssumedTaxYear, ChangeLeftOut }

/// <summary>One person's tax for a financial year.</summary>
public sealed record TaxYearResult(Guid PersonId, int EndsIn);   // the rest comes with the tax lines, in F6

/// <summary>What a plan leads to: every event in order, and what is worked out from them.</summary>
public sealed record ForecastResult(Plan Plan, IReadOnlyList<Event> Events, IReadOnlyList<TaxYearResult> TaxYears, IReadOnlyList<Warning> Warnings)
{
    private BalanceIndex? _index;

    /// <summary>The balance at the close of a day: the opening balance plus the events to then.</summary>
    public long BalanceOn(Guid accountId, DateOnly date)
    {
        // A copy made with other events or accounts brings this index along, so check whose it is.
        if (_index is not { } index || index.Events != Events || index.Accounts != Plan.Accounts)
            _index = index = new(Plan.Accounts, Events);
        return index.BalanceOn(accountId, date);
    }

    public bool Equals(ForecastResult? other) =>
        other is not null && Plan == other.Plan && Events == other.Events && TaxYears == other.TaxYears && Warnings == other.Warnings;

    public override int GetHashCode() => HashCode.Combine(Plan, Events, TaxYears, Warnings);

    private sealed class BalanceIndex(IReadOnlyList<PlanAccount> accounts, IReadOnlyList<Event> events)
    {
        private readonly Dictionary<Guid, List<Event>> _byAccount = events.GroupBy(e => e.AccountId).ToDictionary(g => g.Key, g => g.ToList());

        public IReadOnlyList<PlanAccount> Accounts => accounts;

        public IReadOnlyList<Event> Events => events;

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
