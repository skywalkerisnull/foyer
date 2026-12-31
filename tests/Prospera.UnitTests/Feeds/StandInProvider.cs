using System.Globalization;
using Prospera.Server.Feeds;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Feeds;

/// <summary>A payment as the stand-in's company keeps it: whole cents, and which way they went in a word.</summary>
public sealed record StandInPayment(string Id, DateOnly Date, long Cents, bool IsCredit, string Words, string? Category = null);

/// <summary>
/// Another company than BankSync, with other habits, to keep <see cref="IBankFeedProvider"/> from fitting only the one: it has a second thing to type, tells which way money went in a word, gives the newest first
/// and a page at a time, never more than so many rows for one question, keeps what is on its way apart, has consents that say when they end, and gives the balances of many accounts at once with how fresh they are.
/// </summary>
/// <param name="id">Another short name, for a home with two companies.</param>
/// <param name="name">What that one calls itself.</param>
public sealed class StandInProvider(string id = StandInProvider.Id, string name = "Stand-in") : IBankFeedProvider
{
    public const string Id = "standin";
    public const string Token = "invented-token";

    public int PageSize { get; set; } = 3;
    /// <summary>The most rows it gives for one question, however many pages that is.</summary>
    public int Ceiling { get; set; } = 10;
    public DateTimeOffset? ConsentEnds { get; set; }
    public bool ConsentIsOver { get; set; }
    public FeedTrouble? Fails { get; set; }
    public DateTimeOffset? FreshAt { get; set; }

    /// <summary>The days of payments that can't be read, on every account.</summary>
    public List<DateOnly> Unreadable { get; } = [];
    /// <summary>How many questions it was asked.</summary>
    public int Asked { get; private set; }
    /// <summary>What somebody does while it is being asked, once.</summary>
    public Func<Task>? Meanwhile { get; set; }
    /// <summary>The company's id of the bank: another one once somebody approved it again.</summary>
    public string Consent { get; set; } = "consent-1";
    public Dictionary<string, (string Name, string Number, long BalanceCents)> Accounts { get; } = [];
    public Dictionary<string, List<StandInPayment>> Settled { get; } = [];
    /// <summary>What is on its way, by account. An account that isn't here has no such list, as with a bank that gives none.</summary>
    public Dictionary<string, List<StandInPayment>> Pending { get; } = [];
    /// <summary>Whether <see cref="Pending"/> comes with the settled payments, as at BankSync, or is asked for apart, as at Redbark.</summary>
    public bool PendingComesAlong { get; set; }
    /// <summary>What it says when it is asked for that list apart.</summary>
    public FeedTrouble? PendingFails { get; set; }
    /// <summary>It can't give the list whole.</summary>
    public bool PendingIsPartial { get; set; }
    /// <summary>How often it was asked for that list apart.</summary>
    public int PendingAsked { get; private set; }

    /// <summary>The first day it has; it says so when asked for one before.</summary>
    public DateOnly Goes { get; set; } = new(2020, 1, 1);

    public FeedProviderInfo Info { get; } = new(id, name, [new("customer", "Customer number", "On its first page.", false), new("token", "Token", "Under Keys.", true)],
        ["Nobody’s bank is read."], [new("Prices", new("https://standin.example/prices"))], new("https://standin.example/"), TimeSpan.Zero);

    public IReadOnlyDictionary<string, string> Wrong(IReadOnlyDictionary<string, string> values) =>
        Info.Fields.Where(f => string.IsNullOrWhiteSpace(values.GetValueOrDefault(f.Id))).ToDictionary(f => f.Id, f => $"Enter the {f.Label.ToLowerInvariant()}.");

    public async Task<FeedCheck> TestAsync(FeedAccess access, CancellationToken ct)
    {
        await AskAsync(access, ct);
        return new(CanDoMore: false, LimitedBy: null);
    }

