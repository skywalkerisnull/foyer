using System.Text.Json;
using System.Text.RegularExpressions;
using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Feeds.Providers.BankSync;

/// <summary>
/// BankSync, from its public documentation of December 2026 (banksync.io/docs/api). Nobody had an account when this was written, so whatever isn't as documented there is refused, not guessed at.
/// </summary>
internal sealed partial class BankSyncProvider(IHttpClientFactory clients, TimeProvider clock) : IBankFeedProvider
{
    public const string Id = "banksync";
    private const string Key = "api_key";

    /// <summary>No account has so many pages in the two years there can be. More is an answer that never ends.</summary>
    private const int MostPages = 200;

    public FeedProviderInfo Info { get; } = new(Id, "BankSync",
        [new(Key, "API key", "In BankSync, open your workspace menu, then Developers. Give the key only “banks: read”.", IsSecret: true)],
        [
            "You say yes to BankSync at your bank, not to Foyer. BankSync is a company in Australia, and reads your bank through Fiskil under the Consumer Data Right.",
            "It sees the accounts you choose there: their names, numbers, balances and up to two years of payments. It can’t move money, and never sees your bank password.",
            "It says that it doesn’t keep all of that, but that it may keep some for support, security, backups and the law, and that other companies host it.",
            "It costs A$10 a month (Standard) for up to five bank logins. Prospera can’t read banks with the cheaper plan.",
            "Read on 30 December 2026. BankSync may have changed them since.",
        ],
        [
            new("Prices", new("https://banksync.io/pricing")), new("Privacy", new("https://banksync.io/privacy")), new("Security", new("https://banksync.io/security")),
            new("Your yes at the bank, and how to end it", new("https://banksync.io/australia/cdr")),
        ],
        BankSyncClient.App,
        // Ten a minute, counted over any 60 seconds, with a little to spare.
        TimeSpan.FromSeconds(7));

    public IReadOnlyDictionary<string, string> Wrong(IReadOnlyDictionary<string, string> values) =>
        KeyShape().IsMatch(values.GetValueOrDefault(Key, "")) ? new Dictionary<string, string>() : new() { [Key] = "A BankSync key starts with bsk_ and has no spaces. Copy all of it." };

    public async Task<FeedCheck> TestAsync(FeedAccess access, CancellationToken ct)
    {
        using var answer = await Client(access).GetAsync("whoami", ct);
        var who = Object(Data(answer));
        var scopes = who.TryGetProperty("scopes", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.String ? s.GetString()! : throw NotUnderstood()).ToList() : throw NotUnderstood();
        // Answered on every plan, but these two can't ask for anything else.
        if (!scopes.Contains("banks:read") || Text(who, "planTier") is "free" or "starter") throw new FeedException(FeedTrouble.KeyTooWeak);
        return new(scopes.Exists(s => !s.EndsWith(":read", StringComparison.Ordinal)), Text(who, "workspaceId"));
    }

    public async Task<IReadOnlyList<FeedBank>> ListBanksAsync(FeedAccess access, CancellationToken ct)
    {
        var client = Client(access);
        using var answer = await client.GetAsync("banks", ct);
        var banks = new List<FeedBank>();
        foreach (var bank in List(Data(answer)))
        {
            var (id, name) = (Reference(bank, "id"), FileAccount.Of(null, bank: Text(bank, "name")).Bank);
            try
            {
                using var its = await client.GetAsync($"banks/{Uri.EscapeDataString(id)}/accounts", ct);
                banks.Add(new(id, name, [.. List(Data(its)).Select(a => Account(id, name, a))]));
            }
            catch (FeedException ex) when (ex.Trouble is not (FeedTrouble.KeyRefused or FeedTrouble.KeyTooWeak))
            {
                banks.Add(new(id, name, [], ex.Trouble, ex.FixAt));
            }
        }

        return banks;
    }

    public async Task<FeedRead> ReadAsync(FeedAccess access, FeedAccountRef account, DateOnly from, DateOnly to, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(from, to);
        var read = await ReadDaysAsync(Client(access), $"{Address(account)}/transactions", from, to, ct);
        // Only now: a payment that BankSync puts on the wrong side of where a range was halved is still one of these days'.
        return read.Of(from, to);
    }

    public async Task<IReadOnlyDictionary<FeedAccountRef, FeedBalance>> BalancesAsync(FeedAccess access, IReadOnlyCollection<FeedAccountRef> accounts, CancellationToken ct)
    {
        var client = Client(access);
        var balances = new Dictionary<FeedAccountRef, FeedBalance>();
        foreach (var account in accounts)
        {
            try
            {
                using var answer = await client.GetAsync($"{Address(account)}/balances", ct);
                var balance = Object(Data(answer));
                if (FileCurrency.Other(Text(balance, "currency")) is not null || BankSyncRows.Cents(balance, "amount") is not { } cents) continue;
                balances[account] = new(cents, Instant(Text(balance, "balanceAsOf")));
            }
            catch (FeedException ex) when (ex.Trouble is FeedTrouble.NotSupported or FeedTrouble.AccountGone or FeedTrouble.ApprovalNeeded)
            {
                // Its payments say so as well, where that matters. The others' balances are still good.
            }
        }

        return balances;
    }

