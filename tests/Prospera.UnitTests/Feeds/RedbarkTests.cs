using System.Web;
using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Feeds.Providers.Redbark;
using static Prospera.UnitTests.Feeds.InventedRedbark;

namespace Prospera.UnitTests.Feeds;

/// <summary>Redbark's client against its public documentation: what it asks for, what it takes and what it refuses.</summary>
public class RedbarkTests
{
    private static readonly DateOnly From = new(2026, 11, 1), To = new(2026, 11, 30);
    private static readonly FeedAccountRef Ref = new("conn_1", OneAccount);
    private readonly CountedPace pace = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (RedbarkProvider Provider, FeedAccess Access) With(InventedRedbark bank) =>
        (new(bank, TimeProvider.System), new(new Dictionary<string, string> { ["api_key"] = InventedRedbark.Key }, pace));

    private Task<FeedRead> ReadAsync(InventedRedbark bank)
    {
        var (provider, access) = With(bank);
        return provider.ReadAsync(access, Ref, From, To, Ct);
    }

    private Task<FeedRead> ReadAsync(params string[] rows) => ReadAsync(new InventedRedbark(_ => Page(string.Join(',', rows))));

    private async Task<FeedException> RefusedAsync(Func<HttpResponseMessage> says) => await Assert.ThrowsAsync<FeedException>(() => ReadAsync(new InventedRedbark(_ => says())));

    [Fact]
    public async Task Every_question_has_the_key_and_the_version_and_only_asks()
    {
        var bank = new InventedRedbark(_ => Page(Row("t1", "2026-11-05", -500)));
        await ReadAsync(bank);

        var asked = Assert.Single(bank.Asked);
        Assert.Equal((HttpMethod.Get, "api.redbark.com", $"Bearer {InventedRedbark.Key}"), (asked.Method, asked.RequestUri!.Host, asked.Headers.Authorization!.ToString()));
        Assert.Equal("2026-10-01.wattle", Assert.Single(asked.Headers.GetValues("Redbark-Version")));
        // Both days always, and pending ones are never asked for.
        Assert.Equal($"transactions?account={OneAccount}&from=2026-11-01&to=2026-11-30&limit=100", Assert.Single(bank.Paths));
    }

    [Fact]
    public async Task What_is_on_its_way_is_a_question_of_its_own()
    {
        var bank = new InventedRedbark(_ => Page(string.Join(',', Row("t1", "2026-11-29", -500, "EXAMPLE CAFE", status: "pending"), Row("t2", "2026-11-28", -600))));
        var pending = await PendingAsync(bank);

        Assert.Equal($"transactions?account={OneAccount}&from=2026-10-31&to=2026-11-30&include_pending=true&limit=100", Assert.Single(bank.Paths));
        Assert.Equal(new(FeedIds.Of("redbark", "t1"), new(2026, 11, 29), -5_00, "EXAMPLE CAFE"), Assert.Single(pending.Rows));
        Assert.True(pending.IsWhole);
        Assert.Null((await ReadAsync(Row("t1", "2026-11-29", -500, status: "pending"))).Pending);
    }

    [Fact]
    public async Task When_the_two_cannot_be_put_together_fewer_days_are_asked_for()
    {
        var bank = new InventedRedbark(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)["from"] == "2026-10-31" && HttpUtility.ParseQueryString(r.RequestUri!.Query)["to"] == "2026-11-30"
            ? Refused(400, "transaction_search_incomplete") : Page(Row("t" + r.RequestUri!.Query.GetHashCode(StringComparison.Ordinal), HttpUtility.ParseQueryString(r.RequestUri!.Query)["to"]!, -500, status: "pending")));

