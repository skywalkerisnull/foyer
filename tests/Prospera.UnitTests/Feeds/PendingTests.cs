using System.Net;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;
using AccountsPage = Prospera.Server.Web.Components.Pages.Accounts;
using TransactionsPage = Prospera.Server.Web.Components.Pages.Transactions;

namespace Prospera.UnitTests.Feeds;

/// <summary>Payments on their way: which are shown, what an account comes to with them, and what the pages say. Every name and amount is invented.</summary>
public partial class PendingTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static DateOnly Day(int day) => new(2026, 12, day);

    private static PendingRow On(int day, long cents, string words = "Cafe", string? id = null) => new(id, Day(day), cents, words);

    private static SettledRow Here(int day, long cents, string words = "Cafe") => new(Guid.CreateVersion7(), Day(day), cents, MatchText.From(words));

    private static (int Shown, long Twice) Of(PendingRow[] pending, params SettledRow[] settled) =>
        PendingPlan.Of(pending, settled, new Dictionary<string, Guid>(), isWayKnown: true) is var (shown, twice) ? (shown.Count, twice) : default;

    [Fact]
    public void One_that_is_plainly_settled_here_is_left_out_and_each_settled_one_answers_for_one()
    {
        Assert.Equal((0, 0), Of([On(18, -4_50)], Here(18, -4_50)));
        Assert.Equal((0, 0), Of([On(18, -4_50, "CAFE")], Here(20, -4_50, "cafe")));
        // Two alike, and one is settled.
        Assert.Equal((1, 0), Of([On(18, -4_50), On(18, -4_50)], Here(18, -4_50)));
        // The later one takes the later settled one, which leaves the earlier its own.
        Assert.Equal((0, 0), Of([On(14, -4_50), On(18, -4_50)], Here(18, -4_50), Here(15, -4_50)));
        Assert.Equal((1, 0), Of([On(18, -4_50)], Here(18, 4_50)));
    }

    [Fact]
    public void One_that_may_be_the_same_is_shown_and_counts_with_what_may_count_twice()
    {
        // Other words, as when it was typed in by hand.
        Assert.Equal((1, 45_00), Of([On(18, -45_00, "GROCER 12 PENDING")], Here(18, -45_00, "Groceries")));
        // The same words the day before may be yesterday's coffee.
        Assert.Equal((1, 4_50), Of([On(18, -4_50)], Here(17, -4_50)));
        // One settled one makes only one of two doubtful.
        Assert.Equal((2, 45_00), Of([On(18, -45_00, "A"), On(18, -45_00, "B")], Here(18, -45_00, "C")));
        // What is plainly one of them isn't counted against the other as well.
        Assert.Equal((1, 0), Of([On(18, -4_50), On(18, -4_50, "Bakery")], Here(18, -4_50)));
        Assert.Equal((1, 0), Of([On(18, -45_00, "A")], Here(18 - PendingPlan.NearDays - 1, -45_00, "B")));
        Assert.Equal((1, 0), Of([On(10, -45_00, "A")], Here(10 + PendingPlan.NearDays + 1, -45_00, "A")));
    }

    [Fact]
    public void The_same_id_is_the_same_payment_whatever_it_says_now()
    {
        var settled = Here(19, -47_20, "Fuel");
        var known = new Dictionary<string, Guid> { ["example:1"] = settled.Id };
        var (shown, twice) = PendingPlan.Of([On(1, -100_00, "Hold", "example:1"), On(19, -47_20, "Other")], [settled], known, isWayKnown: true);
        // It answers for that one alone.
        Assert.Equal(("Other", 0), (Assert.Single(shown).Words, twice));
        Assert.Empty(PendingPlan.Of([On(1, 100_00, "Hold", "example:1")], [settled], known, isWayKnown: false).Shown);
    }

    [Fact]
    public void While_the_way_is_not_known_no_amount_says_anything_and_a_note_of_no_money_is_never_shown()
    {
        var (shown, twice) = PendingPlan.Of([On(18, -4_50), On(18, 0)], [Here(18, -4_50)], new Dictionary<string, Guid>(), isWayKnown: false);
        Assert.Equal((1, 0), (shown.Count, twice));
    }

    [Fact]
    public void There_is_a_balance_after_them_only_when_both_lists_are_of_one_moment_and_whole()
    {
        var at = new DateTimeOffset(2026, 12, 20, 6, 5, 0, TimeSpan.Zero);
        PendingState State(int readDay = 20, TimeSpan readLater = default, bool isSettled = true, int? covered = 19, int newest = 19, bool waits = false, bool isWayKnown = true, bool lacksSome = false)
        {
            var fetched = at.AddDays(readDay - 20);
            return PendingPlan.StateOf((fetched + readLater, Day(readDay)), fetched, isSettled ? fetched : fetched.AddDays(-1), covered is { } to ? Day(to) : null, Day(newest), waits, isWayKnown, lacksSome, Today);
        }

        Assert.Equal(PendingState.Current, State());
        Assert.Equal(PendingState.Current, State(readDay: 19, covered: 18));
        Assert.Equal(PendingState.Old, State(readDay: 18, covered: 17));
        Assert.Equal(PendingState.Waits, State(waits: true, isSettled: false));
        Assert.Equal(PendingState.Behind, State(readLater: TimeSpan.FromSeconds(-1)));
        Assert.Equal(PendingState.WayUnknown, State(isWayKnown: false));
        Assert.Equal(PendingState.NotWhole, State(isSettled: false));
        Assert.Equal(PendingState.NotWhole, State(covered: null));
        // Somebody went on without payments that couldn't be read, so our balance lacks them.
        Assert.Equal(PendingState.NotWhole, State(lacksSome: true));
        Assert.Equal(PendingState.NotWhole, State(covered: 10, newest: 10));
        // A card that is seldom used: what is on its way shows that the bank's answer is new.
        Assert.Equal(PendingState.Current, State(covered: 10));
    }

    [Fact]
    public void A_list_that_goes_while_it_is_read_has_no_days_and_harms_nothing()
    {
        Assert.Null(PendingPlan.Around([]));
        Assert.Equal((Day(18 - PendingPlan.NearDays), Day(20 + PendingPlan.NearDays)), PendingPlan.Around([Day(20), Day(18)]));
    }

    [Theory]
    [InlineData(1_265_00, false, "$1,265.00 after pending")]
    [InlineData(-565_00, true, "$565.00 owed after pending")]
    [InlineData(20_00, true, "$20.00 in credit after pending")]
    [InlineData(0, true, "$0.00 after pending")]
    public void A_debt_is_said_as_what_is_owed(long cents, bool isDebt, string words) => Assert.Equal(words, PendingText.After(cents, isDebt));

    [Fact]
    public async Task The_accounts_show_both_balances_and_the_totals_say_that_they_are_the_settled_ones()
    {
        var home = new Home();
        home.Pending.Accounts.AddRange([home.List(home.Everyday, 1_265_00, 45_00), home.List(home.Card, -565_00)]);
        var said = Said(await home.DrawAsync<AccountsPage>("/prospera/accounts", "pending-accounts"));
        foreach (var words in (string[])["$1,340.00", "$1,265.00 after pending", "May count $45.00 twice", "$565.00 owed after pending", "Settled payments only."]) Assert.Contains(words, said, StringComparison.Ordinal);

        foreach (var (doubt, words) in new[] { (PendingDoubt.Old, "not read lately"), (PendingDoubt.Waits, "A fetch waits"), (PendingDoubt.Behind, "Has pending payments"), (PendingDoubt.WayUnknown, "Has pending payments"), (PendingDoubt.NotWhole, "Has pending payments") })
        {
            home.Pending.Accounts.Clear();
            home.Pending.Accounts.Add(home.Doubted(home.Everyday, doubt));
            said = Said(await home.DrawAsync<AccountsPage>("/prospera/accounts", $"pending-accounts-{doubt}"));
            Assert.Contains(words, said, StringComparison.Ordinal);
            Assert.DoesNotContain("after pending", said, StringComparison.Ordinal);
            Assert.DoesNotContain("Settled payments only.", said, StringComparison.Ordinal);
        }

        home.Pending.Accounts.Clear();
        Assert.DoesNotContain("pending", await home.DrawAsync<AccountsPage>("/prospera/accounts", "pending-none"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_transactions_have_them_above_the_settled_ones_only_where_the_list_is_of_accounts()
    {
        var home = new Home();
        home.Pending.Accounts.AddRange([home.List(home.Everyday, 1_265_00), home.Doubted(home.Card, PendingDoubt.WayUnknown)]);
        var page = Said(await home.DrawAsync<TransactionsPage>("/prospera/transactions", "pending-transactions"));
        foreach (var words in (string[])["Pending", "GROCER 12", "As of today at", "aren’t counted yet", "Everyday", "doesn’t say yet if it came in or went out"]) Assert.Contains(words, page, StringComparison.Ordinal);
        Assert.True(page.IndexOf("GROCER 12", StringComparison.Ordinal) < page.IndexOf("Rent", StringComparison.Ordinal));

        foreach (var other in (string[])["text=rent", "search=rent", "category_id=none", "from=2026-12-01", "page_token=2"])
        {
            Assert.DoesNotContain("GROCER 12", await home.DrawAsync<TransactionsPage>($"/prospera/transactions?{other}", "pending-filtered"), StringComparison.Ordinal);
        }

        Assert.Contains("GROCER 12", await home.DrawAsync<TransactionsPage>($"/prospera/transactions?account_id={home.Everyday.Id}", "pending-of-one"), StringComparison.Ordinal);
        Assert.Contains("GROCER 12", await home.DrawAsync<TransactionsPage>($"/prospera/transactions?person_id={PageDrawing.Person}", "pending-of-person"), StringComparison.Ordinal);
        Assert.DoesNotContain("GROCER 12", await home.DrawAsync<TransactionsPage>($"/prospera/transactions?person_id={Guid.NewGuid()}", "pending-of-other"), StringComparison.Ordinal);

        home.Pending.Accounts.Clear();
        home.Pending.Accounts.Add(home.Doubted(home.Everyday, PendingDoubt.Old));
        page = Said(await home.DrawAsync<TransactionsPage>("/prospera/transactions", "pending-old"));
        Assert.Contains("too long ago to show", page, StringComparison.Ordinal);
        Assert.DoesNotContain("aren’t counted yet", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_accounts_page_has_both_balances_or_says_why_there_is_one()
    {
        var home = new Home();
        home.Pending.Accounts.Add(home.List(home.Everyday, 1_265_00, 45_00));
        var said = Said(await home.DrawAsync<AccountDetails>($"/prospera/accounts/{home.Everyday.Id}", "pending-account", home.Everyday));
        foreach (var words in (string[])["Balance today, settled", "$1,340.00", "$1,265.00 after pending", "May count $45.00 twice", "GROCER 12"]) Assert.Contains(words, said, StringComparison.Ordinal);

        foreach (var (doubt, words, isListed) in new[]
        {
            (PendingDoubt.Old, "too long ago to show", false), (PendingDoubt.Waits, "a fetch that waits for you", true), (PendingDoubt.Behind, "couldn’t be read", true),
            (PendingDoubt.WayUnknown, "which way the pending payments go", true), (PendingDoubt.NotWhole, "may not be here yet", true),
        })
        {
            home.Pending.Accounts.Clear();
            home.Pending.Accounts.Add(home.Doubted(home.Everyday, doubt));
            said = Said(await home.DrawAsync<AccountDetails>($"/prospera/accounts/{home.Everyday.Id}", $"pending-account-{doubt}", home.Everyday));
            Assert.Contains(words, said, StringComparison.Ordinal);
            Assert.DoesNotContain("after pending", said, StringComparison.Ordinal);
            Assert.Equal(isListed, said.Contains("GROCER 12", StringComparison.Ordinal));
        }

        home.Pending.Accounts.Clear();
        Assert.DoesNotContain("pending", await home.DrawAsync<AccountDetails>($"/prospera/accounts/{home.Everyday.Id}", "pending-account-none", home.Everyday), StringComparison.OrdinalIgnoreCase);
        home.Pending.Accounts.Add(home.List(home.Card, -565_00));
        Assert.Contains("$565.00 owed after pending", Said(await home.DrawAsync<AccountDetails>($"/prospera/accounts/{home.Card.Id}", "pending-card", home.Card)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_difference_that_is_just_what_is_pending_is_told_to_nobody()
    {
        var account = new BankFeedAccount { OffSince = Today.AddDays(-5).ToProto(), OffCount = 5, SameSince = Today.AddDays(-5).ToProto(), SameCount = 5, BankBalanceCents = 480_00, HereCents = 500_00 };
        Assert.True(FeedText.IsOff(account, Today));
        account.PendingCents = -20_00;
        Assert.False(FeedText.IsOff(account, Today));
        Assert.StartsWith("$20.00 is pending, which is just what they differ by", PendingText.Explains(account), StringComparison.Ordinal);
    }

    private static string Said(string page) => WebUtility.HtmlDecode(Tags().Replace(page, ""));

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    /// <summary>An everyday account with $1,340.00 and a card with $500.00 owed.</summary>
    private sealed class Home
    {
        public Account Everyday { get; } = Of("Everyday", AccountKind.Transaction, 1_340_00);
        public Account Card { get; } = Of("Example Card", AccountKind.CreditCard, -500_00);
        public ListPendingPaymentsResponse Pending { get; } = new();

        public PendingAccount List(Account account, long after, long twice = 0) => new()
        {
            AccountId = account.Id, ReadAt = Timestamp.FromDateTimeOffset(new At().GetUtcNow()), IsWayKnown = true, AfterPendingCents = after, TwiceCents = twice,
            Payments = { new PendingPayment { Date = Today.ToProto(), AmountCents = after - account.BalanceCents, Description = "GROCER 12" } },
        };

        public PendingAccount Doubted(Account account, PendingDoubt doubt)
        {
            var list = List(account, account.BalanceCents - 45_00);
            list.ClearAfterPendingCents();
            (list.Doubt, list.IsWayKnown) = (doubt, doubt != PendingDoubt.WayUnknown);
            if (doubt == PendingDoubt.Old) (list.ReadAt, _) = (Timestamp.FromDateTimeOffset(new At().GetUtcNow().AddDays(-4)), list.Payments.Remove(list.Payments[0]));
            return list;
        }

        public Task<string> DrawAsync<T>(string path, string look, Account? of = null) where T : Microsoft.AspNetCore.Components.IComponent
        {
            var rent = new Transaction { Id = Guid.NewGuid().ToString(), AccountId = Everyday.Id, Date = Today.AddDays(-3).ToProto(), AmountCents = -300_00, Description = "Rent" };
            Dictionary<string, IMessage> known = new()
            {
                ["accounts"] = new ListAccountsResponse { Accounts = { Everyday, Card } }, ["people"] = new ListPeopleResponse { People = { new Person { Id = PageDrawing.Person, DisplayName = "Alex" } } },
                ["categories"] = new ListCategoriesResponse(), ["budgets"] = new ListBudgetsResponse(), ["pending-payments"] = Pending, [$"accounts/{Everyday.Id}/terms"] = new AccountTerms(), [$"accounts/{Card.Id}/terms"] = new AccountTerms(),
                ["transactions"] = new ListTransactionsResponse { Transactions = { rent }, TotalCount = 1 },
            };
            if (of is null) return PageDrawing.DrawAsync<T>(path, look, known, clock: new At());
            known[$"accounts/{of.Id}"] = of;
            known[$"accounts/{of.Id}/values"] = new ListValuesResponse();
            known["imports"] = new ListImportsResponse();
            known["bank-feeds"] = new ListBankFeedsResponse { Feeds = { new BankFeed { Name = "Stand-in", Banks = { new BankFeedBank { Accounts = { new BankFeedAccount { Id = Guid.NewGuid().ToString(), AccountId = of.Id } } } } } } };
            known["budgets/accounts:shortfalls"] = new ListAccountShortfallsResponse();
            known["forecast/assumptions"] = new Assumptions();
            known[$"accounts/{of.Id}/paidRate"] = new PaidRate { AccountId = of.Id };
            return PageDrawing.DrawAsync<T>(path, look, known, new() { ["Id"] = Guid.Parse(of.Id) }, clock: new At());
        }

        private static Account Of(string name, AccountKind kind, long cents) => new()
        {
            Id = Guid.NewGuid().ToString(), Name = name, Kind = kind, IsDebt = kind == AccountKind.CreditCard, Source = BalanceSource.Transactions, OpeningDate = new() { Year = 2026, Month = 1, Day = 1 }, BalanceCents = cents,
            Owners = { new AccountOwner { PersonId = PageDrawing.Person, BasisPoints = 10000 } },
        };
    }

    /// <summary>Noon at home.</summary>
    private sealed class At : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Today.ToDateTime(new(2, 0)), TimeSpan.Zero);
    }
}
