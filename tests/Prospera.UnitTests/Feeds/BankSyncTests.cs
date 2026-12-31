using System.Net;
using System.Web;
using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Feeds.Providers.BankSync;
using static Prospera.UnitTests.Feeds.InventedBankSync;

namespace Prospera.UnitTests.Feeds;

/// <summary>What each documented answer of BankSync's becomes, and that whatever isn't documented is never guessed at.</summary>
public sealed class BankSyncTests
{
    private const string Key = "bsk_invented_0123456789";
    private static readonly FeedAccountRef Account = new("bank_1", "acc_1");
    private static readonly DateOnly From = new(2026, 11, 1), To = new(2026, 11, 30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly CountedPace pace = new();

    private FeedAccess Access => new(new Dictionary<string, string> { ["api_key"] = Key }, pace);

    private static BankSyncProvider Provider(InventedBankSync bank) => new(bank, TimeProvider.System);

    private async Task<FeedRead> ReadAsync(params string[] rows) => await Provider(new(_ => Page(string.Join(',', rows)))).ReadAsync(Access, Account, From, To, Ct);

    private Task<FeedException> RefusedAsync(HttpResponseMessage answer) => RefusedEachAsync(() => answer);

    private async Task<FeedException> RefusedEachAsync(Func<HttpResponseMessage> answer) =>
        await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => answer())).ReadAsync(Access, Account, From, To, Ct));

    [Theory]
    [InlineData("-84.2", -84_20)]
    [InlineData("84.20", 84_20)]
    [InlineData("0.1", 10)]
    [InlineData("0.29", 29)]
    [InlineData("-1234567.89", -1_234_567_89)]
    [InlineData("84.19999999999999", 84_20)]
    [InlineData("1e2", 100_00)]
    [InlineData("0", 0)]
    public async Task An_amount_is_read_to_the_cent(string amount, long cents)
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", amount));

        Assert.Equal(cents, Assert.Single(read.Rows).AmountCents);
        Assert.Equal(0, read.Unreadable);
    }

    [Fact]
    public async Task How_many_payments_came_with_a_category_is_logged_and_nothing_of_what_they_were()
    {
        const string Known = "\"pending\":false,\"currency\":\"AUD\"";
        var heard = new Heard();
        var bank = new InventedBankSync(_ => Page(string.Join(',', Row("t1", "2026-11-05", "-1", more: Known + ",\"category\":\"ZQFOOD\""), Row("t2", "2026-11-05", "-2", more: Known + ",\"category\":\"ZQFOOD\""),
            Row("t3", "2026-11-06", "-3", more: Known + ",\"category\":\"ZQFUEL\""), Row("t4", "2026-11-06", "-4", more: Known + ",\"category\":null"),
            Row("t5", "2026-11-06", "-5", more: Known + ",\"category\":[\"ZQOTHER\"]"), Row("t6", "2026-11-06", "-6"),
            Row("t7", "2026-11-06", "-7", more: Known + ",\"category\":{\"name\":\"ZQOBJECT\"}"), Row("t8", "2026-11-06", "-8", more: Known + ",\"category\":\" \""))));

        var read = await new BankSyncProvider(bank, TimeProvider.System, heard).ReadAsync(Access, Account, From, To, Ct);

        Assert.Equal(8, read.Rows.Count);
        Assert.Equal(["ZQFOOD", "ZQFOOD", "ZQFUEL", null, null, null, null, null], read.Rows.OrderByDescending(r => r.AmountCents).Select(r => r.Category));
        Assert.Equal(["BankSync gave 8 payments, 3 of them in one of 2 categories of its own, and 2 with a category that isn't a word."], heard.Said);
    }

    [Fact]
    public async Task A_payment_on_two_pages_is_one_whatever_kind_each_page_says_it_is()
    {
        const string Known = "\"pending\":false,\"currency\":\"AUD\"";
        var read = await ReadAsync(Row("t1", "2026-11-05", "-1", more: Known + ",\"category\":\"ZQFOOD\""), Row("t1", "2026-11-05", "-1", more: Known + ",\"category\":\"ZQFUEL\""));
        Assert.Single(read.Rows);
    }

    private sealed class Heard : Microsoft.Extensions.Logging.ILogger<BankSyncProvider>
    {
        public List<string> Said { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Add(formatter(state, exception));
    }

    [Theory]
    [InlineData("84.205")]
    [InlineData("\"84.20\"")]
    [InlineData("null")]
    [InlineData("1e300")]
    [InlineData("99999999999999999")]
    public async Task An_amount_that_is_not_whole_cents_is_not_read(string amount)
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", amount), Row("t2", "2026-11-06", "-5"));

        Assert.Equal(-5_00, Assert.Single(read.Rows).AmountCents);
        Assert.Equal(1, read.Unreadable);
    }

    [Theory]
    [InlineData("2026-11-05T14:00:00Z")]
    [InlineData("2026-11-05T00:00:00+10:00")]
    [InlineData("05/11/2026")]
    [InlineData("2026-02-30")]
    [InlineData("")]
    public async Task A_date_is_the_banks_own_day_or_is_not_read(string date)
    {
        Assert.Equal(new(2026, 11, 5), Assert.Single((await ReadAsync(Row("t1", "2026-11-05", "-5"))).Rows).Date);

        var read = await ReadAsync(Row("t1", date, "-5"));

        Assert.Empty(read.Rows);
        Assert.Equal(1, read.Unreadable);
    }

    [Fact]
    public async Task Only_what_says_that_it_is_settled_is_given()
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", "-5", more: "\"pending\":true"), Row("t2", "2026-11-05", "-6", more: "\"pending\":false"), Row("t3", "2026-11-05", "-7", more: "\"type\":\"purchase\""), Row("", "2026-11-05", "-8"));

        Assert.Equal(-6_00, Assert.Single(read.Rows).AmountCents);
        Assert.Equal(2, read.Unreadable);
    }

    [Fact]
    public async Task What_is_on_its_way_is_given_apart_and_changes_nothing_of_what_is_settled()
    {
        string[] settled = [Row("t2", "2026-11-05", "-6", more: "\"pending\":false"), Row("t3", "2026-11-05", "-7", more: "\"type\":\"purchase\"")];
        var without = await ReadAsync(settled);
        var read = await ReadAsync([.. settled, Row("t1", "2026-11-05", "-5", "EXAMPLE CAFE", "\"pending\":true"), Row("t2", "2026-11-05", "-6", more: "\"pending\":true"), Row("t1", "2026-11-06", "-5.50", "EXAMPLE CAFE", "\"pending\":true")]);

        Assert.Equal((without.Rows, without.From, without.To, without.IsWhole, without.Unread!.AsEnumerable()), (read.Rows, read.From, read.To, read.IsWhole, read.Unread!), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item5.SequenceEqual(b.Item5) && (a.Item2, a.Item3, a.Item4) == (b.Item2, b.Item3, b.Item4));
        // One of them is settled on another page, and the last word on an id holds.
        Assert.Equal(new(FeedIds.Of("banksync", "t1"), new(2026, 11, 6), -5_50, "EXAMPLE CAFE"), Assert.Single(read.Pending!.Rows));
        Assert.True(read.Pending.IsWhole);
        Assert.Equal((0, true), (without.Pending!.Rows.Count, without.Pending.IsWhole));
    }

    [Theory]
    [InlineData("-5", "\"pending\":true,\"currency\":\"USD\"")]
    [InlineData("\"five\"", "\"pending\":true")]
    [InlineData("5", "\"pending\":true,\"creditAmount\":0,\"debitAmount\":5")]
    public async Task One_on_its_way_that_cannot_be_read_makes_that_list_less_than_whole_and_nothing_else(string amount, string more)
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", amount, more: more), Row("t2", "2026-11-05", "-6"));

        Assert.Equal((false, true, 0, 1), (read.Pending!.IsWhole, read.IsWhole, read.Unreadable, read.Rows.Count));
    }

    [Fact]
    public async Task Another_currency_is_not_read_as_dollars()
    {
        var read = await ReadAsync(Row("t1", "2026-11-05", "-5", more: "\"pending\":false,\"currency\":\"USD\""));

        Assert.Empty(read.Rows);
        Assert.Equal(1, read.Unreadable);
    }

    [Fact]
    public async Task The_words_are_the_banks_own_without_account_numbers()
    {
        var read = await ReadAsync(
            Row("t1", "2026-11-05", "-5", "Example Shop", "\"pending\":false,\"originalDescription\":\"EXAMPLE SHOP 0423 SYDNEY\""),
            Row("t2", "2026-11-05", "-5", "TRANSFER TO 123456789", "\"pending\":false,\"originalDescription\":\" \""));

        Assert.Equal(["EXAMPLE SHOP 0423 SYDNEY", "TRANSFER TO 6789"], read.Rows.Select(r => r.Description));
    }

    [Theory]
    [InlineData("-5", "0", "5", false)]
    [InlineData("5", "5", "0", false)]
    [InlineData("5", "0", "5", true)]
    [InlineData("-5", "5", "0", true)]
    [InlineData("-5", "0", "-5", false)]
    public async Task A_row_that_says_two_things_about_its_way_is_noticed(string amount, string credit, string debit, bool disputed) =>
        Assert.Equal(disputed, (await ReadAsync(Row("t1", "2026-11-05", amount, more: $"\"pending\":false,\"creditAmount\":{credit},\"debitAmount\":{debit}"))).Rows.Any(r => r.IsDisputed));

    [Fact]
    public async Task An_id_is_kept_as_a_print_and_is_the_same_each_time()
    {
        var rows = (await ReadAsync(Row("062-000 12345678/1", "2026-11-05", "-5"))).Rows.Concat((await ReadAsync(Row("062-000 12345678/1", "2026-11-05", "-5"))).Rows).ToList();

        Assert.Equal(rows[0].Id, rows[1].Id);
        Assert.StartsWith("banksync:", rows[0].Id, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678", rows[0].Id, StringComparison.Ordinal);
        Assert.True(rows[0].Id.Length <= FeedIds.Max);
    }

    [Fact]
    public async Task All_the_pages_are_read_with_both_dates_each_time()
    {
        var bank = new InventedBankSync(r => HttpUtility.ParseQueryString(r.RequestUri!.Query)["cursor"] switch
        {
            null => Page(Row("t1", "2026-11-05", "-1"), "\"count\":1,\"hasMore\":true,\"cursor\":\"a b\""),
            "a b" => Page(Row("t1", "2026-11-05", "-1") + "," + Row("t2", "2026-11-06", "-2"), "\"count\":1,\"hasMore\":true,\"cursor\":\"c\""),
            _ => Page(Row("t3", "2026-11-07", "-3"), "\"count\":1,\"hasMore\":false,\"cursor\":null"),
        });

        var read = await Provider(bank).ReadAsync(Access, Account, From, To, Ct);

        // The one that both pages have is there once.
        Assert.Equal([-1_00L, -2_00, -3_00], read.Rows.Select(r => r.AmountCents));
        Assert.True(read.IsWhole);
        Assert.Equal(["banks/bank_1/accounts/acc_1/transactions?from=2026-11-01&to=2026-11-30", "banks/bank_1/accounts/acc_1/transactions?from=2026-11-01&to=2026-11-30&cursor=a%20b",
            "banks/bank_1/accounts/acc_1/transactions?from=2026-11-01&to=2026-11-30&cursor=c"], bank.Paths);
        Assert.Equal(3, pace.Turns);
    }

    [Theory]
    [InlineData("\"count\":1,\"hasMore\":true")]
    [InlineData("\"count\":1,\"hasMore\":true,\"cursor\":\"same\"")]
    public async Task More_without_saying_where_is_not_taken_for_the_end(string meta) =>
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => Page(Row("t1", "2026-11-05", "-1"), meta))).ReadAsync(Access, Account, From, To, Ct))).Trouble);

    [Fact]
    public async Task Pages_that_changed_are_read_again_from_the_first_once()
    {
        var asked = 0;
        var once = new InventedBankSync(_ => ++asked switch
        {
            1 => Page(Row("t1", "2026-11-05", "-1"), "\"count\":1,\"hasMore\":true,\"cursor\":\"a\""),
            2 => Refusal(409, "\"recovery\":{\"action\":\"restart_pagination\"}"),
            _ => Page(Row("t2", "2026-11-05", "-2")),
        });

        Assert.Equal(-2_00, Assert.Single((await Provider(once).ReadAsync(Access, Account, From, To, Ct)).Rows).AmountCents);
        Assert.Equal(FeedTrouble.TryLater, (await RefusedEachAsync(() => Refusal(409))).Trouble);
    }

    [Fact]
    public async Task Too_many_for_one_request_is_asked_for_in_halves()
    {
        var bank = new InventedBankSync(r =>
        {
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            var (from, to) = (DateOnly.Parse(query["from"]!, null), DateOnly.Parse(query["to"]!, null));
            // Each half also has the one that was made as the day turned, as a company that goes by the clock elsewhere would have it.
            return to.DayNumber - from.DayNumber > 15 ? Refusal(400, "\"code\":\"transaction_range_too_large\"") : Page(Row("t" + from.Day, query["from"]!, "-1") + "," + Row("edge", "2026-11-16", "-9"));
        });

        var read = await Provider(bank).ReadAsync(Access, Account, From, To, Ct);

        Assert.Equal([1, 16, 16], read.Rows.Select(r => r.Date.Day).Order());
        Assert.Equal((From, To, true), (read.From, read.To, read.IsWhole));
        Assert.Equal(FeedTrouble.NotSupported, (await RefusedEachAsync(() => Refusal(400, "\"code\":\"transaction_range_too_large\""))).Trouble);
    }

    [Fact]
    public async Task An_answer_that_is_not_all_says_so()
    {
        Assert.False((await Provider(new(_ => Page("", "\"count\":0,\"partial\":true"))).ReadAsync(Access, Account, From, To, Ct)).IsWhole);

        var later = await Provider(new(_ => Page("", "\"count\":0,\"from\":\"2026-11-10\",\"to\":\"2026-11-28\""))).ReadAsync(Access, Account, From, To, Ct);

        Assert.Equal((new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 28)), (later.From, later.To));
    }

    [Theory]
    [InlineData("PERS_LOANS", "Example facility", AccountKind.OtherLoan)]
    [InlineData("PERS_LOANS", "Example car loan", AccountKind.CarLoan)]
    [InlineData("RESIDENTIAL_MORTGAGES", "Example facility", AccountKind.Mortgage)]
    [InlineData("TRANS_AND_SAVINGS_ACCOUNTS", "Example facility", null)]
    [InlineData(null, "Example Visa", AccountKind.CreditCard)]
    public void A_loan_is_one_whatever_it_is_called(string? type, string name, AccountKind? kind) => Assert.Equal(kind, BankSyncRows.KindOf(type, name));

    [Fact]
    public async Task What_was_changed_or_taken_away_since_is_followed()
    {
        var read = await Provider(new(_ => Page(string.Join(',', Row("t1", "2026-11-05", "-1"), Row("t2", "2026-11-05", "-2"), Row("t3", "2026-11-05", "-3")),
            more: $",\"modified\":[{Row("t2", "2026-11-06", "-2.50")}],\"removed\":[\"t3\"]"))).ReadAsync(Access, Account, From, To, Ct);

        Assert.Equal([(5, -1_00L), (6, -2_50)], read.Rows.Select(r => (r.Date.Day, r.AmountCents)));
    }

    /// <summary>However it gives them: also as changed, one id after the other or the same one each time, and as taken away.</summary>
    [Theory]
    [InlineData("modified")]
    [InlineData("the same modified")]
    [InlineData("removed")]
    public async Task An_answer_with_no_end_is_not_taken_in(string kind)
    {
        var many = kind switch
        {
            "removed" => $",\"removed\":[{string.Join(',', Enumerable.Range(0, 20_001).Select(i => $"\"t{i}\""))}]",
            "modified" => $",\"modified\":[{string.Join(',', Enumerable.Range(0, 20_001).Select(i => Row($"t{i}", "2026-11-05", "-1")))}]",
            _ => $",\"modified\":[{string.Join(',', Enumerable.Range(0, 20_001).Select(i => Row("t1", "2026-11-05", $"-{i}")))}]",
        };
        var refused = await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => Page("", more: many))).ReadAsync(Access, Account, From, To, Ct));
        Assert.Equal(FeedTrouble.NotUnderstood, refused.Trouble);
    }

    [Theory]
    [InlineData(400, "", FeedTrouble.NotUnderstood)]
    [InlineData(401, "", FeedTrouble.KeyRefused)]
    [InlineData(403, "", FeedTrouble.KeyTooWeak)]
    [InlineData(404, "", FeedTrouble.AccountGone)]
    [InlineData(409, "\"code\":\"reauth_required\"", FeedTrouble.ApprovalNeeded)]
    [InlineData(503, "\"recovery\":{\"action\":\"reconnect\"}", FeedTrouble.ApprovalNeeded)]
    [InlineData(423, "", FeedTrouble.ApprovalNeeded)]
    [InlineData(425, "", FeedTrouble.TryLater)]
    [InlineData(500, "", FeedTrouble.TryLater)]
    [InlineData(501, "", FeedTrouble.NotSupported)]
    [InlineData(502, "", FeedTrouble.TryLater)]
    [InlineData(503, "", FeedTrouble.TryLater)]
    [InlineData(302, "", FeedTrouble.NotUnderstood)]
    [InlineData(204, "", FeedTrouble.NotUnderstood)]
    public async Task Each_refusal_is_one_of_our_kinds_and_repeats_nothing(int status, string more, FeedTrouble trouble)
    {
        var refused = await RefusedAsync(Refusal(status, more));

        Assert.Equal(trouble, refused.Trouble);
        Assert.Null(refused.InnerException);
        foreach (var secret in (string[])["123456789", "Alex", Key, "bank_1", "acc_1"]) Assert.DoesNotContain(secret, refused.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>", 502, FeedTrouble.TryLater)]
    [InlineData("<html>Welcome</html>", 200, FeedTrouble.NotUnderstood)]
    [InlineData("{\"success\":false}", 200, FeedTrouble.NotUnderstood)]
    [InlineData("{\"success\":true}", 200, FeedTrouble.NotUnderstood)]
    [InlineData("{\"success\":true,\"data\":{}}", 200, FeedTrouble.NotUnderstood)]
    [InlineData("[]", 200, FeedTrouble.NotUnderstood)]
    public async Task An_answer_that_is_not_as_documented_is_not_used(string body, int status, FeedTrouble trouble) =>
        Assert.Equal(trouble, (await RefusedAsync(Json(body, (HttpStatusCode)status))).Trouble);

    [Fact]
    public async Task After_a_limit_the_same_page_is_asked_for_again()
    {
        var asked = 0;
        var bank = new InventedBankSync(_ => ++asked == 1 ? Refusal(429, retryAfter: 40) : Page(Row("t1", "2026-11-05", "-1")));

        Assert.Single((await Provider(bank).ReadAsync(Access, Account, From, To, Ct)).Rows);

        Assert.Equal([TimeSpan.FromSeconds(40)], pace.Holds);
        Assert.Equal((2, 2), (asked, pace.Turns));
    }

    [Theory]
    [InlineData(3600, 3600, 1)]
    [InlineData(null, 60, 3)]
    [InlineData(99999999, 86400, 1)]
    public async Task A_limit_that_lasts_is_left_for_later(int? said, int held, int tries)
    {
        var asked = 0;
        var refused = await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => { asked++; return Refusal(429, retryAfter: said); })).ReadAsync(Access, Account, From, To, Ct));

        Assert.Equal((FeedTrouble.TryLater, TimeSpan.FromSeconds(held)), (refused.Trouble, refused.After));
        Assert.Equal(tries, asked);
        Assert.All(pace.Holds, h => Assert.Equal(TimeSpan.FromSeconds(held), h));
    }

    [Fact]
    public async Task What_goes_wrong_on_the_way_is_tried_later()
    {
        async Task<FeedTrouble> With(Exception failure) =>
            (await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => throw failure)).ReadAsync(Access, Account, From, To, Ct))).Trouble;

        Assert.Equal(FeedTrouble.TryLater, await With(new HttpRequestException("no route")));
        Assert.Equal(FeedTrouble.TryLater, await With(new TaskCanceledException("too long")));
        Assert.Equal(FeedTrouble.NotUnderstood, await With(new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded)));
    }

    [Fact]
    public async Task An_answer_without_end_is_cut_off() =>
        Assert.Equal(FeedTrouble.NotUnderstood, (await RefusedAsync(new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[BankSyncClient.MostBytes + 1]) })).Trouble);

    [Theory]
    [InlineData("https://app.banksync.io/reconnect/abc", true)]
    [InlineData("https://banksync.io/x", true)]
    [InlineData("http://app.banksync.io/reconnect", false)]
    [InlineData("https://banksync.io.example/reconnect", false)]
    [InlineData("https://notbanksync.io/reconnect", false)]
    [InlineData("https://app.banksync.io@example.test/", false)]
    [InlineData("https://someone@app.banksync.io/", false)]
    [InlineData("https://app.banksync.io:8443/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/reconnect", false)]
    public async Task Only_an_address_of_their_own_becomes_a_link(string address, bool isLink)
    {
        var refused = await RefusedAsync(Refusal(409, $"\"code\":\"reauth_required\",\"reconnectUrl\":\"{address}\""));

        Assert.Equal(isLink ? address : null, refused.FixAt?.OriginalString);
    }

    [Fact]
    public async Task The_key_goes_in_its_header_to_the_one_address_and_nowhere_else()
    {
        var bank = new InventedBankSync(_ => Page(""));
        await Provider(bank).ReadAsync(Access, Account, From, To, Ct);

        var asked = Assert.Single(bank.Asked);
        Assert.Equal((HttpMethod.Get, "https", "api.banksync.io"), (asked.Method, asked.RequestUri!.Scheme, asked.RequestUri.Host));
        Assert.Equal([Key], asked.Headers.GetValues("X-API-Key"));
        Assert.DoesNotContain(Key, asked.RequestUri.ToString(), StringComparison.Ordinal);
        using var handler = BankSyncClient.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.ActivityHeadersPropagator);
        Assert.NotNull(handler.ConnectCallback);
        Assert.DoesNotContain(Key, Access.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bsk_invented_0123456789", true)]
    [InlineData("bsk_invented 0123456789", false)]
    [InlineData("bsk_invented_0123456789\n", false)]
    [InlineData("sk_invented_0123456789", false)]
    [InlineData("", false)]
    public void A_key_is_looked_at_before_it_is_sent(string key, bool good)
    {
        var wrong = Provider(new(_ => throw new InvalidOperationException())).Wrong(new Dictionary<string, string> { ["api_key"] = key });

        Assert.Equal(good, wrong.Count == 0);
        if (key.Length > 0) Assert.DoesNotContain(wrong.Values, w => w.Contains(key, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"banks:read\"", "standard", null, false)]
    [InlineData("\"banks:read\",\"feeds:write\"", "standard", null, true)]
    [InlineData("\"feeds:read\"", "standard", FeedTrouble.KeyTooWeak, false)]
    [InlineData("\"banks:read\"", "starter", FeedTrouble.KeyTooWeak, false)]
    public async Task A_key_is_tested_for_reading_and_no_more(string scopes, string plan, FeedTrouble? trouble, bool more)
    {
        var bank = new InventedBankSync(_ => Json($$"""{"success":true,"data":{"workspaceId":"w1","scopes":[{{scopes}}],"planTier":"{{plan}}" } }"""));
        if (trouble is { } refused)
        {
            Assert.Equal(refused, (await Assert.ThrowsAsync<FeedException>(() => Provider(bank).TestAsync(Access, Ct))).Trouble);
            return;
        }

        Assert.Equal(new FeedCheck(more, "w1"), await Provider(bank).TestAsync(Access, Ct));
        Assert.Equal(["whoami"], bank.Paths);
    }

    private static string BankOf(int number) => $$"""{"id":"bank_{{number}}","name":"Example {{number}}"}""";

    [Fact]
    public async Task A_limit_with_a_time_ends_the_list_and_says_when()
    {
        var bank = new InventedBankSync(r => r.RequestUri!.AbsolutePath.EndsWith("/banks", StringComparison.Ordinal) ? Page(BankOf(1) + "," + BankOf(2)) : Refusal(429, retryAfter: 86_400));
        var later = await Assert.ThrowsAsync<FeedException>(() => Provider(bank).ListBanksAsync(Access, Ct));

        Assert.Equal((FeedTrouble.TryLater, TimeSpan.FromDays(1)), (later.Trouble, later.After));
        Assert.Equal(2, bank.Asked.Count);
    }

    [Fact]
    public async Task More_banks_or_accounts_than_there_could_be_are_not_understood()
    {
        var banks = new InventedBankSync(_ => Page(string.Join(',', Enumerable.Range(0, 101).Select(BankOf))));
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => Provider(banks).ListBanksAsync(Access, Ct))).Trouble);
        Assert.Single(banks.Asked);

        var accounts = new InventedBankSync(r => Page(r.RequestUri!.AbsolutePath.EndsWith("/banks", StringComparison.Ordinal)
            ? BankOf(1) + "," + BankOf(2) : string.Join(',', Enumerable.Range(0, 600).Select(i => $$"""{"id":"acc_{{i}}","name":"Example"}"""))));
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => Provider(accounts).ListBanksAsync(Access, Ct))).Trouble);
    }

    [Fact]
    public async Task More_payments_than_there_could_be_are_not_understood_read_or_not()
    {
        foreach (var amount in (string[])["-5", "null"])
        {
            var rows = Enumerable.Range(0, 20_001).Select(i => Row($"t{i}", "2026-11-05", amount)).ToArray();
            Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => ReadAsync(rows))).Trouble);
        }
    }

    [Fact]
    public async Task Days_are_not_halved_for_ever()
    {
        var bank = new InventedBankSync(r =>
        {
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            return query["from"] == query["to"] ? Page("") : Refusal(400, "\"code\":\"transaction_range_too_large\"");
        });
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => Provider(bank).ReadAsync(Access, Account, From.AddDays(-700), To, Ct))).Trouble);
        Assert.True(bank.Asked.Count < 200);
    }

    [Fact]
    public async Task One_that_cant_be_read_is_known_again_the_next_day_and_another_isnt_taken_for_it()
    {
        async Task<string> Print(string id, string words) => Assert.Single((await ReadAsync(Row(id, "2026-11-05", "null", words))).Unread!);
        var (one, again, other) = (await Print("t1", "GROCER"), await Print("t1", "GROCER PTY"), await Print("t2", "GROCER"));

        Assert.Equal((true, false), (one == again, one == other));
        Assert.NotEqual(await Print("", "GROCER"), await Print("", "BAKER"));
        Assert.DoesNotContain("GROCER", one, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_bank_that_has_to_be_approved_again_hides_none_of_the_others()
    {
        var bank = new InventedBankSync(r => r.RequestUri!.AbsolutePath switch
        {
            "/v1/banks" => Json("""{"success":true,"data":[{"id":"b1","name":"Example Bank"},{"id":"b2","name":"Other Bank"}]}"""),
            "/v1/banks/b1/accounts" => Refusal(409, "\"code\":\"reauth_required\",\"reconnectUrl\":\"https://app.banksync.io/r/1\""),
            _ => Json("""{"success":true,"data":[{"id":"a1","accountNumber":"xxxx4821","accountName":"Visa","accountType":"CRED_AND_CHRG_CARDS","currency":"AUD"},{"id":"a2","accountNumber":"123456789","accountName":"Travel","accountType":"other","currency":"USD"}]}"""),
        });

        var banks = await Provider(bank).ListBanksAsync(Access, Ct);

        Assert.Equal((FeedTrouble.ApprovalNeeded, "https://app.banksync.io/r/1"), (banks[0].Trouble, banks[0].FixAt?.ToString()));
        Assert.Null(banks[1].Trouble);
        Assert.Equal((new FeedAccountRef("b2", "a1"), "4821", (AccountKind?)AccountKind.CreditCard, true), (banks[1].Accounts[0].Ref, banks[1].Accounts[0].About.LastFour, banks[1].Accounts[0].About.Kind, banks[1].Accounts[0].IsOurCurrency));
        Assert.Equal(("6789", "123456789", false), (banks[1].Accounts[1].About.LastFour, banks[1].Accounts[1].About.Number, banks[1].Accounts[1].IsOurCurrency));
        Assert.DoesNotContain("123456789", banks[1].ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../../whoami")]
    [InlineData("..")]
    [InlineData("a?b=c")]
    [InlineData("")]
    public async Task An_id_that_could_lead_elsewhere_is_refused(string id) =>
        Assert.Equal(FeedTrouble.NotUnderstood, (await Assert.ThrowsAsync<FeedException>(() => Provider(new(_ => Json($$"""{"success":true,"data":[{"id":"{{id}}","name":"X"}]}"""))).ListBanksAsync(Access, Ct))).Trouble);

    [Fact]
    public async Task A_balance_is_given_with_when_it_is_from_and_left_out_when_nobody_says()
    {
        FeedAccountRef dated = new("b", "dated"), undated = new("b", "undated"), foreign = new("b", "foreign"), none = new("b", "none");
        var bank = new InventedBankSync(r => r.RequestUri!.AbsolutePath.Split('/')[^2] switch
        {
            "dated" => Json("""{"success":true,"data":{"amount":1204.1,"currency":"AUD","balanceAsOf":"2026-11-05T20:00:00Z"}}"""),
            "undated" => Json("""{"success":true,"data":{"amount":-10,"currency":"AUD","balanceAsOf":"2026-11-05"}}"""),
            "foreign" => Json("""{"success":true,"data":{"amount":5,"currency":"USD","balanceAsOf":null}}"""),
            _ => Refusal(501),
        });

        var balances = await Provider(bank).BalancesAsync(Access, [dated, undated, foreign, none], Ct);

        Assert.Equal(new Dictionary<FeedAccountRef, FeedBalance> { [dated] = new(1_204_10, new(2026, 11, 5, 20, 0, 0, TimeSpan.Zero)), [undated] = new(-10_00, null) }, balances);
    }
}
