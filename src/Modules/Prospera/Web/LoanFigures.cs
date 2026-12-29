using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;

namespace Prospera.Server.Web;

public enum LoanPayoffKind
{
    /// <summary>Paid off on <see cref="LoanPayoff.On"/>.</summary>
    On,
    /// <summary>Still owed at the end of what the forecast looks at.</summary>
    Beyond,
    NothingOwed,
    /// <summary>It has no rate and term.</summary>
    NoTerms,
    /// <summary>The account it is paid from is closed.</summary>
    NoPayingAccount,
    /// <summary>The forecast couldn't be run.</summary>
    Unknown,
}

public sealed record LoanPayoff(LoanPayoffKind Kind, DateOnly On = default);

/// <summary>One loan, with everything a page says about it.</summary>
/// <param name="Terms">Null when its rate and term haven't been entered.</param>
/// <param name="TermsVersion">What a change to the terms is made from.</param>
/// <param name="Repayments">The recurring transfers that pay into it and are still to come.</param>
/// <param name="Found">Regular transfers into it that aren't in Bills and income yet.</param>
/// <param name="Offsets">The offset accounts linked to it that are open.</param>
/// <param name="OwedCents">Null when it has no balance yet; zero when it is in credit.</param>
public sealed record LoanView(
    Account Account, LoanTerms? Terms, uint TermsVersion, IReadOnlyList<RecurringItem> Repayments, IReadOnlyList<RecurringSuggestion> Found, IReadOnlyList<Account> Offsets, long? OwedCents, LoanPayoff Payoff, CheckLoanInterestResponse Check)
{
    /// <summary>What interest is really charged on: what is owed, less what is in its offsets. Null when nothing is owed yet known.</summary>
    public long? ChargedOnCents => OwedCents is { } owed ? LoanFigures.InterestOn(owed, Offsets.Select(o => o.BalanceCents)) : null;
}

/// <summary>Gathers what there is to say about loans, from the API. The forecast is run once, whatever their number.</summary>
internal static class LoanFigures
{
    /// <summary>As far ahead as the forecast looks: a home loan's whole term.</summary>
    private const int Years = 30;

    /// <summary>How far back a loan's repayments say which account pays it.</summary>
    private const int RepaidOverWeeks = 13;

    public static bool IsLoan(this Account account) => account.Kind.Terms() == Server.Data.TermsKind.Loan;

    /// <summary>Whether two or more of a loan's offsets are everyday accounts of one budget. The forecast counts all that a budget earns and spends on the one used most.</summary>
    public static bool ShareABudget(IEnumerable<Account> offsets, IEnumerable<Budget> budgets)
    {
        var ids = offsets.Where(o => o.Kind is AccountKind.Transaction or AccountKind.Offset).Select(o => o.Id).ToHashSet();
        return budgets.Any(b => b.AccountIds.Count(ids.Contains) > 1);
    }

