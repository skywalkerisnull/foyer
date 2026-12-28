using System.Net;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Stage 8: three payments to a card of the second person's, to see on Settling up: one that Prospera settles, one that two sets of purchases fit, and a
/// round one to confirm. On two accounts of their own, which come to nothing by the end, so nothing that was there before is touched. Any account that has
/// one of their names means it was added already. Only while shared spending is on: turning it on would change what everything else counts as.
/// </summary>
internal sealed class SettleStage(Ready ready, TextWriter output)
{
    private const string Card = "Weekend card", Payer = "Card money";

    /// <summary>How many days before today each purchase was. Each payment is for those before it that weren't paid yet, which it comes to once, twice and once.</summary>
    private static readonly (int DaysAgo, long Cents, string What)[] Bought =
    [
        (12, 86_20, "TALLOW LANE HARDWARE"), (11, 64_91, "GUM STREET CHEMIST"),
        (8, 18_50, "THE LONG LUNCH BAR"), (8, 42_00, "DOG EARED BOOKS"), (7, 41_95, "FERN AND FROND NURSERY"), (6, 18_55, "CRUMB BAKERY"),
        (3, 128_35, "BIG TOP CAMPING"), (2, 71_65, "REDGUM FUEL"),
    ];

    private static readonly (int DaysAgo, long Cents, SettleDoubt Doubt, int Sets)[] Paid = [(9, 151_11, SettleDoubt.Unspecified, 0), (5, 60_50, SettleDoubt.Unspecified, 2), (1, 200_00, SettleDoubt.RoundAmount, 1)];

    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>The steps that were finished. Empty when it was there already.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Why it can't be added now, in a sentence; null when it can.</summary>
    public async Task<string?> WhyNotAsync(CancellationToken ct)
    {
        SharedSpending sharing;
        try
        {
            await api.GetAsync<ListCardPaymentsResponse>("/prospera/v1/cardPayments?count_only=true", ct);
            sharing = await api.GetAsync<SharedSpending>("/prospera/v1/sharing", ct);
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return "this Prospera doesn't have them. Run extend once it does.";
        }

        if (!sharing.On) return "shared spending is off. Turn it on under Settling up and run extend again.";
        var room = HistoryStage.FromDate(sharing.From).AddDays(Bought.Max(b => b.DaysAgo));
        return room <= ready.Today ? null : $"shared spending started too lately to have any. Run extend again from {room:yyyy-MM-dd}.";
    }

    /// <returns>What Settling up doesn't show as it was meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var all = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts;
        if (all.Any(a => a.Name is Card or Payer)) return [];
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [], ct);

        Current = "adding its accounts";
        var opened = ready.Today.AddDays(-Bought.Max(b => b.DaysAgo));
        var payer = await AddAccountAsync(Payer, AccountKind.Transaction, Paid.Sum(p => p.Cents), accounts[Joint]);
        var card = await AddAccountAsync(Card, AccountKind.CreditCard, 0, accounts[Second]);
        done.Add("its accounts");

        Current = "adding its transactions";
        foreach (var (daysAgo, cents, what) in Bought) await AddRowAsync(card, daysAgo, -cents, what);
        var payments = new List<string>();
        foreach (var (daysAgo, cents, _, _) in Paid)
        {
            var (left, arrived) = (await AddRowAsync(payer, daysAgo, -cents, "TRANSFER TO WEEKEND CARD"), await AddRowAsync(card, daysAgo, cents, "PAYMENT RECEIVED"));
            // Prospera may have linked them already, which is what was asked for then.
            await api.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left, InId = arrived, OnlyThese = true }, ct);
            payments.Add(arrived);
        }

        done.Add($"{Bought.Length + (2 * Paid.Length)} transactions");

        Current = "checking Settling up";
        var shown = await api.GetAsync<ListCardPaymentsResponse>("/prospera/v1/cardPayments", ct);
        output.WriteLine($"  Three payments to \"{Card}\", one settled and two to look at: /settle");
        return [.. Paid.Index().Where(p => p.Item.Sets == 0
                ? shown.Settled.SingleOrDefault(s => s.Id == payments[p.Index]) is not { How: SettledHow.Prospera }
                : shown.Waiting.SingleOrDefault(w => w.Id == payments[p.Index]) is not { } waiting || (waiting.SetCount, waiting.Doubt) != (p.Item.Sets, p.Item.Doubt))
            .Select(p => $"The payment of {HistoryStage.ToDate(ready.Today.AddDays(-p.Item.DaysAgo))} isn't as it was meant.")];

        async Task<string> AddAccountAsync(string name, AccountKind kind, long opening, Account like) => (await api.PostAsync<Account>("/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = name, Institution = like.Institution, Kind = kind, Source = BalanceSource.Transactions, OpeningDate = HistoryStage.ToDate(opened), OpeningBalanceCents = opening, Owners = { like.Owners },
        }, ct)).Id;

        async Task<string> AddRowAsync(string account, int daysAgo, long cents, string what) => (await api.PostAsync<Transaction>("/prospera/v1/transactions", new CreateTransactionRequest
        {
            AccountId = account, Date = HistoryStage.ToDate(ready.Today.AddDays(-daysAgo)), AmountCents = cents, Description = what,
        }, ct)).Id;
    }
}