    public async Task<IReadOnlyList<FeedBank>> ListBanksAsync(FeedAccess access, CancellationToken ct)
    {
        await AskAsync(access, ct);
        return ConsentIsOver
            ? [new(Consent, "Example Bank", [], FeedTrouble.ApprovalNeeded, new("https://standin.example/consents/1"), ConsentEnds)]
            : [new(Consent, "Example Bank", [.. Accounts.Select(a => new FeedBankAccount(new(Consent, a.Key), FileAccount.Of(a.Value.Number, name: a.Value.Name, bank: "Example Bank")))], ApprovedUntil: ConsentEnds)];
    }

    public async Task<FeedRead> ReadAsync(FeedAccess access, FeedAccountRef account, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var first = from < Goes ? Goes : from;
        return new([.. (await DaysAsync(access, account, first, to, ct)).Select(p => new FeedRow(FeedIds.Of(id, p.Id)!, p.Date, p.IsCredit ? p.Cents : -p.Cents, ImportText.Description(p.Words)!) { Category = p.Category })], first, to, Unread: [.. Unreadable.Where(d => d >= first && d <= to).Select(d => $"unread {d:yyyyMMdd}")]) { Pending = PendingComesAlong ? PendingOf(account) : null };
    }

    public async Task<FeedPending?> PendingAsync(FeedAccess access, FeedAccountRef account, DateOnly to, CancellationToken ct)
    {
        await AskAsync(access, ct);
        PendingAsked++;
        return PendingFails is { } trouble ? throw new FeedException(trouble) : PendingOf(account);
    }

    private FeedPending? PendingOf(FeedAccountRef account) => !Pending.TryGetValue(account.Account, out var all) ? null
        : new([.. all.Select(p => new FeedPendingRow(FeedIds.Of(id, p.Id), p.Date, p.IsCredit ? p.Cents : -p.Cents, ImportText.Description(p.Words)!))], !PendingIsPartial);

    public async Task<IReadOnlyDictionary<FeedAccountRef, FeedBalance>> BalancesAsync(FeedAccess access, IReadOnlyCollection<FeedAccountRef> accounts, CancellationToken ct)
    {
        await AskAsync(access, ct);
        return accounts.Where(a => Accounts.ContainsKey(a.Account)).ToDictionary(a => a, a => new FeedBalance(Accounts[a.Account].BalanceCents, FreshAt));
    }

    /// <summary>Fewer days at a time while there are as many rows as it ever gives.</summary>
    private async Task<List<StandInPayment>> DaysAsync(FeedAccess access, FeedAccountRef account, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (rows, page) = (new List<StandInPayment>(), 0);
        while (true)
        {
            await AskAsync(access, ct);
            if (!Settled.TryGetValue(account.Account, out var all)) throw new FeedException(FeedTrouble.AccountGone);
            var answer = all.Where(p => p.Date >= from && p.Date <= to).OrderByDescending(p => p.Date).Take(Ceiling).Skip(page++ * PageSize).Take(PageSize).ToList();
            rows.AddRange(answer);
            if (answer.Count < PageSize) break;
        }

        if (rows.Count < Ceiling) return rows;
        if (from == to) throw new FeedException(FeedTrouble.NotSupported);
        var middle = from.AddDays((to.DayNumber - from.DayNumber) / 2);
        return [.. await DaysAsync(access, account, middle.AddDays(1), to, ct), .. await DaysAsync(access, account, from, middle, ct)];
    }

    private async Task AskAsync(FeedAccess access, CancellationToken ct)
    {
        await access.Pace.TurnAsync(ct);
        Asked++;
        if (Meanwhile is { } then)
        {
            Meanwhile = null;
            await then();
        }

        if (access.Value("token") != Token) throw new FeedException(FeedTrouble.KeyRefused);
        if (Fails is { } trouble) throw new FeedException(trouble);
    }
}

/// <summary>Counts the turns taken, and waits for none.</summary>
public sealed class CountedPace : IFeedPace
{
    public int Turns { get; private set; }
    public List<TimeSpan> Holds { get; } = [];

    public Task TurnAsync(CancellationToken ct)
    {
        Turns++;
        return Task.CompletedTask;
    }

    public Task HoldAsync(TimeSpan time, CancellationToken ct)
    {
        Holds.Add(time);
        return Task.CompletedTask;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Turns} turns");
}
