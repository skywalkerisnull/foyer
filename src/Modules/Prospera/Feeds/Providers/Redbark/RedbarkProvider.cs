using System.Text.Json;
using System.Text.RegularExpressions;
using Prospera.Server.Imports.Parsing;
using static Prospera.Server.Feeds.Providers.ProviderJson;

namespace Prospera.Server.Feeds.Providers.Redbark;

/// <summary>
/// Redbark, from its public documentation of December 2026 (redbark.com/docs/api-reference/v2). Nobody had an account when this was written, so whatever isn't as documented there is refused, not guessed at.
/// </summary>
internal sealed partial class RedbarkProvider(IHttpClientFactory clients, TimeProvider clock) : IBankFeedProvider
{
    public const string Id = "redbark";
    private const string Key = "api_key";

    /// <summary>What reading takes, and nothing more: connections, and accounts with their payments and balances.</summary>
    private static readonly string[] Needed = ["connections:read", "data:read"];

    private const int PageSize = 100;
    /// <summary>It gives 5,000 payments for one question at most, a hundred to a page. More pages are an answer that never ends.</summary>
    private const int MostPages = 60;
    private const int MostBalances = 100;

    /// <summary>How far back a payment can still be on its way: a hotel or a hired car holds money for some weeks.</summary>
    private const int PendingDays = 30;

    public FeedProviderInfo Info { get; } = new(Id, "Redbark",
        [new(Key, "API key", "In Redbark, open Settings, then API & MCP. Give the key only “connections:read” and “data:read”.", IsSecret: true)],
        [
            "You say yes to Redbark at your bank, not to Foyer. Redbark is a company in Australia, and reads your bank through Fiskil under the Consumer Data Right.",
            "It sees the accounts you choose there: their names, balances and payments. It can’t move money, and never sees your bank password.",
            "It says that it keeps no payment or balance for longer than a day, the names and last four digits of your accounts while your yes lasts, and for six years after that a record of what was shared, without the payments.",
            "It costs A$190 a year (Developer) for up to six bank logins and 24 accounts. Prospera can’t read banks with the cheaper plan.",
            "Its terms are for your own accounts, or ones you may share, and don’t let you give your key to somebody else. Ask Redbark before two people use one plan.",
            "In Redbark’s settings, choose the time zone you live in: it gives each payment its day by that.",
            "Read on 30 December 2026. Redbark may have changed them since.",
        ],
        [
            new("Prices", new("https://redbark.com/pricing")), new("Privacy", new("https://redbark.com/privacy")), new("Security", new("https://redbark.com/security")), new("Terms", new("https://redbark.com/terms")),
            new("Your yes at the bank, and how to end it", new("https://redbark.com/docs/consents")),
        ],
        RedbarkClient.App,
        // Payments may be asked for 30 times a minute, with a little to spare.
        TimeSpan.FromSeconds(2.5));

    public IReadOnlyDictionary<string, string> Wrong(IReadOnlyDictionary<string, string> values) =>
        KeyShape().IsMatch(values.GetValueOrDefault(Key, "")) ? new Dictionary<string, string>() : new() { [Key] = "A Redbark key starts with rbk_live_ and has no spaces. Copy all of it." };

    public async Task<FeedCheck> TestAsync(FeedAccess access, CancellationToken ct)
    {
        using var answer = await Client(access).GetAsync("me", ct);
        // This also says whose account it is. That isn't asked for (it takes account:read), and nothing but these two parts is read.
        var key = Inside(answer.RootElement, "key") ?? throw NotUnderstood();
        var scopes = key.TryGetProperty("scopes", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.String ? s.GetString()! : throw NotUnderstood()).ToList() : throw NotUnderstood();
        var hasApi = Inside(answer.RootElement, "entitlements") is { } plan && plan.TryGetProperty("api_access", out var api) ? api.ValueKind : throw NotUnderstood();
        if (hasApi != JsonValueKind.True || Needed.Except(scopes).Any()) throw new FeedException(FeedTrouble.KeyTooWeak);
        return new(scopes.Except(Needed).Any(), null);
    }

    public async Task<IReadOnlyList<FeedBank>> ListBanksAsync(FeedAccess access, CancellationToken ct)
    {
        var client = Client(access);
        var connections = await AllAsync(client, "connections", MostBanks, bank => (Id: Reference(bank, "id"), Status: Text(bank, "status"), Name: Inside(bank, "institution") is { } its ? Text(its, "name") : null,
            Until: Inside(bank, "consent") is { } consent ? Instant(Text(consent, "expires_at")) : null, IsBank: IsBank(bank)), ct);
        // One that is being taken away has nothing to put right, so it is as if it had gone already.
        var banks = connections.Where(c => c.IsBank && c.Status != "revoked").ToList();
        if (banks.Count == 0) return [];

        var accounts = (await AllAsync(client, "accounts", MostAccounts, account => (Bank: Text(account, "connection"), Account: account.Clone(), IsBank: IsBank(account), Status: Text(account, "status")), ct))
            // One whose first payments are still on their way would look whole and not be: it is listed once they are there.
            .Where(a => a.IsBank && a.Status == "available").ToLookup(a => a.Bank, a => a.Account, StringComparer.Ordinal);
        return [.. banks.Select(bank =>
        {
            var name = FileAccount.Of(null, bank: bank.Name).Bank;
            FeedTrouble? trouble = bank.Status switch
            {
                "active" or "expiring" => null,
                "expired" or "invalidated" => FeedTrouble.ApprovalNeeded,
                "pending" => FeedTrouble.TryLater,
                _ => FeedTrouble.NotUnderstood,
            };
            return new FeedBank(bank.Id, name, trouble is null ? [.. accounts[bank.Id].Select(a => Account(bank.Id, name, a))] : [], trouble, ApprovedUntil: bank.Until);
        })];
    }

