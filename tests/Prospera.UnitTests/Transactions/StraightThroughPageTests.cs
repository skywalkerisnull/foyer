using System.Text.RegularExpressions;
using Google.Protobuf;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Pages;

namespace Prospera.UnitTests.Transactions;

/// <summary>Where a person zeroes out what went straight through an account. Drawn whole, as <see cref="AnswerPagesTests"/> draws its pages. Every name and amount is invented.</summary>
public sealed class StraightThroughPageTests
{
    private static readonly string Joint = Guid.NewGuid().ToString(), Alexandras = Guid.NewGuid().ToString(), Pot = Guid.NewGuid().ToString();

    private static Transaction Row(string account, int day, long cents, string text) =>
        new() { Id = Guid.NewGuid().ToString(), AccountId = account, Date = new() { Year = 2026, Month = 12, Day = day }, AmountCents = cents, Description = text, Imported = true };

    private static StraightThroughPair Pair(int came, int left, long cents, string arrived, string sent, StraightThroughDoubt doubt, bool likely, string reason = "") =>
        new() { Incoming = Row(Joint, came, cents, arrived), Outgoing = Row(Joint, left, -cents, sent), Doubt = doubt, Likely = likely, Reason = reason, Sender = arrived.StartsWith("ALEXANDRA M EXAMPLE", StringComparison.Ordinal) ? "ALEXANDRA M EXAMPLE" : "" };

    private static Task<string> DrawAsync(string look, IEnumerable<StraightThroughPair> pairs, IEnumerable<TransferSuggestion>? suggested = null, bool mayChange = true, string query = "") =>
        AnswerPagesTests.DrawAsync<Prospera.Server.Web.Components.Pages.Transfers>("/prospera/transfers", look, mayChange: mayChange, also: new Dictionary<string, IMessage>
        {
            ["accounts"] = new ListAccountsResponse
            {
                Accounts =
                {
                    new Account { Id = Joint, Name = "Joint everyday", Kind = AccountKind.Transaction }, new Account { Id = Alexandras, Name = "Alexandra everyday", Kind = AccountKind.Transaction },
                    new Account { Id = Pot, Name = "Kids' pot", Kind = AccountKind.Savings },
                },
            },
            ["transfers:straightThrough"] = new ListStraightThroughResponse { Pairs = { pairs } },
            ["transfers:suggest"] = new ListTransferSuggestionsResponse { Suggestions = { suggested ?? [] } },
            ["transfers:missing"] = new ListMissingSidesResponse(), ["transfers:learnt"] = new ListLearntTransfersResponse(), ["sharing/joinedPayments"] = new ListJoinedPaymentsResponse(),
            ["transfers"] = new ListTransfersResponse { TotalCount = 6 },
        });

    private static readonly StraightThroughPair[] Asked =
    [
        Pair(3, 3, 13_50, "ALEXANDRA M EXAMPLELifeline", "ONLINE D7217 Lifeline EXAMPLE S", StraightThroughDoubt.None, true, "both say Lifeline"),
        Pair(9, 9, 42_35, "ALEXANDRA M EXAMPLEKids", "ONLINE D7217 Dentist EXAMPLE S", StraightThroughDoubt.NoOtherSign, true),
        Pair(14, 15, 128_40, "ALEXANDRA M EXAMPLE", "ONLINE D7220 Swimming term four and the uniform", StraightThroughDoubt.NoOtherSign, false),
        Pair(1, 1, 250_00, "ALEXANDRA M EXAMPLEHousekeeping", "ONLINE D7201 Savings", StraightThroughDoubt.Repeats, false),
        Pair(12, 11, 18_00, "ALEXANDRA M EXAMPLELunch", "ONLINE D7215 Lunch order", StraightThroughDoubt.DayBefore, false),
        Pair(6, 6, 75_00, "ALEXANDRA M EXAMPLETickets", "ONLINE D7208 Tickets", StraightThroughDoubt.Several, false),
        Pair(16, 16, 31_80, "SAM T INVENTED", "ONLINE D7222 Racquets", StraightThroughDoubt.NoOtherSign, false),
    ];

