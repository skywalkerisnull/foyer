using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Something a change can be about: a bill, income, transfer or pay, the household's own or one that a change adds.</summary>
/// <param name="Cents">How much each time, or the pay before tax a year.</param>
public sealed record ScenarioItem(string Id, string Name, long Cents, Frequency Frequency, bool IsPay, bool HasOwnNet = false);

/// <summary>Week-to-week spending that the forecast has.</summary>
/// <param name="WeeklyCents">What its bills and repayments leave, which is what a percentage changes.</param>
/// <param name="WholeCents">All of it, with those.</param>
/// <param name="IntoAccountsCents">What goes into accounts, which a change to all spending leaves.</param>
public sealed record ScenarioSpending(string Id, string Name, long WeeklyCents, long WholeCents, long IntoAccountsCents = 0);

/// <summary>A loan or savings account as it is now.</summary>
/// <param name="Repaid">What the next repayment is; null when it isn't known.</param>
public sealed record ScenarioAccount(string Id, string Name, AccountTerms? Terms, long? Repaid)
{
    public bool HasTerms => Terms is not null && Terms.TermsCase != AccountTerms.TermsOneofCase.None;

    /// <summary>Whether its rate and repayments can change: it has terms, as whatever a what-if buys has.</summary>
    public bool CanChange => HasTerms || Terms is null;
}

/// <summary>The household's own figures, which changes are filled in from and described with.</summary>
public sealed class ScenarioHousehold
{
    public required HouseholdNames Names { get; init; }
    public required DateOnly Today { get; init; }
    public required Assumptions Assumptions { get; init; }
    /// <summary>The largest debt first.</summary>
    public required IReadOnlyList<ScenarioAccount> Loans { get; init; }
    public required IReadOnlyList<ScenarioAccount> Savings { get; init; }
    public required IReadOnlyList<ScenarioItem> Items { get; init; }
    public required IReadOnlyList<ScenarioSpending> Spending { get; init; }

    /// <summary>The changes of the scenario being shown.</summary>
    public IReadOnlyList<ScenarioChange> Changes { get; init; } = [];

    /// <summary>What a change to all spending changes.</summary>
    public ScenarioSpending AllSpending => new("", "all spending", Spending.Sum(s => s.WeeklyCents - s.IntoAccountsCents), Spending.Sum(s => s.WholeCents - s.IntoAccountsCents));

    /// <summary>Where most of the household's cash is, first.</summary>
    public IReadOnlyList<Account> Cash => [.. Names.Accounts.Where(a => a.ClosedOn is null && a.Kind.HoldsCash()).OrderByDescending(a => a.BalanceCents)];

    /// <summary>The account big things are paid from: the one a loan is repaid from, or an everyday one if there is any.</summary>
    public Account? Everyday => Loans.Select(l => Cash.FirstOrDefault(a => a.Id == l.Terms?.Loan?.PaidFromAccountId)).FirstOrDefault(a => a is not null) ?? Cash.FirstOrDefault(a => a.Kind == AccountKind.Transaction) ?? Cash.FirstOrDefault();

    public DateOnly NextMonth => new DateOnly(Today.Year, Today.Month, 1).AddMonths(1);

    /// <summary>Only the names, for saying what changes do without what they were before.</summary>
    public static ScenarioHousehold OfNames(HouseholdNames names, DateOnly today) => new() { Names = names, Today = today, Assumptions = new(), Loans = [], Savings = [], Items = [], Spending = [] };

    /// <param name="baseline">The forecast without changes.</param>
    /// <param name="scenario">The scenario being changed, whose own additions can be changed too.</param>
    /// <param name="run">The forecast with it.</param>
    public static async Task<ScenarioHousehold> LoadAsync(ProsperaApiClient api, HouseholdNames names, DateOnly today, RunForecastResponse baseline, Scenario? scenario = null, RunForecastResponse? run = null, CancellationToken ct = default)
    {
        var rated = names.Accounts.Where(a => a.ClosedOn is null && a.Kind.Terms() is TermsKind.Loan or TermsKind.Savings && !a.IsPaidNone()).ToList();
        var terms = EachAsync(rated, a => api.GetAccountTermsAsync(a.Id, ct));
        var repayments = api.ListForecastEventsAsync(new() { Years = 1, Kind = ForecastEventKind.Repayment }, ct);
        var items = ItemsAsync(api, ct);
        var spending = SpendingAsync(api, baseline, ct);
        await Task.WhenAll(terms, repayments, items, spending);

        var repaid = (await repayments).Events.GroupBy(e => e.AccountId).ToDictionary(e => e.Key, e => Math.Abs(e.First().AmountCents));
        var accounts = rated.Zip(await terms, (a, t) => (Account: a, Terms: t)).ToList();
        IEnumerable<ScenarioAccount> Of(TermsKind kind) => accounts.Where(a => a.Account.Kind.Terms() == kind).OrderByDescending(a => Math.Abs(a.Account.BalanceCents))
            .Select(a => new ScenarioAccount(a.Account.Id, a.Account.Name, a.Terms, repaid.TryGetValue(a.Account.Id, out var cents) ? cents : null));
        var bought = (run?.Accounts ?? []).Where(a => a.ChangeId.Length > 0 && a.Kind.Terms() == TermsKind.Loan).Select(a => new ScenarioAccount(a.Id, a.Name, null, null));
        var added = (scenario?.Changes ?? []).Select(c => c.ChangeCase switch
        {
            ScenarioChange.ChangeOneofCase.AddFlow => new ScenarioItem(c.Id, c.AddFlow.Name, c.AddFlow.AmountCents, c.AddFlow.Frequency, false),
            ScenarioChange.ChangeOneofCase.AddPay => new ScenarioItem(c.Id, c.AddPay.Name, c.AddPay.GrossYearlyCents, c.AddPay.Frequency, true, c.AddPay.HasNetPerPayCents),
            _ => null,
        }).OfType<ScenarioItem>();
        return new()
        {
            Names = names, Today = today, Assumptions = baseline.Assumptions, Loans = [.. Of(TermsKind.Loan), .. bought], Savings = [.. Of(TermsKind.Savings).Where(s => s.Terms?.Savings is not null || names.Account(s.Id)?.Kind == AccountKind.Savings)],
            Items = [.. await items, .. added], Spending = await spending, Changes = scenario?.Changes ?? [],
        };
    }