    public async Task<FeedRead> ReadAsync(FeedAccess access, FeedAccountRef account, DateOnly from, DateOnly to, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);
        var client = Client(access);
        var read = await ProviderRows.ReadAsync(from, to, async (first, last) =>
        {
            var rows = new RedbarkRows(first, last);
            // Both always: left out, `from` is 30 days back. A day is taken by the time zone that its own days are written in.
            await EachPageAsync(client, "transactions", FormattableString.Invariant($"account={Uri.EscapeDataString(account.Account)}&from={first:yyyy-MM-dd}&to={last:yyyy-MM-dd}&"), rows.Add, ct);
            return rows;
        });
        return read.Of(from, to);
    }

    /// <summary>A question of its own: with them in it Redbark reads the two apart, and refuses the whole when it can't put them together.</summary>
    public async Task<FeedPending?> PendingAsync(FeedAccess access, FeedAccountRef account, DateOnly to, CancellationToken ct)
    {
        var (client, from) = (Client(access), to.AddDays(-PendingDays));
        var read = await ProviderRows.ReadAsync(from, to, async (first, last) =>
        {
            var rows = new RedbarkRows(first, last, onlyPending: true);
            await EachPageAsync(client, "transactions", FormattableString.Invariant($"account={Uri.EscapeDataString(account.Account)}&from={first:yyyy-MM-dd}&to={last:yyyy-MM-dd}&include_pending=true&"), rows.Add, ct);
            return rows;
        });
        return read.Of(from, to).Pending;
    }

    public async Task<IReadOnlyDictionary<FeedAccountRef, FeedBalance>> BalancesAsync(FeedAccess access, IReadOnlyCollection<FeedAccountRef> accounts, CancellationToken ct)
    {
        var client = Client(access);
        var balances = new Dictionary<FeedAccountRef, FeedBalance>();
        foreach (var some in accounts.Distinct().Chunk(MostBalances)) await AskAsync(some);
        return balances;

        async Task AskAsync(IReadOnlyCollection<FeedAccountRef> some)
        {
            var byId = some.ToDictionary(a => a.Account, StringComparer.Ordinal);
            try
            {
                using var answer = await client.GetAsync("balances?" + string.Join('&', some.Select(a => "account=" + Uri.EscapeDataString(a.Account))), ct);
                foreach (var balance in List(answer.RootElement, "data"))
                {
                    if (Text(balance, "account") is not { } id || !byId.TryGetValue(id, out var account) || Inside(balance, "current") is not { } money
                        || FileCurrency.Other(Text(money, "currency")) is not null || RedbarkRows.Cents(money) is not { } cents) continue;
                    // Without a time it is a copy of an age that nobody knows.
                    balances[account] = new(cents, Instant(Text(balance, "observed_at")));
                }
            }
            catch (FeedException ex) when (ex.Trouble is FeedTrouble.AccountGone or FeedTrouble.NotSupported or FeedTrouble.NotUnderstood)
            {
                // One that it doesn't know makes it refuse them all.
                if (some.Count == 1) return;
                foreach (var one in some) await AskAsync([one]);
            }
        }
    }

    private RedbarkClient Client(FeedAccess access) => new(clients.CreateClient(RedbarkClient.Name), access.Value(Key), access.Pace, clock);

    private static async Task<List<T>> AllAsync<T>(RedbarkClient client, string path, int most, Func<JsonElement, T> read, CancellationToken ct)
    {
        var all = new List<T>();
        await EachPageAsync(client, path, "", page => all.AddRange(List(page, "data").Select(read).Few(most - all.Count)), ct);
        return all;
    }

    private static async Task EachPageAsync(RedbarkClient client, string path, string query, Action<JsonElement> take, CancellationToken ct)
    {
        var (address, asked) = (FormattableString.Invariant($"{path}?{query}limit={PageSize}"), new HashSet<string>(StringComparer.Ordinal));
        for (var page = 0; page < MostPages; page++)
        {
            using var answer = await client.GetAsync(address, ct);
            take(answer.RootElement);
            if (RedbarkClient.Next(answer.RootElement, path) is not { } next) return;
            if (!asked.Add(next)) throw NotUnderstood();
            address = next;
        }

        throw NotUnderstood();
    }

    /// <summary>Not shares, and not a folder of statements that somebody uploaded there.</summary>
    private static bool IsBank(JsonElement element) => Text(element, "category") == "banking" && Text(element, "provider") != "documents";

    private static FeedBankAccount Account(string bank, string? bankName, JsonElement account)
    {
        var name = Text(account, "nickname") is { } nickname && !string.IsNullOrWhiteSpace(nickname) ? nickname : Text(account, "name");
        return new(new(bank, Reference(account, "id")), FileAccount.Of(Text(account, "account_number"), name: name, bank: bankName, kind: RedbarkRows.KindOf(Text(account, "type"), $"{name} {Text(account, "name")}")),
            Text(account, "currency") is { } currency && FileCurrency.Other(currency) is null);
    }

    [GeneratedRegex(@"\Arbk_live_[A-Za-z0-9_\-]{8,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyShape();
}
