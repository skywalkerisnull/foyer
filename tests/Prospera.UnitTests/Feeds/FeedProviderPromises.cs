using System.Globalization;
using System.Web;
using Prospera.Server.Feeds;
using Prospera.Server.Feeds.Providers.BankSync;
using Prospera.Server.Feeds.Providers.Redbark;
using static Prospera.UnitTests.Feeds.InventedBankSync;

namespace Prospera.UnitTests.Feeds;

/// <summary>What everything outside a provider's folder relies on, whoever the provider is. A new one gets a class here.</summary>
public abstract class FeedProviderPromises
{
    protected static readonly FeedAccountRef Account = new("consent-1", "acc-1");
    protected static readonly DateOnly Start = new(2026, 11, 1);

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected CountedPace Pace { get; } = new();

    /// <summary>A provider whose account has these payments, money in positive, and access to it.</summary>
    protected abstract (IBankFeedProvider Provider, FeedAccess Access) With(IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments, bool isRefused = false);

    /// <summary>Two or three a day, two of them the same, and more than one page or question holds.</summary>
    private static List<(string, DateOnly, long, string)> Month() =>
        [.. Enumerable.Range(0, 70).Select(i => ($"p{i}", Start.AddDays(i * 30 / 70), i % 7 == 0 ? 1_000_00L : -4_50, "EXAMPLE COFFEE"))];

    [Fact]
    public async Task Every_payment_of_the_days_is_given_once_with_money_in_positive()
    {
        var month = Month();
        var (provider, access) = With(month);
        var (from, to) = (Start.AddDays(3), Start.AddDays(20));

        var read = await provider.ReadAsync(access, Account, from, to, Ct);

        Assert.Equal(month.Where(p => p.Item2 >= from && p.Item2 <= to).Select(p => (FeedIds.Of(provider.Info.Id, p.Item1)!, p.Item2, p.Item3, p.Item4)).Order(),
            read.Rows.Select(r => (r.Id, r.Date, r.AmountCents, r.Description)).Order());
        Assert.Equal((from, to, true, 0, false), (read.From, read.To, read.IsWhole, read.Unreadable, read.Rows.Any(r => r.IsDisputed)));
        Assert.True(Pace.Turns > 1);
    }

    [Fact]
    public async Task A_quiet_time_is_an_answer()
    {
        var (provider, access) = With([]);
        var read = await provider.ReadAsync(access, Account, Start, Start.AddDays(6), Ct);
        Assert.Empty(read.Rows);
        Assert.True(read.IsWhole);
    }

    [Fact]
    public async Task A_refused_key_is_the_same_trouble_everywhere()
    {
        var (provider, access) = With([], isRefused: true);
        foreach (var asked in (Func<Task>[])[() => provider.TestAsync(access, Ct), () => provider.ListBanksAsync(access, Ct), () => provider.ReadAsync(access, Account, Start, Start, Ct), () => provider.BalancesAsync(access, [Account], Ct)])
        {
            Assert.Equal(FeedTrouble.KeyRefused, (await Assert.ThrowsAsync<FeedException>(asked)).Trouble);
        }
    }

    [Fact]
    public void It_says_what_the_page_needs()
    {
        var (provider, _) = With([]);
        var info = provider.Info;
        Assert.Matches("^[a-z]+$", info.Id);
        Assert.True(info.Id.Length <= FeedIds.ProviderMax);
        Assert.NotEmpty(info.Before);
        Assert.Contains(info.Fields, f => f.IsSecret);
        Assert.Equal(info.Fields.Count, info.Fields.Select(f => f.Id).Distinct().Count());
        Assert.All(info.Links.Select(l => l.Address).Append(info.Site), a => Assert.Equal(Uri.UriSchemeHttps, a.Scheme));
        Assert.Equal(info.Fields.Select(f => f.Id), provider.Wrong(new Dictionary<string, string>()).Keys);
    }
}

public sealed class StandInPromises : FeedProviderPromises
{
    protected override (IBankFeedProvider Provider, FeedAccess Access) With(IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments, bool isRefused = false) =>
        (new StandInProvider { Settled = { ["acc-1"] = [.. payments.Select(p => new StandInPayment(p.Id, p.Date, Math.Abs(p.Cents), p.Cents > 0, p.Words))] } },
            new(new Dictionary<string, string> { ["customer"] = "1", ["token"] = isRefused ? "another" : StandInProvider.Token }, Pace));
}

public sealed class BankSyncPromises : FeedProviderPromises
{
    protected override (IBankFeedProvider Provider, FeedAccess Access) With(IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments, bool isRefused = false) =>
        (new BankSyncProvider(new InventedBankSync(r => isRefused ? Refusal(401) : Answer(r, payments)), TimeProvider.System), new(new Dictionary<string, string> { ["api_key"] = "bsk_invented_0123456789" }, Pace));

    private static HttpResponseMessage Answer(HttpRequestMessage request, IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments)
    {
        const int page = 8;
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var (from, to) = (DateOnly.Parse(query["from"]!, CultureInfo.InvariantCulture), DateOnly.Parse(query["to"]!, CultureInfo.InvariantCulture));
        var all = payments.Where(p => p.Date >= from && p.Date <= to).ToList();
        if (all.Count > 25) return Refusal(400, "\"code\":\"transaction_range_too_large\"");
        var at = int.Parse(query["cursor"] ?? "0", CultureInfo.InvariantCulture);
        var next = at + page < all.Count ? $"\"{at + page}\"" : "null";
        return Page(string.Join(',', all.Skip(at).Take(page).Select(p => Row(p.Id, p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), (p.Cents / 100m).ToString(CultureInfo.InvariantCulture), p.Words))),
            $"\"count\":1,\"hasMore\":{(next == "null" ? "false" : "true")},\"cursor\":{next}");
    }
}

public sealed class RedbarkPromises : FeedProviderPromises
{
    protected override (IBankFeedProvider Provider, FeedAccess Access) With(IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments, bool isRefused = false) =>
        (new RedbarkProvider(new InventedRedbark(r => isRefused ? InventedRedbark.Refused(401) : Answer(r, payments)), TimeProvider.System), new(new Dictionary<string, string> { ["api_key"] = InventedRedbark.Key }, Pace));

    private static HttpResponseMessage Answer(HttpRequestMessage request, IReadOnlyList<(string Id, DateOnly Date, long Cents, string Words)> payments)
    {
        const int page = 8;
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        // Everything after the first page is in its token.
        if (query["page"] is { } token) query = HttpUtility.ParseQueryString(token.Replace('.', '&').Replace('_', '='));
        var (from, to) = (DateOnly.Parse(query["from"]!, CultureInfo.InvariantCulture), DateOnly.Parse(query["to"]!, CultureInfo.InvariantCulture));
        var all = payments.Where(p => p.Date >= from && p.Date <= to).OrderByDescending(p => p.Date).ToList();
        var at = int.Parse(query["at"] ?? "0", CultureInfo.InvariantCulture);
        var next = FormattableString.Invariant($"https://api.redbark.com/v2/transactions?page=from_{from:yyyy-MM-dd}.to_{to:yyyy-MM-dd}.at_{at + page}");
        return InventedRedbark.Page(string.Join(',', all.Skip(at).Take(page).Select(p => InventedRedbark.Row(p.Id, p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.Cents, p.Words))),
            at + page < all.Count ? next : null, isTruncated: all.Count > 25);
    }
}