    /// <summary>Asks about each, a few at a time, so that one page never takes every connection there is.</summary>
    private static async Task<IReadOnlyList<TResult>> EachAsync<T, TResult>(IReadOnlyList<T> all, Func<T, Task<TResult>> ask)
    {
        var results = new List<TResult>(all.Count);
        foreach (var few in all.Chunk(4)) results.AddRange(await Task.WhenAll(few.Select(ask)));
        return results;
    }

    private static async Task<IReadOnlyList<ScenarioItem>> ItemsAsync(ProsperaApiClient api, CancellationToken ct)
    {
        var items = (await api.ListRecurringItemsAsync(ct: ct)).Where(i => i.NextDue is not null).ToList();
        var pays = await EachAsync(items, i => i.Kind == RecurringKind.Income && i.PersonId.Length > 0 ? ForecastForms.OrNoneAsync(api.GetPayDetailAsync(i.Id, ct)) : Task.FromResult<PayDetail?>(null));
        return [.. items.Zip(pays, (i, p) => new ScenarioItem(i.Id, i.Name, p?.GrossYearlyCents ?? Math.Abs(i.AmountCents), i.Frequency, p is not null, p?.HasNetPerPayCents == true)).OrderByDescending(i => i.IsPay).ThenByDescending(i => i.IsPay ? i.Cents : 0)];
    }

    /// <summary>What the forecast spends each week, called by the envelope and, when there are several budgets, by the budget too.</summary>
    private static async Task<IReadOnlyList<ScenarioSpending>> SpendingAsync(ProsperaApiClient api, RunForecastResponse baseline, CancellationToken ct)
    {
        var budgets = await api.ListBudgetsAsync(ct);
        var envelopes = (await api.ListEnvelopesOfEachAsync(budgets, ct: ct)).ToDictionary(e => e.Envelope.Id, e => e.Budget.Name);
        return [.. baseline.Spending.Where(s => s.WholeCents > 0).Select(s => new ScenarioSpending(s.Id, NameOf(s), s.WeeklyCents, s.WholeCents, s.IntoAccountsCents))];

        string NameOf(ForecastSpending spending) => envelopes.TryGetValue(spending.Id, out var budget) ? budgets.Count > 1 ? $"{spending.Name} ({budget})" : spending.Name
            : budgets.FirstOrDefault(b => b.Id == spending.Id) is { } own && budgets.Count > 1 ? $"{spending.Name} ({own.Name})" : spending.Name;
    }

    /// <summary>What has to be entered before a kind of change can be asked for; null when nothing does.</summary>
    public (string Why, string Href, string Link)? Missing(ScenarioKind kind) => kind.Slug switch
    {
        "repayment" or "interest-only" or "refinance" when Loans.Count == 0 => ("You have no loans here yet.", "/prospera/accounts", "Add one in Accounts"),
        "repayment" or "interest-only" or "refinance" when !Loans.Any(l => l.CanChange) => ($"This needs the rate and term of {Loans[0].Name}.", $"/prospera/accounts/{Loans[0].Id}#forecast", "Enter them"),
        "rate" when Loans.Count + Savings.Count == 0 => ("You have no loans or savings accounts here yet.", "/prospera/accounts", "Add one in Accounts"),
        "rate" when Loans.Concat(Savings).ToList() is var rated && !rated.Any(a => a.CanChange) => ($"This needs the rate of {rated[0].Name}.", $"/prospera/accounts/{rated[0].Id}#forecast", "Enter it"),
        "pay" or "leave" when !Items.Any(i => i.IsPay) => ("This needs the salary behind one of your regular incomes.", "/prospera/recurring", "Enter it in Bills and income"),
        "item" or "end-item" when Items.All(i => i.IsPay) => ("You have no regular bills, transfers or other income here yet.", "/prospera/recurring", "Add one in Bills and income"),
        "spending" when Spending.Count == 0 => ("The forecast has no week-to-week spending yet.", "/prospera/import", "Import transactions"),
        "one-off" or "new-pay" or "new-item" or "car" or "property" when Cash.Count == 0 => ("This needs an everyday, savings or offset account.", "/prospera/accounts", "Add one in Accounts"),
        _ => null,
    };
}