        Assert.Equal((2, true), (await PendingAsync(bank) is var all ? all.Rows.Count : 0, all.IsWhole));
        await Assert.ThrowsAsync<FeedException>(() => PendingAsync(new(_ => Refused(400, "transaction_search_incomplete"))));
    }

    [Fact]
    public async Task One_that_cannot_be_read_makes_it_less_than_whole()
    {
        foreach (var row in (string[])[Row("t1", "2026-11-29", -500, status: "authorised"), Row("t1", "2026-11-29", -500, status: "pending", currency: "usd"), Row("t1", "2026-11-29", 500, direction: "debit", status: "pending")])
        {
            Assert.False((await PendingAsync(new(_ => Page(row)))).IsWhole);
        }
    }

    private async Task<FeedPending> PendingAsync(InventedRedbark bank)
    {
        var (provider, access) = With(bank);
        return (await provider.PendingAsync(access, Ref, To, Ct))!;
    }

    [Theory]
    [InlineData("[\"connections:read\",\"data:read\"]", "true", null, false)]
    [InlineData("[\"connections:read\",\"data:read\",\"account:read\"]", "true", null, true)]
    [InlineData("[\"connections:read\",\"data:read\",\"syncs:write\"]", "true", null, true)]
    [InlineData("[\"data:read\"]", "true", FeedTrouble.KeyTooWeak, false)]
    [InlineData("[\"connections:read\",\"data:read\"]", "false", FeedTrouble.KeyTooWeak, false)]
    public async Task A_key_is_good_with_two_scopes_on_a_plan_with_the_api(string scopes, string hasApi, FeedTrouble? trouble, bool canDoMore)
    {
        var bank = new InventedRedbark(_ => Json($$$"""{"id":"acc_1","email":null,"name":null,"entitlements":{"api_access":{{{hasApi}}},"brokerage":false},"key":{"id":"key_1","name":"Prospera","scopes":{{{scopes}}},"legacy":false}}"""));
        var (provider, access) = With(bank);
        if (trouble is { } wrong) Assert.Equal(wrong, (await Assert.ThrowsAsync<FeedException>(() => provider.TestAsync(access, Ct))).Trouble);
        else Assert.Equal(new(canDoMore, null), await provider.TestAsync(access, Ct));
        Assert.Equal(["me"], bank.Paths);
    }

    [Fact]
    public async Task Banks_have_their_accounts_and_the_day_the_approval_ends()
    {
        var bank = new InventedRedbark(r => r.RequestUri!.AbsolutePath.EndsWith("/connections", StringComparison.Ordinal)
            ? Page(string.Join(',', Connection("conn_1"), Connection("conn_2", "expired"), Connection("conn_3", "revoked"), Connection("conn_4", category: "brokerage"), Connection("conn_5", "pending", "null")))
            : Page(string.Join(',', AccountOf("conn_1", "acct_1"), AccountOf("conn_1", "acct_2", "loan", "Example Home Loan"), AccountOf("conn_1", "acct_3", "credit-card", "Example Card"), AccountOf("conn_1", "acct_4", status: "syncing"),
                AccountOf("conn_1", "acct_5", status: "unavailable"), AccountOf("conn_1", "acct_6", currency: "usd"), AccountOf("conn_2", "acct_7"), AccountOf("conn_4", "acct_8", category: "brokerage"))));
        var (provider, access) = With(bank);
        var banks = await provider.ListBanksAsync(access, Ct);

        Assert.Equal([("conn_1", null), ("conn_2", FeedTrouble.ApprovalNeeded), ("conn_5", FeedTrouble.TryLater)], banks.Select(b => (b.Id, b.Trouble)));
        Assert.Equal(("Example Bank", new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero)), (banks[0].Name, banks[0].ApprovedUntil));
        Assert.Equal([("acct_1", null, true), ("acct_2", AccountKind.Mortgage, true), ("acct_3", AccountKind.CreditCard, true), ("acct_6", null, false)],
            banks[0].Accounts.Select(a => (a.Ref.Account, a.About.Kind, a.IsOurCurrency)));
        Assert.All(banks[0].Accounts, a => Assert.Equal((null, "1234"), (a.About.Number, a.About.LastFour)));
        Assert.Empty(banks[1].Accounts);
    }

    [Theory]
    [InlineData("loan", "Example facility", AccountKind.OtherLoan)]
    [InlineData("loan", "Example car loan", AccountKind.CarLoan)]
    [InlineData("transaction", "Example facility", null)]
    public void A_loan_is_one_whatever_it_is_called(string type, string name, AccountKind? kind) => Assert.Equal(kind, RedbarkRows.KindOf(type, name));

    [Fact]
    public async Task Cents_are_whole_and_both_ways_of_saying_which_way_have_to_agree()
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", -4250), Row("t2", "2026-11-06", 100_00));
        Assert.Equal([(new DateOnly(2026, 11, 5), -4250L), (new DateOnly(2026, 11, 6), 100_00L)], read.Rows.Select(r => (r.Date, r.AmountCents)));
        Assert.DoesNotContain(read.Rows, r => r.IsDisputed);
        Assert.Contains((await ReadAsync(Row("t1", "2026-11-05", 4250, direction: "debit"))).Rows, r => r.IsDisputed);
        Assert.Contains((await ReadAsync(Row("t1", "2026-11-05", -4250, direction: "credit"))).Rows, r => r.IsDisputed);
    }

    [Fact]
    public async Task What_is_not_as_documented_is_counted_and_never_guessed_at()
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", -500, currency: "usd"), Row("t2", "2026-11-05", -500, direction: "sideways"), Row("t3", "2026-11-05", -500, status: "held"), Row("t4", "2026-11-05T01:00:00Z", -500),
            Row("", "2026-11-05", -500), Row("t6", "2026-11-05", -500, status: "pending"));
        Assert.Empty(read.Rows);
        Assert.Equal(5, read.Unreadable);
    }

    [Fact]
    public async Task Pages_go_on_to_the_end_and_only_at_redbark()
    {
        var bank = new InventedRedbark(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)["page"] switch
        {
            null => Page(Row("t2", "2026-11-06", -600), "https://api.redbark.com/v2/transactions?page=two"),
            _ => Page(Row("t1", "2026-11-05", -500)),
        });
        Assert.Equal(2, (await ReadAsync(bank)).Rows.Count);
        Assert.Equal("transactions?page=two", bank.Paths.Last());

        foreach (var next in new[]
        {
            "http://api.redbark.com/v2/transactions?page=2", "https://api.redbark.com.example.com/v2/transactions?page=2", "https://example.com/v2/transactions?page=2", "https://api.redbark.com:444/v2/transactions?page=2",
            "https://a@api.redbark.com/v2/transactions?page=2", "https://api.redbark.com/v2/me", "//example.com/v2/transactions",
        })
        {
            var other = new InventedRedbark(_ => Page(Row("t1", "2026-11-05", -500), next));
            Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => ReadAsync(other))).Trouble);
            Assert.Single(other.Asked);
        }
    }

    [Fact]
    public async Task Pages_that_never_end_are_not_understood()
    {
        var bank = new InventedRedbark(_ => Page(Row("t1", "2026-11-05", -500), "https://api.redbark.com/v2/transactions?page=same"));
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => ReadAsync(bank))).Trouble);
        Assert.Equal(2, bank.Asked.Count);
    }

    [Fact]
    public async Task More_banks_accounts_or_payments_than_there_could_be_are_not_understood()
    {
        async Task Refused(Func<HttpRequestMessage, HttpResponseMessage> says)
        {
            var (provider, access) = With(new(says));
            Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => provider.ListBanksAsync(access, Ct))).Trouble);
        }

        await Refused(_ => Page(string.Join(',', Enumerable.Range(0, 101).Select(i => Connection($"conn_{i}")))));
        await Refused(r => Page(r.RequestUri!.AbsolutePath.EndsWith("/connections", StringComparison.Ordinal) ? Connection("conn_1") : string.Join(',', Enumerable.Range(0, 1_001).Select(i => AccountOf("conn_1", $"acct_{i}")))));
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => ReadAsync([.. Enumerable.Range(0, 20_001).Select(i => Row($"t{i}", "2026-11-05", -500))]))).Trouble);
    }

    [Fact]
    public async Task Too_many_are_asked_for_in_fewer_days_and_nothing_is_cut_off()
    {
        var bank = new InventedRedbark(r =>
        {
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            var (from, to) = (DateOnly.Parse(query["from"]!, null), DateOnly.Parse(query["to"]!, null));
            var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList();
            return Page(string.Join(',', days.Select(d => Row($"t{d:dd}", $"{d:yyyy-MM-dd}", -500))), isTruncated: days.Count > 10);
        });
        var read = await ReadAsync(bank);
        Assert.Equal((30, true), (read.Rows.Select(r => r.Date).Distinct().Count(), read.IsWhole));
        Assert.True(bank.Asked.Count > 3);
    }

    [Theory]
    [InlineData(400, "parameter_invalid", FeedTrouble.NotUnderstood)]
    [InlineData(400, "not_supported", FeedTrouble.NotSupported)]
    [InlineData(400, "transaction_search_incomplete", FeedTrouble.NotSupported)]
    [InlineData(401, "example", FeedTrouble.KeyRefused)]
    [InlineData(403, "insufficient_scope", FeedTrouble.KeyTooWeak)]
    [InlineData(404, "account_unavailable", FeedTrouble.AccountGone)]
    [InlineData(424, "example", FeedTrouble.TryLater)]
    [InlineData(500, "example", FeedTrouble.TryLater)]
    [InlineData(503, "example", FeedTrouble.TryLater)]
    [InlineData(302, "example", FeedTrouble.NotUnderstood)]
    public async Task Each_refusal_means_one_thing_and_says_nothing_of_what_was_in_it(int status, string code, FeedTrouble trouble)
    {
        var refused = await RefusedAsync(() => Refused(status, code));
        Assert.Equal(trouble, refused.Trouble);
        Assert.DoesNotContain("123456789", refused.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Alex", refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_limit_is_waited_for()
    {
        var times = 0;
        var bank = new InventedRedbark(_ => ++times == 1 ? Refused(429, retryAfter: 20) : Page(Row("t1", "2026-11-05", -500)));
        Assert.Single((await ReadAsync(bank)).Rows);
        Assert.Equal(FeedTrouble.TryLater, (await RefusedAsync(() => Refused(429, retryAfter: 7200))).Trouble);
    }

    [Fact]
    public async Task Balances_are_asked_for_at_once_and_have_their_time_or_none()
    {
        var bank = new InventedRedbark(_ => Page("""
            {"object":"balance","account":"acct_1","current":{"amount":-4120000,"currency":"aud"},"observed_at":"2026-11-30T05:00:00.000Z","freshness":"fresh"},
            {"object":"balance","account":"acct_2","current":{"amount":500,"currency":"aud"},"observed_at":null,"freshness":"stored"},
            {"object":"balance","account":"acct_3","current":null,"observed_at":null,"freshness":"unavailable","retry_after_seconds":60},
            {"object":"balance","account":"acct_4","current":{"amount":500,"currency":"usd"},"observed_at":null,"freshness":"stored"}
            """));
        var (provider, access) = With(bank);
        FeedAccountRef At(int i) => new("conn_1", $"acct_{i}");
        var balances = await provider.BalancesAsync(access, [At(1), At(2), At(3), At(4)], Ct);

        Assert.Equal(["balances?account=acct_1&account=acct_2&account=acct_3&account=acct_4"], bank.Paths);
        Assert.Equal(2, balances.Count);
        Assert.Equal(new(-41_200_00, new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero)), balances[At(1)]);
        Assert.Equal(new(500, null), balances[At(2)]);
    }

    [Fact]
    public async Task One_account_that_is_gone_doesnt_take_the_other_balances_along()
    {
        var bank = new InventedRedbark(r => r.RequestUri!.Query.Contains("acct_gone", StringComparison.Ordinal) ? Refused(404)
            : Page("""{"object":"balance","account":"acct_1","current":{"amount":500,"currency":"aud"},"observed_at":null,"freshness":"stored"}"""));
        var (provider, access) = With(bank);
        Assert.Equal([new FeedAccountRef("conn_1", "acct_1")], (await provider.BalancesAsync(access, [new("conn_1", "acct_1"), new("conn_1", "acct_gone")], Ct)).Keys);
    }

    [Fact]
    public void A_key_is_looked_at_before_it_is_sent_anywhere_and_isnt_quoted()
    {
        var (provider, _) = With(new(_ => throw new InvalidOperationException()));
        foreach (var key in new[] { "", "rbk_live_", "bsk_0123456789abcdef", "rbk_live_0123 456789", "rbk_live_0123456789\nX: y" })
        {
            var wrong = Assert.Single(provider.Wrong(new Dictionary<string, string> { ["api_key"] = key }));
            if (key.Length > 0) Assert.DoesNotContain(key[^3..] + ".", wrong.Value, StringComparison.Ordinal);
        }

        Assert.Empty(provider.Wrong(new Dictionary<string, string> { ["api_key"] = InventedRedbark.Key }));
    }
}
