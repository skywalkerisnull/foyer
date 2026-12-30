using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;

namespace Prospera.UnitTests.Feeds;

/// <summary>When somebody is told of a feed, and that everything that can go wrong has words.</summary>
public sealed class FeedTextTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(2, 5, false)] // seldom fetched
    [InlineData(9, 2, false)] // fetched often in two days
    public void A_difference_is_told_after_three_fetches_and_three_days(int fetches, int daysAgo, bool isTold) =>
        Assert.Equal(isTold, FeedText.IsOff(new() { OffCount = fetches, OffSince = Today.AddDays(-daysAgo).ToProto() }, Today));

    [Theory]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(-1, true)]
    public void An_approval_that_ends_is_told_two_weeks_before(int days, bool isTold) =>
        Assert.Equal(isTold, FeedText.EndsSoon(new() { ApprovedUntil = Today.AddDays(days).ToProto() }, Today));

    [Fact]
    public void Everything_that_can_be_wrong_is_said_and_names_nothing_but_the_company_and_the_bank()
    {
        foreach (var trouble in Enum.GetValues<BankFeedTrouble>().Where(t => t != BankFeedTrouble.Unspecified))
        {
            var feed = new BankFeed { Name = "Private name", ProviderName = "Example feeds", Trouble = trouble };
            var bank = new BankFeedBank { Name = "Example Bank", Trouble = trouble };
            foreach (var said in (string[])[FeedText.Of(feed), FeedText.Of(feed, bank)])
            {
                Assert.EndsWith(".", said, StringComparison.Ordinal);
                Assert.DoesNotContain("Private name", said, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>A sign is easily read over, so before anything is saved the page says in words which way the money went.</summary>
    [Fact]
    public async Task The_first_fetchs_page_says_a_few_payments_as_money_in_and_money_out()
    {
        var id = Guid.NewGuid().ToString();
        var account = new Account { Id = Guid.NewGuid().ToString(), Name = "Everyday", Kind = AccountKind.Transaction, Source = BalanceSource.Transactions, OpeningDate = Day(1) };
        var preview = new ImportPreview
        {
            Import = new() { Id = id, AccountId = account.Id, FileName = "Everyday Example", Format = ImportFileFormat.Feed, State = ImportState.Draft, Version = 1 }, Summary = new(), PlanToken = "plan",
            Counts = new() { NewRows = 7 },
            Fetch = new() { FeedAccountId = id, From = Day(1), To = Day(19), IsWhole = true, MayTurn = true, AmountsTurned = false, BalanceTurned = false, BankBalanceCents = 500_00, Reasons = { FetchReason.First } },
            Rows = { Row(1, 40_00, "Refund"), Row(2, 1_200_00, "Example Pay"), Row(3, 3_00, "Interest"), Row(4, -45_00, "Grocer 12"), Row(5, -9_50, "Cafe"), Row(6, 0, "Notice"), Row(7, -300_00, "Rent") },
        };

        var said = Said(await DrawAsync("feed-first-fetch"));
        foreach (var words in (string[])["$1,200.00 came in: Example Pay, 14 Dec 2026", "$40.00 came in: Refund", "$300.00 went out: Rent", "$45.00 went out: Grocer 12", "You have $500.00", "there is nothing to do here", "backwards"])
        {
            Assert.Contains(words, said, StringComparison.Ordinal);
        }

        foreach (var other in (string[])["Interest", "Cafe", "Notice"]) Assert.DoesNotContain(other, said, StringComparison.Ordinal);

        // Turned round, the same bank balance is a debt.
        preview.Fetch.BalanceTurned = true;
        Assert.Contains("You owe $500.00", Said(await DrawAsync("feed-first-fetch-turned")), StringComparison.Ordinal);

        // The same to the cent as here, but with nothing here that came before: the payments could still be backwards.
        preview.Fetch.BalanceTurned = false;
        preview.BalanceCheck = new() { AsOf = Day(14), BalanceAfterCents = 500_00 };
        Assert.Contains("came in", Said(await DrawAsync("feed-first-fetch-same-balance")), StringComparison.Ordinal);

        // With one that is here already as well, both are proved, and nobody is asked.
        preview.Rows[6].State = ImportRowState.AlreadyImported;
        var proved = await DrawAsync("feed-first-fetch-proved");
        Assert.Equal("", Said(proved));
        Assert.Contains("has just what the bank has", proved, StringComparison.Ordinal);

        // A cent out proves nothing.
        preview.BalanceCheck.BalanceAfterCents++;
        Assert.Contains("came in", Said(await DrawAsync("feed-first-fetch-cent-out")), StringComparison.Ordinal);

        // With payments here that were read by it, it can't be turned, and isn't asked.
        preview.Fetch.MayTurn = false;
        Assert.DoesNotContain("came in", await DrawAsync("feed-later-fetch"), StringComparison.Ordinal);

        Task<string> DrawAsync(string look) => PageDrawing.DrawAsync<ImportDraft>($"/prospera/import/{id}", look,
            new() { [$"imports/{id}/preview"] = preview, ["accounts"] = new ListAccountsResponse { Accounts = { account } }, ["people"] = new ListPeopleResponse() }, new() { ["Id"] = Guid.Parse(id) });
        static string Said(string html) => html.Split("<section class=\"panel\" aria-labelledby=\"way-round\">") is [_, var rest] ? rest.Split("</section>")[0] : "";
        static Google.Type.Date Day(int day) => new() { Year = 2026, Month = 12, Day = day };
        static ImportRow Row(int line, long cents, string words) => new() { Line = line, State = ImportRowState.New, Date = Day(14), AmountCents = cents, Description = words };
    }

    /// <summary>What the account opened with was worked back from a balance that had payments on their way in it. Nobody has to work out another, and nothing else is hidden by it.</summary>
    [Theory]
    [InlineData("", "Use the bank’s $500.00")]
    // A payment on its way: the very first difference, three fetches in two days, and two fetches in a week.
    [InlineData("first", "mostly settles this by itself")]
    [InlineData("two days", "mostly settles this by itself")]
    [InlineData("two fetches", "mostly settles this by itself")]
    // However long: a card nearly always has something on its way.
    [InlineData("moves", "changes from day to day")]
    [InlineData("moved since", "changes from day to day")]
    [InlineData("unread", "couldn’t be read")]
    [InlineData("statement", "The reconciliation finished for 30 Nov 2026 agrees")]
    [InlineData("waits", "")]
    public async Task An_opening_is_put_right_with_one_tap_only_when_nothing_else_says_what_is_out(string what, string says)
    {
        var (id, ours, found, values) = Differing();
        var feed = found.Account;
        if (what == "first") (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount) = (Of(Today), 1, Of(Today), 1);
        if (what == "two days") feed.OffSince = feed.SameSince = Of(Today.AddDays(-2));
        if (what == "two fetches") (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount) = (Of(Today.AddDays(-7)), 2, Of(Today.AddDays(-7)), 2);
        if (what == "moves") (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount) = (Of(Today.AddDays(-30)), 30, Of(Today.AddDays(-1)), 2);
        if (what == "moved since") (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount) = (Of(Today.AddDays(-30)), 30, null, 0);
        if (what == "unread") feed.HasUnread = true;
        if (what == "waits") feed.CanTakeBalance = false;
        // One that doesn't agree is no evidence.
        values.Values.Add(new RecordedValue { Date = new() { Year = 2026, Month = 11, Day = 30 }, Reconciled = true, AmountCents = 100_00, CalculatedCents = what == "statement" ? 100_00 : 80_00 });

        var page = await DrawAsync($"feed-differs-{what.Replace(' ', '-')}", id, ours, found, values);
        Assert.Contains(says, page, StringComparison.Ordinal);
        Assert.Contains("typed in before the bank has it", page, StringComparison.Ordinal);
        Assert.Equal(what.Length == 0, page.Contains("/take-balance", StringComparison.Ordinal));

        // A post made by hand gets no further.
        using var answers = new PageDrawing.Answers(Known(id, ours, found, values));
        using var http = new HttpClient(answers) { BaseAddress = new("http://localhost/") };
        var api = new ProsperaApiClient(http);
        Task TakeAsync(long bank) => FeedCorrection.TakeAsync(Guid.Parse(id), 7, bank, 480_00, api, new(new At(), new PageDrawing.Zones()), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<ApiStaleException>(() => TakeAsync(499_00));
        if (what.Length > 0)
        {
            await Assert.ThrowsAsync<ApiPreconditionException>(() => TakeAsync(500_00));
            Assert.Empty(answers.Sent);
            return;
        }

        await TakeAsync(500_00);
        Assert.Contains("\"openingBalanceCents\": \"50000\"", Assert.Single(answers.Sent), StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_difference_is_counted_apart_from_any_difference()
    {
        var feed = new Prospera.Server.Data.FeedAccountEntity { RefPrint = "", Ref = [], CoveredTo = Today };
        foreach (var (day, over) in new[] { -20_00L, -25_00, -25_00, -25_00 }.Index()) feed.Compared(over, Today.AddDays(day));
        Assert.Equal((Today, 4, Today.AddDays(1), 3), (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount));
        // As much the other way is another difference.
        feed.Compared(25_00, Today.AddDays(4));
        Assert.Equal((5, Today.AddDays(4), 1), (feed.OffCount, feed.SameSince, feed.SameCount));
        // A correction takes away since when they differ, and all is counted from there.
        (feed.OffSince, feed.OffCount) = (null, 0);
        feed.Compared(25_00, Today.AddDays(5));
        Assert.Equal((Today.AddDays(5), 1, Today.AddDays(5), 1), (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount));
        feed.Compared(0, Today.AddDays(6));
        Assert.Equal((null, 0, null, 0, Today), (feed.OffSince, feed.OffCount, feed.SameSince, feed.SameCount, feed.AgreedTo));
    }

    [Fact]
    public void Payments_that_couldnt_be_read_are_remembered_while_the_balances_differ()
    {
        var feed = new Prospera.Server.Data.FeedAccountEntity { RefPrint = "", Ref = [] };
        feed.Compared(20_00, Today);
        feed.GoOnWithout(["a"], isAnswered: true);
        // No fetch goes back to its day any more, also not one that brings another.
        feed.Compared(20_00, Today.AddDays(30));
        feed.GoOnWithout([], isAnswered: false);
        feed.GoOnWithout(["b"], isAnswered: true);
        Assert.Equal(["a", "b"], feed.UnreadAccepted.Order());
        // A correction by hand that didn't make them agree.
        (feed.OffSince, feed.OffCount) = (null, 0);
        feed.Compared(5_00, Today.AddDays(31));
        feed.GoOnWithout([], isAnswered: false);
        Assert.Equal(2, feed.UnreadAccepted.Length);
        feed.Compared(0, Today.AddDays(32));
        feed.GoOnWithout(["b"], isAnswered: false);
        Assert.Equal(["b"], feed.UnreadAccepted);
    }

    [Fact]
    public async Task Beside_the_tap_the_page_says_what_the_banks_figure_is_and_which_payment_is_just_the_difference()
    {
        var (id, ours, found, values) = Differing();
        var page = await DrawAsync("feed-differs", id, ours, found, values);
        foreach (var words in (string[])["once 14 Dec 2026 was over", "still have payments in it that are on their way", "name=\"version\" value=\"7\"", "name=\"bank_cents\" value=\"50000\"", "name=\"here_cents\" value=\"48000\"", "Every earlier balance moves by $20.00"])
        {
            Assert.Contains(words, page, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Look at this one first", page, StringComparison.Ordinal);
        found.LeftOut.Add(new BankFeedPayment { FeedId = "a", Date = Of(Today), AmountCents = 20_00, Description = "Refund" });
        found.Account.ClosingOn = null;
        page = await DrawAsync("feed-differs-explained", id, ours, found, values);
        Assert.Contains("Look at this one first", page, StringComparison.Ordinal);
        Assert.Contains("still have payments in it that are on their way", page, StringComparison.Ordinal);
        found.LeftOut[0].AmountCents = -20_00;
        Assert.DoesNotContain("Look at this one first", await DrawAsync("feed-differs-other-way", id, ours, found, values), StringComparison.Ordinal);
        // Not for somebody who may only look.
        Assert.DoesNotContain("/take-balance", await DrawAsync("feed-differs-looking", id, ours, found, values, mayChange: false), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_just_pending_explains_the_difference_and_nothing_is_offered_for_it()
    {
        var (id, ours, found, values) = Differing();
        Assert.Contains("/take-balance", await DrawAsync("feed-differs-not-pending", id, ours, found, values), StringComparison.Ordinal);
        // As the API has it then.
        (found.Account.PendingCents, found.Account.CanTakeBalance) = (20_00, false);
        var page = await DrawAsync("feed-differs-pending", id, ours, found, values);
        Assert.Contains("$20.00 is pending, which is just what they differ by", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/take-balance", page, StringComparison.Ordinal);
        Assert.DoesNotContain("A payment may be missing", page, StringComparison.Ordinal);
    }

    private static Google.Type.Date Of(DateOnly day) => new() { Year = day.Year, Month = day.Month, Day = day.Day };

    /// <summary>An account that has been $20.00 below its bank's balance for three days.</summary>
    private static (string Id, Account Ours, GetBankFeedAccountResponse Found, ListValuesResponse Values) Differing()
    {
        var id = Guid.NewGuid().ToString();
        var ours = new Account { Id = Guid.NewGuid().ToString(), Name = "Everyday", Kind = AccountKind.Transaction, Source = BalanceSource.Transactions, OpeningDate = new() { Year = 2026, Month = 1, Day = 1 }, OpeningBalanceCents = 480_00, Version = 7 };
        return (id, ours, new()
        {
            Feed = new() { Name = "Stand-in" }, Bank = new() { Name = "Example Bank" },
            Account = new()
            {
                Id = id, Name = "Everyday Example", AccountId = ours.Id, State = BankFeedAccountState.On, OffSince = Of(Today.AddDays(-3)), OffCount = 3, SameSince = Of(Today.AddDays(-3)), SameCount = 3, BankBalanceCents = 500_00, HereCents = 480_00, CanTakeBalance = true,
                ClosingOn = new() { Year = 2026, Month = 12, Day = 14 },
            },
        }, new());
    }

    private static Dictionary<string, Google.Protobuf.IMessage> Known(string id, Account ours, GetBankFeedAccountResponse found, ListValuesResponse values) =>
        new() { [$"bank-feed-accounts/{id}"] = found, [$"accounts/{ours.Id}"] = ours, ["imports"] = new ListImportsResponse(), [$"accounts/{ours.Id}/values"] = values };

    private static Task<string> DrawAsync(string look, string id, Account ours, GetBankFeedAccountResponse found, ListValuesResponse values, bool mayChange = true) =>
        PageDrawing.DrawAsync<BankFeedAccountDetails>($"/prospera/bank-feeds/accounts/{id}", look, Known(id, ours, found, values), new() { ["Id"] = Guid.Parse(id) }, mayChange, clock: new At());

    /// <summary>Noon at home on <see cref="Today"/>.</summary>
    private sealed class At : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today.ToDateTime(new(2, 0)), TimeSpan.Zero);
    }

    [Fact]
    public void Looking_further_back_is_said_with_why()
    {
        var account = new BankFeedAccount();
        Assert.Equal("", FeedText.LooksBack(account));
        account.LooksFrom = Today.AddDays(-60).ToProto();
        Assert.Contains("after a long stop", FeedText.LooksBack(account), StringComparison.Ordinal);
        account.OffSince = Today.ToProto();
        Assert.Contains("in case a payment came late", FeedText.LooksBack(account), StringComparison.Ordinal);
    }
}
