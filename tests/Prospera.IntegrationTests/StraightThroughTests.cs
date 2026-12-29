using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Money that came into an account and went straight out again: found, asked about, said by hand, undone, and giving way to a real transfer. Every name and amount is invented.</summary>
[Collection(TimedCollection.Name)]
public class StraightThroughTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Came = "ALEXANDRA M EXAMPLELifeline", Sent = "ONLINE D7217 Lifeline EXAMPLE S", Thanks = "ALEXANDRA M EXAMPLEThanks", Dentist = "ONLINE D7217 Dentist";

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static long amounts = 7_300_000;

    /// <summary>An amount no other test uses, nor any near it: the other side is looked for across the whole database.</summary>
    private static long NewAmount() => Interlocked.Add(ref amounts, 10);

    private static async Task<(Transaction In, Transaction Out)> ThroughAsync(Household home, Account joint, long cents, string came = Came, string sent = Sent, int day = 3) =>
        (await home.SpendAsync(joint, Day(2026, 6, day), cents, came), await home.SpendAsync(joint, Day(2026, 6, day), -cents, sent));

    private static Task<SetStraightThroughResponse> SetAsync(Household home, params (Transaction In, Transaction Out)[] pairs) => home.PostAsync<SetStraightThroughResponse>(
        "/prospera/v1/transfers:setStraightThrough", new SetStraightThroughRequest { Pairs = { pairs.Select(p => new TransactionPair { OutId = p.Out.Id, InId = p.In.Id }) } });

    private static async Task<HttpStatusCode> RefusedAsync(Household home, Transaction came, Transaction sent)
    {
        using var answer = await home.PostRawAsync("/prospera/v1/transfers:setStraightThrough", new SetStraightThroughRequest { Pairs = { new TransactionPair { OutId = sent.Id, InId = came.Id } } });
        return answer.StatusCode;
    }

    private static async Task<IReadOnlyList<StraightThroughPair>> AskedAsync(Household home, Account account) =>
        [.. (await home.GetAsync<ListStraightThroughResponse>("/prospera/v1/transfers:straightThrough")).Pairs.Where(p => p.Incoming.AccountId == account.Id)];

    private static async Task<IReadOnlyList<TransferSuggestion>> SuggestedAsync(Household home, long cents) =>
        [.. (await home.GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest")).Suggestions.Where(s => s.Incoming.AmountCents == cents)];

    private static Task<LinkTransferResponse> LinkAsync(Household home, string outId, string inId, TransactionPair? onward = null) =>
        home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = outId, InId = inId, Onward = onward, OnlyThese = true });

    private static Task<LinkTransferResponse> ConfirmAsync(Household home, TransferSuggestion one) =>
        LinkAsync(home, one.Outgoing.Id, one.Incoming.Id, one.Onward is { } on ? new() { OutId = on.Outgoing.Id, InId = on.Incoming.Id } : null);

    private static Task<Transaction> UnlinkAsync(Household home, Transaction row) => home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:unlinkTransfer", new UnlinkTransferRequest());

    private static async Task<Import> ImportAsync(Household home, Account account, params (int Day, long Cents, string Description)[] rows)
    {
        var text = new StringBuilder("Date,Amount,Description\n");
        foreach (var (day, cents, description) in rows) text.Append(CultureInfo.InvariantCulture, $"{day:00}/06/2026,{cents / 100m:0.00},{description}\n");
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8(text.ToString()) });
        return await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    private static async Task IsOrdinaryAsync(Household home, Transaction row)
    {
        var read = await home.ReadAsync(row);
        Assert.Equal(("", "", false, ""), (read.TransferAccountId, read.TransferTransactionId, read.StraightThrough, read.CategoryId));
    }

    [Fact]
    public async Task An_import_zeroes_out_what_both_say_and_the_balance_stays()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync(opening: 100_00);
        var (cents, other) = (NewAmount(), NewAmount());

        var import = await ImportAsync(home, joint, (3, cents, Came), (3, -cents, Sent), (4, -other, "Corner store"));

        Assert.Equal((1, 0), (import.StraightThroughCount, import.LinkedCount));
        var rows = await home.TransactionsAsync(joint);
        var (came, sent) = (rows.Single(r => r.AmountCents == cents), rows.Single(r => r.AmountCents == -cents));
        Assert.Equal((true, sent.Id, joint.Id, TransferLinker.Prospera, "both say Lifeline"), (came.StraightThrough, came.TransferTransactionId, came.TransferAccountId, came.LinkedBy, came.LinkedReason));
        Assert.True(sent.StraightThrough);
        Assert.Equal(100_00 - other, (await home.AccountAsync(joint.Id)).BalanceCents);
        // It isn't a transfer between accounts, so it is only in the list of its own kind.
        Assert.DoesNotContain((await home.GetAsync<ListTransfersResponse>("/prospera/v1/transfers")).Transfers, t => t.Outgoing?.Id == sent.Id);
        Assert.Contains((await home.GetAsync<ListTransfersResponse>("/prospera/v1/transfers?straight_through=true")).Transfers, t => t.Outgoing?.Id == sent.Id && t.Incoming?.Id == came.Id);
        using var refused = await home.PutRawAsync($"/prospera/v1/transactions/{sent.Id}/answer", new SetPaymentAnswerRequest { TransactionId = sent.Id, Kind = PaymentAnswerKind.OneOff });
        Assert.False(refused.IsSuccessStatusCode);
    }

    [Fact]
    public async Task What_only_the_amount_says_waits_and_those_confirmed_together_are_undone_together()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var (one, two) = (await ThroughAsync(home, joint, NewAmount(), Thanks, Dentist), await ThroughAsync(home, joint, NewAmount(), Thanks, "ONLINE D7220 Swimming", 9));
        var left = await ThroughAsync(home, joint, NewAmount(), Thanks, "ONLINE D7221 Uniform", 15);

        var asked = await AskedAsync(home, joint);
        Assert.Equal(3, asked.Count);
        Assert.All(asked, p => Assert.Equal((StraightThroughDoubt.NoOtherSign, true), (p.Doubt, p.Likely)));

        var answer = await SetAsync(home, one, two);
        Assert.Equal((2, 0), (answer.Lot.Count, answer.LeftCount));
        Assert.Equal(TransferLinker.Person, (await home.ReadAsync(one.In)).LinkedBy);
        // The one that wasn't ticked is still asked about: nobody said anything of it.
        Assert.Equal(left.In.Id, Assert.Single(await AskedAsync(home, joint)).Incoming.Id);
        Assert.Contains((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots, l => l.Token == answer.Lot.Token && l.Origin == LinkedLotOrigin.ZeroedOut && l.Count == 2);
        // Asked again, it is so already.
        Assert.Equal((0, 0), ((await SetAsync(home, one)).Lot.Count, (await SetAsync(home, one)).LeftCount));

        Assert.Equal(2, (await home.PostAsync<UndoLinkedLotResponse>("/prospera/v1/transfers:undoLot", new UndoLinkedLotRequest { Token = answer.Lot.Token })).Count);
        foreach (var row in new[] { one.In, one.Out, two.In, two.Out }) await IsOrdinaryAsync(home, row);
        Assert.Equal(2, (await AskedAsync(home, joint)).Count(p => p.Doubt == StraightThroughDoubt.Undone));
    }

    [Fact]
    public async Task One_undone_is_never_zeroed_out_by_itself_again()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var pair = await ThroughAsync(home, joint, NewAmount());
        Assert.True((await home.ReadAsync(pair.In)).StraightThrough);

        await UnlinkAsync(home, pair.Out);

        await IsOrdinaryAsync(home, pair.In);
        await home.SpendAsync(joint, Day(2026, 6, 4), -NewAmount());
        await IsOrdinaryAsync(home, pair.In);
        Assert.Equal((StraightThroughDoubt.Undone, false), ((await AskedAsync(home, joint)).Single().Doubt, (await AskedAsync(home, joint)).Single().Likely));
    }

    [Fact]
    public async Task Removing_an_import_with_one_side_frees_the_other()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var cents = NewAmount();
        var sent = await home.SpendAsync(joint, Day(2026, 6, 3), -cents, Sent);
        var import = await ImportAsync(home, joint, (3, cents, Came));
        Assert.True((await home.ReadAsync(sent)).StraightThrough);

        await home.RemoveImportAsync(import);

        // Nothing to wait for: its other side was on this account.
        await IsOrdinaryAsync(home, sent);
    }

    [Fact]
    public async Task A_purchase_and_its_refund_and_what_pays_a_bill_are_never_zeroed_out_nor_asked_about()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var (bought, billed) = (NewAmount(), NewAmount());
        await home.SpendAsync(joint, Day(2026, 6, 3), -bought, "HARBOUR OUTFITTERS");
        await home.SpendAsync(joint, Day(2026, 6, 5), bought, "HARBOUR OUTFITTERS REFUND");
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Kind = RecurringKind.Bill, Name = "Lifeline", AccountId = joint.Id, AmountCents = -billed, Frequency = Frequency.Monthly, FirstDue = Day(2026, 6, 3), MatchText = "Lifeline", CategoryId = (await home.AddCategoryAsync()).Id,
        });
        var pair = await ThroughAsync(home, joint, billed);

        Assert.Empty(await AskedAsync(home, joint));
        Assert.False((await home.ReadAsync(pair.Out)).StraightThrough);
        Assert.NotEqual(HttpStatusCode.OK, await RefusedAsync(home, pair.In, pair.Out));
    }

    [Fact]
    public async Task By_hand_it_is_found_from_either_and_what_it_cant_be_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var (joint, savings) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var cents = NewAmount();
        var came = await home.SpendAsync(joint, Day(2026, 6, 3), cents, Thanks);
        var sent = await home.SpendAsync(joint, Day(2026, 6, 28), -cents, Dentist); // Too far apart to be asked about.
        var elsewhere = await home.SpendAsync(savings, Day(2026, 7, 20), -cents, Dentist);
        var unlike = await home.SpendAsync(joint, Day(2026, 6, 3), -NewAmount(), Dentist);
        Assert.Empty(await AskedAsync(home, joint));

        var halves = (await home.GetAsync<ListOtherHalvesResponse>($"/prospera/v1/transactions/{came.Id}/otherHalves")).Transactions;
        Assert.Contains(halves, t => t.Id == sent.Id && t.AccountId == joint.Id);
        Assert.NotEqual(HttpStatusCode.OK, await RefusedAsync(home, came, elsewhere));
        Assert.NotEqual(HttpStatusCode.OK, await RefusedAsync(home, came, unlike));

        Assert.Equal(1, (await SetAsync(home, (came, sent))).Lot.Count);
        Assert.Equal((true, sent.Id), ((await home.ReadAsync(came)).StraightThrough, (await home.ReadAsync(came)).TransferTransactionId));
    }

    public enum Arrives { ThroughFirst, SenderFirst, ReceiverFirst, EndsFirst }

    /// <summary>From one's own account into joint and on to savings, all three imported in the end. Whatever came first, it is two transfers, and neither income nor spending.</summary>
    [Theory]
    [InlineData(Arrives.ThroughFirst, true)]
    [InlineData(Arrives.ThroughFirst, false)]
    [InlineData(Arrives.SenderFirst, true)]
    [InlineData(Arrives.ReceiverFirst, true)]
    [InlineData(Arrives.EndsFirst, true)]
    public async Task With_both_ends_here_it_is_two_transfers_whatever_came_first(Arrives order, bool senderNext)
    {
        using var home = await CreateAsync(fixture);
        var (own, joint, pot) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var cents = NewAmount();
        Transaction paid = null!, got = null!;
        (Transaction In, Transaction Out) pair = (null!, null!);
        Func<Task> payer = async () => paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint"), receiver = async () => got = await home.SpendAsync(pot, Day(2026, 6, 4), cents, "Deposit"),
            through = async () => pair = await ThroughAsync(home, joint, cents);
        Func<Task>[] steps = order switch
        {
            Arrives.ThroughFirst => senderNext ? [through, payer, receiver] : [through, receiver, payer],
            Arrives.SenderFirst => [payer, through, receiver],
            Arrives.ReceiverFirst => [receiver, through, payer],
            _ => [payer, receiver, through],
        };
        foreach (var step in steps) await step();

        if (order == Arrives.ThroughFirst)
        {
            // Both are asked about in one, and neither end is silently what it looks like.
            Assert.True((await home.ReadAsync(pair.In)).StraightThrough);
            Assert.Equal((joint.Id, joint.Id), ((await home.ReadAsync(paid)).MayBeTransferWithAccountId, (await home.ReadAsync(got)).MayBeTransferWithAccountId));
            var both = Assert.Single(await SuggestedAsync(home, cents), s => s.Onward is not null);
            Assert.False(both.Unambiguous);
            await ConfirmAsync(home, both);
        }
        else
        {
            await LinkAsync(home, paid.Id, pair.In.Id);
            await LinkAsync(home, pair.Out.Id, got.Id);
        }

        Assert.Equal((pair.In.Id, joint.Id), Other(await home.ReadAsync(paid)));
        Assert.Equal((paid.Id, own.Id), Other(await home.ReadAsync(pair.In)));
        Assert.Equal((got.Id, pot.Id), Other(await home.ReadAsync(pair.Out)));
        Assert.Equal((pair.Out.Id, joint.Id), Other(await home.ReadAsync(got)));
        Assert.Empty(await SuggestedAsync(home, cents));

        static (string, string) Other(Transaction row) => (row.TransferTransactionId, row.TransferAccountId);
    }

    /// <summary>Only the partner's own account is here: what joint paid is the household's spending, once, and asks for a category.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_only_the_senders_end_the_payment_out_is_the_spending(bool throughFirst)
    {
        using var home = await CreateAsync(fixture);
        var (own, joint) = (await home.AddAsync(), await home.AddAsync());
        var cents = NewAmount();
        Transaction paid = null!;
        if (!throughFirst) paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint");
        var pair = await ThroughAsync(home, joint, cents);
        // Never zeroed out where another account fits.
        Assert.Equal(throughFirst, (await home.ReadAsync(pair.In)).StraightThrough);
        if (throughFirst) paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint");

        var one = Assert.Single(await SuggestedAsync(home, cents));
        Assert.Equal((throughFirst, null), (one.Incoming.StraightThrough, one.Onward));
        // "Confirm all" leaves one that undoes something.
        if (throughFirst) Assert.False(one.Unambiguous);
        await ConfirmAsync(home, one);

        Assert.Equal(pair.In.Id, (await home.ReadAsync(paid)).TransferTransactionId);
        await IsOrdinaryAsync(home, pair.Out);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_prospera_zeroed_out_gives_way_by_itself_to_a_certain_transfer_and_what_a_person_did_is_asked(bool byPerson)
    {
        using var home = await CreateAsync(fixture);
        var (own, joint) = (await home.AddAsync(), await home.AddAsync());
        var (words, sent) = byPerson ? (Thanks, Dentist) : (Came, Sent);
        // One such transfer that a person confirmed.
        var taught = await home.SpendAsync(own, Day(2026, 5, 3), -NewAmount(), "To joint from me");
        var arrived = await home.SpendAsync(joint, Day(2026, 5, 3), -taught.AmountCents, words);
        await LinkAsync(home, taught.Id, arrived.Id);
        var cents = NewAmount();
        var pair = await ThroughAsync(home, joint, cents, words, sent);
        if (byPerson) await SetAsync(home, pair);
        Assert.Equal((true, byPerson ? TransferLinker.Person : TransferLinker.Prospera), ((await home.ReadAsync(pair.In)).StraightThrough, (await home.ReadAsync(pair.In)).LinkedBy));

        var paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint from me");

        var read = await home.ReadAsync(pair.In);
        if (byPerson)
        {
            Assert.True(read.StraightThrough);
            Assert.Equal(joint.Id, (await home.ReadAsync(paid)).MayBeTransferWithAccountId);
            Assert.Single(await SuggestedAsync(home, cents));
            return;
        }

        Assert.Equal((paid.Id, false), (read.TransferTransactionId, read.StraightThrough));
        Assert.EndsWith("so it didn't only pass through", read.LinkedReason, StringComparison.Ordinal);
        await IsOrdinaryAsync(home, pair.Out);
        await UnlinkAsync(home, paid);
        await IsOrdinaryAsync(home, pair.In);
    }

    [Fact]
    public async Task A_category_on_what_came_later_says_that_zeroing_out_was_right()
    {
        using var home = await CreateAsync(fixture);
        var (own, joint) = (await home.AddAsync(), await home.AddAsync());
        var cents = NewAmount();
        var pair = await ThroughAsync(home, joint, cents);

        var paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint", (await home.AddCategoryAsync()).Id);

        Assert.Empty((await home.ReadAsync(paid)).MayBeTransferWithAccountId);
        Assert.Empty(await SuggestedAsync(home, cents));
        Assert.True((await home.ReadAsync(pair.In)).StraightThrough);
    }

    [Fact]
    public async Task A_monthly_amount_is_asked_about_and_never_zeroed_out_by_itself()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var cents = NewAmount();
        await home.SpendAsync(joint, Day(2026, 5, 3), cents, Came);
        await ThroughAsync(home, joint, cents);

        var asked = Assert.Single(await AskedAsync(home, joint));
        Assert.Equal((StraightThroughDoubt.Repeats, false), (asked.Doubt, asked.Likely));
    }

    /// <summary>Until someone says, it counts as what it looks like. So its row says what it may be, and "Needs a look" has it.</summary>
    [Fact]
    public async Task What_may_be_the_other_side_is_in_needs_a_look_and_says_so_on_its_row()
    {
        using var home = await CreateAsync(fixture);
        var (own, joint) = (await home.AddAsync(), await home.AddAsync());
        var cents = NewAmount();
        await ThroughAsync(home, joint, cents);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var before = await CountAsync();

        var paid = await home.SpendAsync(own, Day(2026, 6, 3), -cents, "To joint");

        Assert.Equal(before + 1, await CountAsync());
        var name = $"May be a transfer to {joint.Name}";
        Assert.Contains(name, WebUtility.HtmlDecode(await browser.ReadPageAsync($"/prospera/transactions?account_id={own.Id}")), StringComparison.Ordinal);
        Assert.Contains(name, WebUtility.HtmlDecode(await browser.ReadPageAsync($"/prospera/transactions/{paid.Id}")), StringComparison.Ordinal);

        async Task<int> CountAsync()
        {
            var found = Regex.Match(WebUtility.HtmlDecode(await browser.ReadPageAsync("/prospera/attention")), @"(\d+) movements? looks? like (a transfer|transfers) between your accounts");
            return found.Success ? int.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }
    }

    [Fact]
    public async Task What_left_the_day_before_is_asked_about_and_starts_ticked()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var cents = NewAmount();
        await home.SpendAsync(joint, Day(2026, 6, 2), -cents, Sent);
        await home.SpendAsync(joint, Day(2026, 6, 3), cents, Came);

        var asked = Assert.Single(await AskedAsync(home, joint));
        Assert.Equal((StraightThroughDoubt.DayBefore, true), (asked.Doubt, asked.Likely));
    }

    /// <summary>One rule leaves the two out everywhere, and undoing puts them back. What is left of income after spending, and every balance, are the same throughout.</summary>
    [Fact]
    public async Task Money_in_and_out_and_the_money_flow_leave_it_out_and_nothing_else_changes()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync(opening: 500_00);
        var cents = NewAmount();
        // March is this test's own.
        var pair = (In: await home.SpendAsync(joint, Day(2026, 3, 10), cents, Thanks), Out: await home.SpendAsync(joint, Day(2026, 3, 11), -cents, Dentist));
        await home.SpendAsync(joint, Day(2026, 3, 12), -20_00);
        var (money, flow) = await ReadAsync();

        await SetAsync(home, pair);

        var (after, flowAfter) = await ReadAsync();
        // What went out is below zero there.
        Assert.Equal((money.UncategorisedInCents - cents, money.UncategorisedOutCents + cents), (after.UncategorisedInCents, after.UncategorisedOutCents));
        Assert.Equal((flow.InCents - cents, flow.OutCents - cents), (flowAfter.InCents, flowAfter.OutCents));
        Assert.Equal((flow.StartedCents, flow.EndedCents), (flowAfter.StartedCents, flowAfter.EndedCents));
        Assert.Equal(480_00, (await home.AccountAsync(joint.Id)).BalanceCents);
        // The others that leave it out can be asked with one there.
        await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
        await home.GetAsync<SuggestBudgetAccountsResponse>("/prospera/v1/budgets/accounts:suggest");
        await home.GetAsync<ListAccountShortfallsResponse>("/prospera/v1/budgets/accounts:shortfalls");
        await home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions");

        await UnlinkAsync(home, pair.In);

        var (undone, flowUndone) = await ReadAsync();
        Assert.Equal((money, flow), (undone, flowUndone));

        async Task<(GetMoneyInOutResponse Money, FlowAccount Joint)> ReadAsync() => (await home.GetAsync<GetMoneyInOutResponse>("/prospera/v1/money-in-out?year=2026&month=3"),
            Assert.Single((await home.GetAsync<GetFlowResponse>("/prospera/v1/flow?period=FLOW_PERIOD_MONTH&date.year=2026&date.month=3&date.day=1")).Accounts, a => a.AccountId == joint.Id));
    }

    /// <summary>What paid nothing is never what a bill was paid with, by itself or because someone says so.</summary>
    [Fact]
    public async Task A_bill_added_later_isnt_paid_by_it()
    {
        using var home = await CreateAsync(fixture);
        var joint = await home.AddAsync();
        var cents = NewAmount();
        var pair = await ThroughAsync(home, joint, cents);
        Assert.True((await home.ReadAsync(pair.Out)).StraightThrough);
        var bill = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Kind = RecurringKind.Bill, Name = "Lifeline", AccountId = joint.Id, AmountCents = -cents, Frequency = Frequency.Monthly, FirstDue = Day(2026, 6, 3), MatchText = "Lifeline", CategoryId = (await home.AddCategoryAsync()).Id,
        });

        var due = Assert.Single((await home.GetAsync<ListOccurrencesResponse>("/prospera/v1/recurring/occurrences?from.year=2026&from.month=6&from.day=1&to.year=2026&to.month=6&to.day=20")).Occurrences, o => o.ItemId == bill.Id);

        Assert.Empty(due.TransactionId);
        using var refused = await home.PostRawAsync($"/prospera/v1/recurring/{bill.Id}:match", new MatchOccurrenceRequest { Id = bill.Id, Due = due.Due, TransactionId = pair.Out.Id });
        Assert.Contains("went straight through its account", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
