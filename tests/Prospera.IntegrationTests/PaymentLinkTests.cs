using System.Globalization;
using System.Text;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What Prospera links by itself when transactions arrive, what it leaves to a person, and undoing it.</summary>
[Collection(ProsperaCollection.Name)]
public class PaymentLinkTests(ProsperaFixture fixture)
{
    private static long amounts = 9_100_000;

    /// <summary>An amount no other test uses, nor any near it: pairs are looked for across the whole database.</summary>
    private static long NewAmount() => Interlocked.Add(ref amounts, 10);

    private static async Task<Import> ImportAsync(Household home, Account account, params (int Month, int Day, long Cents, string Description)[] rows)
    {
        var text = new StringBuilder("Date,Amount,Description\n");
        foreach (var (month, day, cents, description) in rows)
        {
            text.Append(CultureInfo.InvariantCulture, $"{day:00}/{month:00}/2026,{cents / 100m:0.00},{description}\n");
        }

        var draft = await home.PostAsync<Import>("/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8(text.ToString()) });
        return await home.PostAsync<Import>($"/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    private static async Task<Transaction> OneAsync(Household home, Account account, long cents) =>
        Assert.Single(await home.TransactionsAsync(account), t => t.AmountCents == cents);

    private static Task<Transaction> UnlinkAsync(Household home, Transaction row) =>
        home.PostAsync<Transaction>($"/v1/transactions/{row.Id}:unlinkTransfer", new UnlinkTransferRequest());

    private static async Task<(Account Joint, Account Card)> AccountsAsync(Household home) =>
        (await home.AddAsync(home.NewJointAccount()), await home.AddAsync(AccountKind.CreditCard));

    private static Task<RecurringItem> CardPaymentAsync(Household home, Account from, Account to, long cents) =>
        home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Card payment", Kind = RecurringKind.Transfer, AccountId = from.Id, OtherAccountId = to.Id, AmountCents = -cents,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 1, 14), MatchText = "Visa",
        });

    [Fact]
    public async Task The_first_payment_is_a_suggestion_and_one_like_it_links_by_itself()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var (first, second) = (NewAmount(), NewAmount());
        await ImportAsync(home, joint, (1, 12, -first, "Transfer to Visa 1234"));
        var done = await ImportAsync(home, card, (1, 13, first, "Payment thank you 88"));
        Assert.Equal(0, done.LinkedCount);
        var (paid, received) = (await OneAsync(home, joint, -first), await OneAsync(home, card, first));
        Assert.Empty(paid.TransferAccountId);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        await ImportAsync(home, joint, (2, 12, -second, "Transfer to Visa 9999"));
        var next = await ImportAsync(home, card, (2, 12, second, "Payment thank you 12"));

        Assert.Equal(1, next.LinkedCount);
        var linked = await OneAsync(home, joint, -second);
        Assert.Equal((card.Id, TransferLinker.Prospera, "as on 12 Jan"), (linked.TransferAccountId, linked.LinkedBy, linked.LinkedReason));
        var automatic = await home.GetAsync<ListTransfersResponse>("/v1/transfers?linked_by=TRANSFER_LINKER_PROSPERA");
        Assert.Contains(automatic.Transfers, t => t.Outgoing?.Id == linked.Id);
        Assert.Contains(await home.ChangesAsync(await TransferIdAsync(linked)), c => c.Fields.Any(f => f.Field == "by" && f.NewValue == "Prospera"));

        var undone = await UnlinkAsync(home, linked);
        Assert.Equal(("", TransferLinker.Unspecified), (undone.TransferAccountId, undone.LinkedBy));
        Assert.Empty((await OneAsync(home, card, second)).TransferAccountId);
    }

    private Task<string> TransferIdAsync(Transaction row) =>
        fixture.WithDatabaseAsync(async db => (await db.Transactions.FindAsync(Guid.Parse(row.Id)))!.TransferId!.Value.ToString());

    [Fact]
    public async Task A_bill_and_a_refund_of_the_same_amount_never_link_by_themselves()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        await ImportAsync(home, joint, (2, 2, -cents, "Power bill"));
        var done = await ImportAsync(home, card, (2, 4, cents, "Refund Harvey"));

