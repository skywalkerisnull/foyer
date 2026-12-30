using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

internal sealed record AccountList(IReadOnlyList<AccountFigures> Accounts);
internal sealed record AccountFigures(string Id, string Name, string Kind, bool IsDebt, IReadOnlyList<OwnerShare> Owners, Money? Balance, string? ValuedOn);
internal sealed record OwnerShare(string Name, string Share);

internal sealed record NetWorthFigures(string AsAt, Money Owned, Money Owed, Money NetWorth, IReadOnlyList<PersonWorthFigures> People, IReadOnlyList<MonthWorth> ByMonth);
internal sealed record PersonWorthFigures(string Name, Money Owned, Money Owed, Money NetWorth);
internal sealed record MonthWorth(string Date, Money NetWorth);

internal sealed record SpendingFigures(string From, string To, IReadOnlyList<CategoryFigures> Income, IReadOnlyList<CategoryFigures> Spending, Money IncomeTotal, Money SpendingTotal, Money NoCategoryIn, Money NoCategoryOut);
internal sealed record CategoryFigures(string Category, string Group, Money Amount);

/// <summary>What there is, and where it went.</summary>
[McpServerToolType]
internal sealed class WorthTools(ProsperaApiClient api, AssistantGate gate, AssistantNote note, HouseholdClock clock)
{
    [Rpc("ListAccounts", "ListPeople", "RecordAssistantCall")]
    [McpServerTool(Name = "list_accounts", Title = "Accounts", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The open accounts: name, kind, who owns how much of each, and today's balance. Debts are negative. An account whose balance comes from a value someone recorded, such as super or a home, has the date of it. An account of shares is one figure: what it holds, trades, prices and gains aren't here.")]
    public Task<Answer<AccountList>> AccountsAsync(RequestContext<CallToolRequestParams> call, CancellationToken ct) => gate.RunAsync<AccountList>(call, async () =>
    {
        var accounts = await api.ListAccountsAsync(ct: ct);
        var people = (await api.ListPeopleAsync(ct)).ToDictionary(p => p.Id, p => Said.Name(p.DisplayName));
        note.Rows = accounts.Count;
        return new([.. accounts.Select(a => new AccountFigures(
            a.Id, Said.Name(a.Name), Said.Kind(a.Kind), a.IsDebt, [.. a.Owners.Select(o => new OwnerShare(people.GetValueOrDefault(o.PersonId, ""), Said.Percent(o.BasisPoints)))],
            a.HasBalanceCents ? Said.Money(a.BalanceCents) : null,
            // What an account holds goes by its last price, which is often from the day something was bought.
            a.Source == BalanceSource.Values ? Said.DayOrNone(a.ValueDate) : null))]);
    });

    [Rpc("GetNetWorth", "GetNetWorthHistory", "RecordAssistantCall")]
    [McpServerTool(Name = "get_net_worth", Title = "Net worth", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What the household owns, owes and is worth today, each person's part, and net worth at the last 12 month ends.")]
    public Task<Answer<NetWorthFigures>> NetWorthAsync(RequestContext<CallToolRequestParams> call, CancellationToken ct) => gate.RunAsync<NetWorthFigures>(call, async () =>
    {
        var now = await api.GetNetWorthAsync(ct);
        var past = await api.GetNetWorthHistoryAsync(HistoryRange.OneYear, ct);
        note.Rows = past.Count;
        if (past.Count > 0) (note.From, note.To) = (past[0].Date.ToDay(), past[^1].Date.ToDay());
        return new(Said.Day(now.Date), Said.Money(now.Household.AssetsCents), Said.Money(now.Household.DebtsCents), Said.Money(now.Household.NetCents),
            [.. now.People.Select(p => new PersonWorthFigures(Said.Name(p.DisplayName), Said.Money(p.Totals.AssetsCents), Said.Money(p.Totals.DebtsCents), Said.Money(p.Totals.NetCents)))],
            [.. past.Select(p => new MonthWorth(Said.Day(p.Date), Said.Money(p.HouseholdCents)))]);
    });

    [Rpc("GetMoneyInOut", "RecordAssistantCall")]
    [McpServerTool(Name = "get_spending", Title = "Money in and out", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What came in and went out in one or more whole months that are over, added up by category. Spending is negative. Transfers between the household's own accounts are left out. Single transactions aren't given, and nothing for this month yet.")]
    public Task<Answer<SpendingFigures>> SpendingAsync(RequestContext<CallToolRequestParams> call,
        [Description("The first month, YYYY-MM.")] string from, [Description("The last month, YYYY-MM: the same one, or at most 12 months in all.")] string to, CancellationToken ct) => gate.RunAsync<SpendingFigures>(call, async () =>
    {
        // This month so far would do as days do: ask today and tomorrow, and the difference is a day's purchases.
        var (start, end) = (Said.ReadMonth("from", from, clock.Today()).First, Said.ReadMonth("to", to, clock.Today()).Last);
        var (first, last) = Said.ReadPeriod(note, DayText.ForInput(start), DayText.ForInput(end));
        var sums = await api.GetMoneyInOutAsync(first, last, ct);
        note.Rows = sums.Income.Count + sums.Spending.Count;
        return new(Said.Day(first), Said.Day(last), [.. sums.Income.Select(Of)], [.. sums.Spending.Select(Of)],
            Said.Money(sums.IncomeCents), Said.Money(sums.SpendingCents), Said.Money(sums.UncategorisedInCents), Said.Money(sums.UncategorisedOutCents));

        static CategoryFigures Of(CategoryAmount c) => new(Said.Name(c.Name), Said.Name(c.Group), Said.Money(c.AmountCents));
    });
}