    /// <summary>Home loans first, then car loans, then the rest; the most owed first among each.</summary>
    public static IEnumerable<Account> InOrder(IEnumerable<Account> accounts) => accounts.Where(IsLoan)
        .OrderBy(a => a.Kind switch { AccountKind.Mortgage => 0, AccountKind.CarLoan => 1, _ => 2 })
        .ThenBy(a => a.BalanceCents).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase);

    public static long InterestOn(long owed, IEnumerable<long> offsets) => Math.Max(0, owed - offsets.Where(c => c > 0).Sum());

    /// <param name="points">The loan's balance at each point of a forecast, in date order.</param>
    public static LoanPayoff Payoff(IReadOnlyList<(DateOnly Date, long Cents)> points)
    {
        var last = points.Count - 1;
        while (last >= 0 && points[last].Cents >= 0) last--;
        return last < 0 ? new(LoanPayoffKind.NothingOwed) : last == points.Count - 1 ? new(LoanPayoffKind.Beyond) : new(LoanPayoffKind.On, points[last + 1].Date);
    }

    /// <param name="loans">The open loans to say things about.</param>
    /// <param name="accounts">Every account, for the offsets.</param>
    public static async Task<IReadOnlyList<LoanView>> LoadAsync(ProsperaApiClient api, IReadOnlyList<Account> loans, IReadOnlyList<Account> accounts, CancellationToken ct = default)
    {
        if (loans.Count == 0) return [];
        var items = api.ListRecurringItemsAsync(ct: ct);
        var terms = Task.WhenAll(loans.Select(l => api.GetAccountTermsAsync(l.Id, ct)));
        var checks = Task.WhenAll(loans.Select(l => api.CheckLoanInterestAsync(l.Id, ct)));
        var suggested = api.ListRecurringSuggestionsAsync(ct);
        await Task.WhenAll(items, terms, checks, suggested);
        var entered = (await terms).Select(t => t.TermsCase == AccountTerms.TermsOneofCase.Loan ? t.Loan : null).ToList();
        var versions = (await terms).Select(t => t.Version).ToList();

        // Without any terms there is nothing it could say.
        RunForecastResponse? run = null;
        if (entered.Any(t => t is not null))
        {
            try
            {
                run = await api.RunForecastAsync(new() { Years = Years }, ct);
            }
            catch (ApiPreconditionException)
            {
                // Amounts too large to count: the rest of the page still shows.
            }
        }

        var repayments = await items;
        var checkedAs = await checks;
        var found = await suggested;
        return
        [
            .. loans.Select((loan, i) =>
            {
                var owed = loan.HasBalanceCents ? Math.Max(0, -loan.BalanceCents) : (long?)null;
                return new LoanView(loan, entered[i], versions[i],
                    [.. repayments.Where(r => r.Kind == RecurringKind.Transfer && r.NextDue is not null && (r.AmountCents < 0 ? r.OtherAccountId : r.AccountId) == loan.Id)],
                    [.. found.Where(s => s.Kind == RecurringKind.Transfer && (s.AmountCents < 0 ? s.OtherAccountId : s.AccountId) == loan.Id)],
                    [.. accounts.Where(a => a.ClosedOn is null && entered[i]?.OffsetAccountIds.Contains(a.Id) == true)],
                    owed, PayoffOf(loan.Id, owed, entered[i] is not null, run), checkedAs[i]);
            }),
        ];
    }

    /// <summary>
    /// The account that has paid most of a loan lately, by its own transactions, or that its recurring repayment comes from. Null
    /// when the terms name it already, nothing says, or it isn't an open account that holds cash.
    /// </summary>
    /// <param name="transactions">The loan's, any number of the latest.</param>
    public static Account? PaidFromInstead(LoanView loan, IReadOnlyList<Transaction> transactions, IReadOnlyList<Account> accounts, DateOnly today)
    {
        if (loan.Terms is not { } terms) return null;
        var paid = transactions.Where(t => t.AmountCents > 0 && t.TransferAccountId.Length > 0 && t.Date.ToDay() > today.AddDays(-7 * RepaidOverWeeks))
            .GroupBy(t => t.TransferAccountId, t => t.AmountCents).Select(g => (AccountId: g.Key, Cents: g.Sum())).ToList();
        var most = paid.Find(p => 2 * p.Cents > paid.Sum(a => a.Cents)).AccountId
            ?? (paid.Count == 0 && loan.Repayments.Select(r => r.AmountCents < 0 ? r.AccountId : r.OtherAccountId).Distinct().ToList() is [var only] ? only : null);
        return most is null || most == terms.PaidFromAccountId ? null : accounts.FirstOrDefault(a => a.Id == most && a.ClosedOn is null && a.Kind.HoldsCash());
    }

    private static LoanPayoff PayoffOf(string id, long? owed, bool hasTerms, RunForecastResponse? run)
    {
        if (owed == 0) return new(LoanPayoffKind.NothingOwed);
        if (!hasTerms) return new(LoanPayoffKind.NoTerms);
        if (run is null) return new(LoanPayoffKind.Unknown);
        if (run.Gaps.Any(g => g.AccountId == id && g.Kind == ForecastGapKind.NoPayingAccount)) return new(LoanPayoffKind.NoPayingAccount);
        var at = run.Accounts.Select(a => a.Id).ToList().IndexOf(id);
        return at < 0 ? new(LoanPayoffKind.Unknown) : Payoff([.. run.Points.Select(p => (p.Date.ToDay(), p.BalancesCents[at]))]);
    }
}