        Assert.Equal((0, 0), (done.LinkedCount, done.WaitingCount));
        Assert.Empty((await OneAsync(home, card, cents)).TransferAccountId);
    }

    [Fact]
    public async Task A_recurring_transfer_links_waits_and_is_completed()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        await CardPaymentAsync(home, joint, card, cents);

        var bank = await ImportAsync(home, joint, (1, 14, -cents, "Visa autopay"));
        Assert.Equal((0, 1), (bank.LinkedCount, bank.WaitingCount));
        var waiting = await OneAsync(home, joint, -cents);
        Assert.Equal((card.Id, "", TransferLinker.Prospera, "pays Card payment, due 14 Jan"),
            (waiting.TransferAccountId, waiting.TransferTransactionId, waiting.LinkedBy, waiting.LinkedReason));

        var statement = await ImportAsync(home, card, (1, 16, cents, "Payment thank you"));

        Assert.Equal((1, 0), (statement.LinkedCount, statement.WaitingCount));
        // Its page reads it again, and says the same: a transfer needs no category.
        var read = (await home.GetAsync<GetImportResponse>($"/v1/imports/{statement.Id}")).Import;
        Assert.Equal((1, 0, 1), (read.LinkedCount, read.WaitingCount, read.TransferCount));
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var page = await browser.ReadPageAsync($"/import/{statement.Id}");
        Assert.Contains("1 transfer linked", page);
        Assert.DoesNotContain("no category yet", page);
        var arrived = await OneAsync(home, card, cents);
        Assert.Equal(arrived.Id, (await home.ReadAsync(waiting)).TransferTransactionId);

        // Removing the card's file leaves the other side waiting, so it counts the same; importing it again links it.
        await home.RemoveImportAsync(statement);
        var left = await home.ReadAsync(waiting);
        Assert.Equal((card.Id, ""), (left.TransferAccountId, left.TransferTransactionId));
        Assert.Equal(1, (await ImportAsync(home, card, (1, 16, cents, "Payment thank you"))).LinkedCount);

        // Undone by a person, it is never linked by itself again.
        await UnlinkAsync(home, await home.ReadAsync(waiting));
        var again = await OneAsync(home, card, cents);
        Assert.Empty(again.TransferAccountId);
        var other = await ImportAsync(home, joint, (1, 17, -1, "Nothing"));
        Assert.Equal(0, other.LinkedCount);
        Assert.Empty((await home.ReadAsync(again)).TransferAccountId);
    }

    [Fact]
    public async Task A_named_side_counts_at_once_and_links_within_ten_days()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var (near, far) = (NewAmount(), NewAmount());
        var first = await home.SpendAsync(joint, Day(2026, 3, 2), -near, "Card");
        var second = await home.SpendAsync(joint, Day(2026, 3, 2), -far, "Card");
        foreach (var row in new[] { first, second })
        {
            var marked = await home.PostAsync<Transaction>($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = card.Id });
            Assert.Equal((card.Id, "", TransferLinker.Person), (marked.TransferAccountId, marked.TransferTransactionId, marked.LinkedBy));
        }

        var done = await ImportAsync(home, card, (3, 12, near, "Payment"), (3, 13, far, "Payment"));

        Assert.Equal(1, done.LinkedCount);
        Assert.NotEmpty((await home.ReadAsync(first)).TransferTransactionId);
        Assert.Empty((await home.ReadAsync(second)).TransferTransactionId);
        // The one too far off is left for a person, who is offered nothing that doesn't fit.
        Assert.Empty((await OneAsync(home, card, far)).TransferAccountId);
        var halves = await home.GetAsync<ListOtherHalvesResponse>($"/v1/transactions/{second.Id}/otherHalves");
        var half = Assert.Single(halves.Transactions);
        var linked = await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = second.Id, InId = half.Id });
        Assert.Equal(card.Id, linked.Outgoing.TransferAccountId);
    }

    [Fact]
    public async Task Two_ways_to_complete_a_waiting_side_are_left_to_a_person()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var (twoArrive, twoWait) = (NewAmount(), NewAmount());
        async Task<Transaction> WaitAsync(int day, long cents)
        {
            var row = await home.SpendAsync(joint, Day(2026, 5, day), -cents, "Card");
            return await home.PostAsync<Transaction>($"/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = card.Id });
        }

        var one = await WaitAsync(4, twoArrive);
        var (early, late) = (await WaitAsync(7, twoWait), await WaitAsync(11, twoWait));

        // Two arrive five and eight days on, and one arrives between two that wait: neither is certain.
        var done = await ImportAsync(home, card, (5, 9, twoArrive, "Payment"), (5, 12, twoArrive, "Payment"), (5, 15, twoWait, "Payment"));

        Assert.Equal(0, done.LinkedCount);
        foreach (var row in new[] { one, early, late }) Assert.Empty((await home.ReadAsync(row)).TransferTransactionId);
        var suggested = (await home.GetAsync<ListTransferSuggestionsResponse>("/v1/transfers:suggest")).Suggestions.Where(s => new[] { one.Id, early.Id, late.Id }.Contains(s.Outgoing.Id)).ToList();
        Assert.Equal(4, suggested.Count);
        Assert.All(suggested, s => Assert.False(s.Unambiguous));
    }

    [Fact]
    public async Task The_same_payment_each_week_links_to_its_own_week()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        await home.PostAsync<RecurringItem>("/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Card payment", Kind = RecurringKind.Transfer, AccountId = joint.Id, OtherAccountId = card.Id, AmountCents = -cents,
            Frequency = Frequency.Weekly, FirstDue = Day(2026, 9, 3), MatchText = "Visa",
        });
        var bank = await ImportAsync(home, joint, (9, 3, -cents, "Visa autopay"), (9, 10, -cents, "Visa autopay"), (9, 17, -cents, "Visa autopay"));
        Assert.Equal(3, bank.WaitingCount);

        Assert.Equal(3, (await ImportAsync(home, card, (9, 4, cents, "Payment"), (9, 11, cents, "Payment"), (9, 18, cents, "Payment"))).LinkedCount);

        var received = (await home.TransactionsAsync(card)).ToDictionary(t => t.Id, t => t.Date.Day);
        Assert.All((await home.TransactionsAsync(joint)).Where(t => t.AmountCents == -cents), t => Assert.Equal(t.Date.Day + 1, received[t.TransferTransactionId]));
    }

    [Fact]
    public async Task What_fits_a_waiting_side_is_not_given_to_another()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var savings = await home.AddAsync(AccountKind.Savings);
        var (before, cents) = (NewAmount(), NewAmount());
        // A person linked savings to the card with these words, which would be evidence enough.
        var sent = await home.SpendAsync(savings, Day(2026, 6, 1), -before, "To card");
        var got = await home.SpendAsync(card, Day(2026, 6, 1), before, "Payment");
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = sent.Id, InId = got.Id });
        var waiting = await home.SpendAsync(joint, Day(2026, 7, 1), -cents, "Card");
        await home.PostAsync<Transaction>($"/v1/transactions/{waiting.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = card.Id });
        await home.SpendAsync(savings, Day(2026, 7, 2), -cents, "To card");

        var arrived = await home.SpendAsync(card, Day(2026, 7, 2), cents, "Payment");

        Assert.Empty(arrived.TransferAccountId);
        Assert.Empty((await home.ReadAsync(waiting)).TransferTransactionId);
    }

    [Fact]
    public async Task A_payment_two_recurring_transfers_could_be_is_not_marked()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var other = await home.AddAsync(AccountKind.CreditCard);
        var cents = NewAmount();
        await CardPaymentAsync(home, joint, card, cents);
        await CardPaymentAsync(home, joint, other, cents);

        var done = await ImportAsync(home, joint, (1, 14, -cents, "Visa autopay"));

        Assert.Equal((0, 0), (done.LinkedCount, done.WaitingCount));
        Assert.Empty((await OneAsync(home, joint, -cents)).TransferAccountId);
    }

    [Fact]
    public async Task A_mark_that_was_wrong_gives_way_to_a_person()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var savings = await home.AddAsync(AccountKind.Savings);
        var cents = NewAmount();
        await CardPaymentAsync(home, joint, card, cents);
        var paid = await home.SpendAsync(joint, Day(2026, 1, 14), -cents, "Visa autopay");
        Assert.Equal(card.Id, paid.TransferAccountId);

        // The same amount reaches another account, and then the card too: two ways, so neither by itself.
        var received = await home.SpendAsync(savings, Day(2026, 1, 15), cents, "From joint");
        var refund = await home.SpendAsync(card, Day(2026, 1, 20), cents, "Payment");
        Assert.Equal(("", ""), (received.TransferAccountId, refund.TransferAccountId));
        var suggested = (await home.GetAsync<ListTransferSuggestionsResponse>("/v1/transfers:suggest")).Suggestions.Where(s => s.Outgoing.Id == paid.Id).Select(s => s.Incoming.Id);
        Assert.Equal(new[] { received.Id, refund.Id }.Order(), suggested.Order());
        var halves = await home.GetAsync<ListOtherHalvesResponse>($"/v1/transactions/{received.Id}/otherHalves");
        Assert.Contains(halves.Transactions, t => t.Id == paid.Id);

        var linked = await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
        Assert.Equal((savings.Id, TransferLinker.Person), (linked.Outgoing.TransferAccountId, linked.Outgoing.LinkedBy));
    }

    [Fact]
    public async Task What_a_person_undid_is_asked_about_but_never_confirmed_with_the_clear_ones_or_warned_of()
    {
        using var home = await CreateAsync(fixture);
        var card = await home.AddAsync(AccountKind.CreditCard);
        var everyday = await home.AddAsync();
        var mine = (await home.GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets.Single(b => b.PersonId == home.Alex.Id);
        var today = await TodayAsync(home, mine);
        var cents = NewAmount();
        var paid = await home.SpendAsync(everyday, today, -cents, "Card");
        var received = await home.SpendAsync(card, today, cents, "Payment");
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });
        await UnlinkAsync(home, paid);

        var suggestion = Assert.Single((await home.GetAsync<ListTransferSuggestionsResponse>("/v1/transfers:suggest")).Suggestions, s => s.Outgoing.Id == paid.Id);
        Assert.Equal((false, true), (suggestion.Unambiguous, suggestion.Undone));
        Assert.Equal(0, (await home.GetAsync<GetUnlinkedPaymentsResponse>($"/v1/transfers:unlinked?budget_id={mine.Id}")).Count);
        await home.PostAsync<LinkUnambiguousTransfersResponse>("/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        Assert.Empty((await home.ReadAsync(paid)).TransferAccountId);
    }

    [Fact]
    public async Task Removing_an_import_leaves_the_other_side_a_transfer_whoever_linked_it()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        var bank = await ImportAsync(home, joint, (8, 3, -cents, "Card"));
        await ImportAsync(home, card, (8, 3, cents, "Payment"));
        var (paid, received) = (await OneAsync(home, joint, -cents), await OneAsync(home, card, cents));
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        await home.RemoveImportAsync(bank);

        var left = await home.ReadAsync(received);
        Assert.Equal((joint.Id, "", TransferLinker.Person), (left.TransferAccountId, left.TransferTransactionId, left.LinkedBy));
        // Undone while it waits, it stays undone when the file comes again.
        await UnlinkAsync(home, left);
        Assert.Equal(0, (await ImportAsync(home, joint, (8, 3, -cents, "Card"))).LinkedCount);
        Assert.Empty((await home.ReadAsync(received)).TransferAccountId);
    }

    [Fact]
    public async Task A_category_a_person_chose_is_left_alone()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        await CardPaymentAsync(home, joint, card, cents);
        var category = await home.AddCategoryAsync();
        await home.SpendAsync(joint, Day(2026, 1, 14), -cents, "Visa autopay", category.Id);

        var done = await ImportAsync(home, card, (1, 14, cents, "Payment"));

        Assert.Equal(0, done.LinkedCount);
        Assert.Equal(category.Id, (await OneAsync(home, joint, -cents)).CategoryId);
    }

    [Fact]
    public async Task Two_at_once_link_a_payment_once()
    {
        using var home = await CreateAsync(fixture);
        var (joint, card) = await AccountsAsync(home);
        var cents = NewAmount();
        await CardPaymentAsync(home, joint, card, cents);

        var both = await Task.WhenAll(ImportAsync(home, joint, (1, 14, -cents, "Visa autopay")), ImportAsync(home, card, (1, 14, cents, "Payment")));

        Assert.Equal(2, both.Length);
        var (paid, received) = (await OneAsync(home, joint, -cents), await OneAsync(home, card, cents));
        Assert.Equal((received.Id, paid.Id), (paid.TransferTransactionId, received.TransferTransactionId));
    }

    [Fact]
    public async Task A_budget_says_what_unlinked_payments_may_have_wrong()
    {
        using var home = await CreateAsync(fixture);
        var card = await home.AddAsync(AccountKind.CreditCard);
        var everyday = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        var budgets = await home.GetAsync<ListBudgetsResponse>("/v1/budgets");
        var mine = budgets.Budgets.Single(b => b.PersonId == home.Alex.Id);
        var today = await TodayAsync(home, mine);
        var cents = NewAmount();
        // Given a category by a rule's kind of certainty would hide it; a person's word doesn't.
        var paid = await home.SpendAsync(everyday, today, -cents, "Card", "");
        await home.SpendAsync(card, today, cents, "Payment");

        var found = await home.GetAsync<GetUnlinkedPaymentsResponse>($"/v1/transfers:unlinked?budget_id={mine.Id}");

        Assert.Equal((1, cents, 0L, 2 * cents), (found.Count, found.TotalCents, found.SpendingCents, found.UnsortedCents));
        await home.PostAsync<CategoriseTransactionsResponse>("/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { paid.Id }, CategoryId = category.Id });
        found = await home.GetAsync<GetUnlinkedPaymentsResponse>($"/v1/transfers:unlinked?budget_id={mine.Id}");
        Assert.Equal((cents, cents), (found.SpendingCents, found.UnsortedCents));
        var incoming = await OneAsync(home, card, cents);
        await home.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = incoming.Id });
        Assert.Equal(0, (await home.GetAsync<GetUnlinkedPaymentsResponse>($"/v1/transfers:unlinked?budget_id={mine.Id}")).Count);
    }

    /// <summary>The budget's own start, which is this week's Monday for one just made.</summary>
    private static async Task<Google.Type.Date> TodayAsync(Household home, Budget budget) =>
        (await home.GetAsync<BudgetPeriod>($"/v1/budgets/{budget.Id}/period")).From;
}
