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
        foreach (var words in (string[])["$1,200.00 came in: Example Pay, 14 Dec 2026", "$40.00 came in: Refund", "$300.00 went out: Rent", "$45.00 went out: Grocer 12", "The balance is $500.00 that you have", "Turn the payments round"])
        {
            Assert.Contains(words, said, StringComparison.Ordinal);
        }

        foreach (var other in (string[])["Interest", "Cafe", "Notice"]) Assert.DoesNotContain(other, said, StringComparison.Ordinal);

        // Turned round, the same bank balance is a debt.
        preview.Fetch.BalanceTurned = true;
        Assert.Contains("The balance is $500.00 that you owe", Said(await DrawAsync("feed-first-fetch-turned")), StringComparison.Ordinal);

        // With payments here that were read by it, it can't be turned, and isn't asked.
        preview.Fetch.MayTurn = false;
        Assert.DoesNotContain("came in", await DrawAsync("feed-later-fetch"), StringComparison.Ordinal);

        Task<string> DrawAsync(string look) => PageDrawing.DrawAsync<ImportDraft>($"/prospera/import/{id}", look,
            new() { [$"imports/{id}/preview"] = preview, ["accounts"] = new ListAccountsResponse { Accounts = { account } }, ["people"] = new ListPeopleResponse() }, new() { ["Id"] = Guid.Parse(id) });
        static string Said(string html) => html.Split("<section class=\"panel\" aria-labelledby=\"way-round\">") is [_, var rest] ? rest.Split("</section>")[0] : "";
        static Google.Type.Date Day(int day) => new() { Year = 2026, Month = 12, Day = day };
        static ImportRow Row(int line, long cents, string words) => new() { Line = line, State = ImportRowState.New, Date = Day(14), AmountCents = cents, Description = words };
    }

    /// <summary>What the account opened with was worked back from a balance that had payments on their way in it. Nobody has to work out another.</summary>
    [Fact]
    public async Task A_difference_can_be_put_right_from_the_banks_figure_with_one_tap()
    {
        var id = Guid.NewGuid().ToString();
        var ours = new Account { Id = Guid.NewGuid().ToString(), Name = "Everyday", Kind = AccountKind.Transaction, Source = BalanceSource.Transactions, OpeningDate = Day(1), OpeningBalanceCents = 480_00, Version = 7 };
        var found = new GetBankFeedAccountResponse
        {
            Feed = new() { Name = "Stand-in" }, Bank = new() { Name = "Example Bank" },
            Account = new() { Id = id, Name = "Everyday Example", AccountId = ours.Id, State = BankFeedAccountState.On, OffSince = Day(12), OffCount = 3, BankBalanceCents = 500_00, HereCents = 480_00, CanTakeBalance = true, ClosingOn = Day(14) },
        };

        var page = await DrawAsync("feed-differs");
        foreach (var words in (string[])["Use the bank’s $500.00", "is what 14 Dec 2026 closed on", "/take-balance", "name=\"version\" value=\"7\"", "name=\"bank_cents\" value=\"50000\"", "name=\"here_cents\" value=\"48000\"", "Every earlier balance moves by $20.00"])
        {
            Assert.Contains(words, page, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Look at this one first", page, StringComparison.Ordinal);

        // A payment that is just the difference isn't hidden by it.
        found.LeftOut.Add(new BankFeedPayment { FeedId = "a", Date = Day(9), AmountCents = 20_00, Description = "Refund" });
        found.Account.ClosingOn = null;
        page = await DrawAsync("feed-differs-explained");
        Assert.Contains("Look at this one first", page, StringComparison.Ordinal);
        Assert.Contains("still on their way", page, StringComparison.Ordinal);
        found.LeftOut[0].AmountCents = -20_00;
        Assert.DoesNotContain("Look at this one first", await DrawAsync("feed-differs-other-way"), StringComparison.Ordinal);

        // Not while something waits, and not for somebody who may only look.
        Assert.DoesNotContain("/take-balance", await DrawAsync("feed-differs-looking", mayChange: false), StringComparison.Ordinal);
        found.Account.CanTakeBalance = false;
        Assert.DoesNotContain("/take-balance", await DrawAsync("feed-differs-waits"), StringComparison.Ordinal);

        Task<string> DrawAsync(string look, bool mayChange = true) => PageDrawing.DrawAsync<BankFeedAccountDetails>($"/prospera/bank-feeds/accounts/{id}", look,
            new() { [$"bank-feed-accounts/{id}"] = found, [$"accounts/{ours.Id}"] = ours, ["imports"] = new ListImportsResponse(), [$"accounts/{ours.Id}/values"] = new ListValuesResponse() }, new() { ["Id"] = Guid.Parse(id) }, mayChange);
        static Google.Type.Date Day(int day) => new() { Year = 2026, Month = 12, Day = day };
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