    private BankSyncClient Client(FeedAccess access) => new(clients.CreateClient(BankSyncClient.Name), access.Value(Key), access.Pace, clock);

    /// <summary>All the pages of some days. When there are too many payments for one request, it asks for each half of the days.</summary>
    private static async Task<BankSyncRows> ReadDaysAsync(BankSyncClient client, string address, DateOnly from, DateOnly to, CancellationToken ct)
    {
        try
        {
            return await ReadPagesAsync(client, address, from, to, again: true, ct);
        }
        catch (RangeTooLargeException)
        {
            if (from == to) throw new FeedException(FeedTrouble.NotSupported);
            var middle = from.AddDays((to.DayNumber - from.DayNumber) / 2);
            var first = await ReadDaysAsync(client, address, from, middle, ct);
            var second = await ReadDaysAsync(client, address, middle.AddDays(1), to, ct);
            return first.And(second, middle);
        }
    }

    private static async Task<BankSyncRows> ReadPagesAsync(BankSyncClient client, string address, DateOnly from, DateOnly to, bool again, CancellationToken ct)
    {
        var (rows, cursor, asked) = (new BankSyncRows(from, to), (string?)null, new HashSet<string>(StringComparer.Ordinal));
        for (var page = 0; page < MostPages; page++)
        {
            // Both always: left out, `from` is 30 days back and `to` is today by the clock in Greenwich.
            var query = FormattableString.Invariant($"{address}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}{(cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))}");
            JsonDocument answer;
            try
            {
                answer = await client.GetAsync(query, ct);
            }
            catch (StartPagesAgainException)
            {
                return again ? await ReadPagesAsync(client, address, from, to, again: false, ct) : throw new FeedException(FeedTrouble.TryLater);
            }

            using (answer)
            {
                rows.Add(answer.RootElement);
                var meta = Object(answer.RootElement.TryGetProperty("meta", out var its) ? its : default);
                cursor = Text(meta, "cursor");
                var hasMore = meta.TryGetProperty("hasMore", out var more) ? more.ValueKind == JsonValueKind.True : !string.IsNullOrEmpty(cursor);
                if (!hasMore) return rows;
                if (string.IsNullOrEmpty(cursor) || !asked.Add(cursor)) throw NotUnderstood();
            }
        }

        throw NotUnderstood();
    }

    private static FeedBankAccount Account(string bank, string? bankName, JsonElement account)
    {
        var (type, name) = (Text(account, "accountType"), Text(account, "accountName"));
        return new(new(bank, Reference(account, "id")), FileAccount.Of(Text(account, "accountNumber"), name: name, bank: bankName, kind: BankSyncRows.KindOf(type) ?? FileAccount.KindOf(name)),
            FileCurrency.Other(Text(account, "currency")) is null);
    }

    private static string Address(FeedAccountRef account) => $"banks/{Uri.EscapeDataString(account.Bank)}/accounts/{Uri.EscapeDataString(account.Account)}";

    /// <summary>Null when it isn't said, and when it is only a day, which says nothing of when on it.</summary>
    private static DateTimeOffset? Instant(string? text) =>
        text is { Length: > 10 } && WithZone().IsMatch(text) && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : null;

    private static JsonElement Data(JsonDocument answer) => answer.RootElement.TryGetProperty("data", out var data) ? data : throw NotUnderstood();

    private static JsonElement Object(JsonElement element) => element.ValueKind == JsonValueKind.Object ? element : throw NotUnderstood();

    private static IEnumerable<JsonElement> List(JsonElement element) => element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().Select(Object) : throw NotUnderstood();

    /// <summary>An id to ask for something by. It goes in an address, so it is nothing that could lead elsewhere.</summary>
    private static string Reference(JsonElement element, string name) => Text(element, name) is { } text && ReferenceShape().IsMatch(text) ? text : throw NotUnderstood();

    internal static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static FeedException NotUnderstood() => new(FeedTrouble.NotUnderstood);

    [GeneratedRegex(@"\Absk_[A-Za-z0-9_\-]{8,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyShape();

    [GeneratedRegex(@"\A(?=.*[A-Za-z0-9])[A-Za-z0-9_\-:.~|=]{1,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceShape();

    [GeneratedRegex(@"(Z|[+\-]\d\d:?\d\d)\z", RegexOptions.CultureInvariant)]
    private static partial Regex WithZone();
}