    [Fact]
    public async Task The_likely_ones_are_ticked_and_each_says_why()
    {
        var html = await DrawAsync("through", Asked);

        Assert.Contains("7 payments came in and went straight out again.", html, StringComparison.Ordinal);
        // With scripts the button says what is ticked; without, it can't follow the ticks, so the sentence says it of those ticked at first.
        Assert.Contains(">Zero out 2 pairs, $55.85</span>", html, StringComparison.Ordinal);
        Assert.Contains(">Income and spending since 3 Dec 2026 go down by that much.</span>", html, StringComparison.Ordinal);
        Assert.Contains(">Zero out the ticked ones</span>", html, StringComparison.Ordinal);
        Assert.Contains("Ticked at first: 2 pairs, $55.85.", html, StringComparison.Ordinal);
        Assert.Contains("You can undo it. Categories that Prospera gave them by itself come off.", html, StringComparison.Ordinal);
        foreach (var pair in Asked)
        {
            var box = html[html.LastIndexOf("<input", html.IndexOf($"{pair.Outgoing.Id}:{pair.Incoming.Id}", StringComparison.Ordinal), StringComparison.Ordinal)..];
            Assert.Equal(pair.Likely, box[..box.IndexOf('>')].Contains("checked", StringComparison.Ordinal));
        }

        foreach (var why in new[] { "Both say Lifeline", "The same amount, the same day", "The same amount, the next day", "The same amount comes or goes on other days too", "It left the day before", "Another one fits too" }) Assert.Contains(why, html, StringComparison.Ordinal);
        // Both days, whatever the words, and what went out is in the tick's spoken label.
        Assert.Contains("In 14 Dec 2026, Joint everyday", html, StringComparison.Ordinal);
        Assert.Contains("Out 15 Dec 2026: ", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"$13.50, out on 3 Dec 2026: ONLINE D7217 Lifeline EXAMPLE S. In on 3 Dec 2026: ALEXANDRA M EXAMPLELifeline\"", html, StringComparison.Ordinal);
        // One sender has several, and the other only one, which has its own tick.
        Assert.Contains("<h3>No name given</h3>", html, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(html, "data-tick-all"));
        Assert.Matches("formaction=\"/prospera/transfers/tick-all\" name=\"tick\" value=\"ALEXANDRA M EXAMPLE\"", html);
        // Where the bank runs the name into what was written, a narrow screen breaks there.
        Assert.Contains("ALEXANDRA M EXAMPLE<wbr", html, StringComparison.Ordinal);
        Assert.Contains("Housekeeping", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing to confirm", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_undone_isnt_counted_and_who_may_only_look_gets_no_button()
    {
        var undone = Pair(3, 3, 13_50, "ALEXANDRA M EXAMPLELifeline", "ONLINE D7217 Lifeline", StraightThroughDoubt.Undone, false);

        Assert.Contains("1 payment came in and went straight out again.", await DrawAsync("through-one", [Asked[0], undone]), StringComparison.Ordinal);
        Assert.Contains("You undid these before", await DrawAsync("through-undone", [undone]), StringComparison.Ordinal);
        Assert.DoesNotContain("data-tick-all", await DrawAsync("through-undone", [undone, undone.Clone()]), StringComparison.Ordinal);
        var html = await DrawAsync("through-looking", Asked, mayChange: false);
        Assert.DoesNotContain("type=\"checkbox\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("the ticked ones", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_real_transfer_that_came_later_says_what_confirming_undoes()
    {
        var (came, went) = (Row(Joint, 3, 13_50, "ALEXANDRA M EXAMPLELifeline"), Row(Joint, 3, -13_50, "ONLINE D7217 Lifeline"));
        (came.StraightThrough, went.StraightThrough, came.TransferAccountId, went.TransferAccountId) = (true, true, Joint, Joint);
        var (sent, got) = (Row(Alexandras, 3, -13_50, "To joint, Lifeline"), Row(Pot, 4, 13_50, "Lifeline"));

        var both = await DrawAsync("through-both", [], [new() { Outgoing = sent, Incoming = came, Onward = new() { Outgoing = went, Incoming = got } }]);
        Assert.Contains("Then Joint everyday to Kids' pot", both, StringComparison.Ordinal);
        Assert.Contains("Confirm both", both, StringComparison.Ordinal);
        Assert.Contains($"name=\"onward_out\" value=\"{went.Id}\"", both, StringComparison.Ordinal);

        var one = await DrawAsync("through-gives-way", [], [new() { Outgoing = sent, Incoming = came }]);
        Assert.Contains("Confirming undoes that, and what went out of Joint everyday counts as spending again.", one, StringComparison.Ordinal);
        Assert.DoesNotContain("Confirm both", one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transaction_says_that_it_went_straight_through_or_may_be_a_transfer()
    {
        var row = Row(Joint, 3, 13_50, "ALEXANDRA M EXAMPLELifeline");
        (row.StraightThrough, row.TransferAccountId, row.TransferTransactionId, row.LinkedBy, row.LinkedReason) = (true, Joint, Guid.NewGuid().ToString(), TransferLinker.Prospera, "both say Lifeline");
        var html = await OpenAsync(row, "through-row");
        Assert.Contains("Passed straight through", html, StringComparison.Ordinal);
        Assert.Contains("Zeroed out by Prospera", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/answer/", html, StringComparison.Ordinal);

        var later = Row(Alexandras, 3, -13_50, "To joint, Lifeline");
        later.MayBeTransferWithAccountId = Joint;
        Assert.Contains("May be a transfer to Joint everyday", await OpenAsync(later, "through-asked"), StringComparison.Ordinal);

        static Task<string> OpenAsync(Transaction row, string look) => AnswerPagesTests.DrawAsync<TransactionDetails>($"/prospera/transactions/{row.Id}", look, row: row, also: new()
        {
            ["accounts"] = new ListAccountsResponse { Accounts = { new Account { Id = Joint, Name = "Joint everyday", Kind = AccountKind.Transaction }, new Account { Id = Alexandras, Name = "Alexandra everyday", Kind = AccountKind.Transaction } } },
        });
    }

    /// <summary>What Prospera takes back, and what an import changed before it, is in the change record in words.</summary>
    [Fact]
    public void The_change_record_says_what_was_taken_back_and_which_figures_changed()
    {
        var back = new Change { RecordType = "transfer", RecordId = "1", Action = "unlinked" };
        back.Fields.Add([new() { Field = "account", OldValue = "Joint" }, new() { Field = "date", OldValue = "2026-06-03" }, new() { Field = "amount_cents", OldValue = "51235" }, new() { Field = "by", NewValue = "Prospera" },
            new() { Field = "reason", NewValue = "the same amount came and went again" }]);
        var import = new Change { RecordType = "import", RecordId = "2", Action = "earlier_changed" };
        import.Fields.Add([new() { Field = "account", NewValue = "Joint" }, new() { Field = "date", NewValue = "2026-06-03" }, new() { Field = "count", NewValue = "2" }]);

        var said = ChangeText.Describe(back, new Dictionary<string, string>());
        Assert.Contains("had Prospera count money again that it had zeroed out", said.ToString(), StringComparison.Ordinal);
        Assert.Contains("the same amount came and went again", string.Join(' ', said.Lines), StringComparison.Ordinal);
        Assert.Contains("changed how 2 earlier transactions count with an import into Joint, from 3 Jun", ChangeText.Describe(import, new Dictionary<string, string>()).ToString(), StringComparison.Ordinal);
    }
}
