using System.Diagnostics;
using System.Net;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>What Prospera links from the transfers people confirmed, what it still leaves to them, and undoing it together.</summary>
[Collection(TimedCollection.Name)]
public class LearntTransferTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static long amounts = 5_100_000;

    /// <summary>An amount no other test uses, nor any near it.</summary>
    private static long NewAmount() => Interlocked.Add(ref amounts, 10);

    private static Task<LinkTransferResponse> LinkAsync(Household home, Transaction paid, Transaction received) =>
        home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

    private static Task<LinkedLot> LinkSureAsync(Household home, bool oneSide = false) =>
        home.PostAsync<LinkedLot>("/prospera/v1/transfers:linkLearnt", new LinkLearntTransfersRequest { OneSide = oneSide });

    private static async Task<int> UndoAsync(Household home, string token) =>
        (await home.PostAsync<UndoLinkedLotResponse>("/prospera/v1/transfers:undoLot", new UndoLinkedLotRequest { Token = token })).Count;

    /// <summary>What this test's transfers say. The tests share a database, and words that go to many accounts name none.</summary>
    private readonly string sent = "Sent " + string.Concat(Guid.NewGuid().ToString("N").Select(c => (char)(c <= '9' ? c - '0' + 'g' : c)));

    private async Task<(Transaction Paid, Transaction Received)> PairAsync(Household home, Account from, Account to, int month, int day, long cents, string? words = null) =>
        (await home.SpendAsync(from, Day(2026, month, day), -cents, words ?? sent), await home.SpendAsync(to, Day(2026, month, day), cents, "Deposit"));

    [Fact]
    public async Task What_a_person_links_teaches_those_like_it_however_old()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var older = await PairAsync(home, from, to, 1, 5, NewAmount());
        var cents = NewAmount();
        // Twice the same on one day: which is which changes nothing.
        var (one, two) = (await PairAsync(home, from, to, 1, 9, cents), await PairAsync(home, from, to, 1, 9, cents));
        var unlike = await PairAsync(home, from, await home.AddAsync(), 1, 12, NewAmount());
        var confirmed = await PairAsync(home, from, to, 2, 3, NewAmount());

        var answer = await LinkAsync(home, confirmed.Paid, confirmed.Received);

        Assert.Equal((3, 0), (answer.Followed.Count, answer.Followed.WaitingCount));
        Assert.Equal(TransferLinker.Person, answer.Outgoing.LinkedBy);
        var read = await home.ReadAsync(older.Paid);
        Assert.Equal((older.Received.Id, TransferLinker.Prospera, "goes there every time, last on 3 Feb"), (read.TransferTransactionId, read.LinkedBy, read.LinkedReason));
        Assert.Equal(2, new[] { (await home.ReadAsync(one.Paid)).TransferTransactionId, (await home.ReadAsync(two.Paid)).TransferTransactionId }.Where(id => id.Length > 0).Distinct().Count());
        Assert.Empty((await home.ReadAsync(unlike.Paid)).TransferAccountId);

        // What arrives later follows at once.
        var next = await PairAsync(home, from, to, 3, 3, NewAmount());
        Assert.Equal(next.Paid.Id, (await home.ReadAsync(next.Received)).TransferTransactionId);
    }

    [Fact]
    public async Task The_same_amount_on_through_three_accounts_is_followed()
    {
        using var home = await CreateAsync(fixture);
        var (pay, joint, savings) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var (first, second) = (await PairAsync(home, pay, joint, 1, 5, NewAmount(), "To joint"), await PairAsync(home, joint, savings, 1, 7, NewAmount(), "To savings"));
        await LinkAsync(home, first.Paid, first.Received);
        await LinkAsync(home, second.Paid, second.Received);
        var cents = NewAmount();

        var onward = await PairAsync(home, joint, savings, 2, 6, cents, "To savings");
        var there = await PairAsync(home, pay, joint, 2, 6, cents, "To joint");

        Assert.Equal(there.Received.Id, (await home.ReadAsync(there.Paid)).TransferTransactionId);
        Assert.Equal(onward.Received.Id, (await home.ReadAsync(onward.Paid)).TransferTransactionId);
    }

    [Fact]
    public async Task What_is_undone_sorted_or_goes_to_two_accounts_is_left_to_a_person()
    {
        using var home = await CreateAsync(fixture);
        var (from, to, other) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync());
        var category = await home.AddCategoryAsync();
        var sorted = await home.SpendAsync(from, Day(2026, 1, 5), -NewAmount(), sent, category.Id);
        await home.SpendAsync(to, Day(2026, 1, 5), -sorted.AmountCents, "Deposit");
        var (there, elsewhere) = (await PairAsync(home, from, to, 2, 3, NewAmount()), await PairAsync(home, from, other, 2, 4, NewAmount()));
        Assert.Null((await LinkAsync(home, there.Paid, there.Received)).Followed);
        await LinkAsync(home, elsewhere.Paid, elsewhere.Received);
        Assert.Empty((await home.ReadAsync(sorted)).TransferAccountId);

        // The words go to both, and both have the amount.
        var either = await PairAsync(home, from, to, 3, 3, NewAmount());
        if ((await home.ReadAsync(either.Paid)).TransferTransactionId.Length > 0) await home.PostAsync<Transaction>($"/prospera/v1/transactions/{either.Paid.Id}:unlinkTransfer", new UnlinkTransferRequest());
        var cents = NewAmount();
        await home.SpendAsync(to, Day(2026, 4, 3), cents, "Deposit");
        await home.SpendAsync(other, Day(2026, 4, 3), cents, "Deposit");
        var paid = await home.SpendAsync(from, Day(2026, 4, 3), -cents, sent);
        Assert.Empty(paid.TransferAccountId);

        // What was undone isn't made again, by itself or when asked.
        await LinkSureAsync(home);
        Assert.Empty((await home.ReadAsync(either.Paid)).TransferAccountId);
    }

    [Fact]
    public async Task A_refund_is_left_to_a_person()
    {
        using var home = await CreateAsync(fixture);
        var (from, card) = (await home.AddAsync(), await home.AddAsync(AccountKind.CreditCard));
        var known = await PairAsync(home, from, card, 1, 5, NewAmount());
        await LinkAsync(home, known.Paid, known.Received);
        var cents = NewAmount();
        await home.SpendAsync(card, Day(2026, 2, 1), -cents, "Harvey Homewares");
        var refund = await home.SpendAsync(card, Day(2026, 2, 4), cents, "Harvey Homewares");

        var paid = await home.SpendAsync(from, Day(2026, 2, 4), -cents, sent);

        Assert.Equal(("", ""), (paid.TransferTransactionId, (await home.ReadAsync(refund)).TransferTransactionId));
    }

    [Fact]
    public async Task One_side_waits_only_where_the_other_account_has_no_records()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        for (var month = 1; month <= 3; month++)
        {
            var pair = await PairAsync(home, from, to, month, 10, NewAmount());
            if ((await home.ReadAsync(pair.Paid)).TransferTransactionId.Length > 0) await home.PostAsync<Transaction>($"/prospera/v1/transactions/{pair.Paid.Id}:unlinkTransfer", new UnlinkTransferRequest());
            await LinkAsync(home, pair.Paid, pair.Received);
        }

        // The other account has records from 10 January to 10 March.
        var covered = await home.SpendAsync(from, Day(2026, 2, 20), -NewAmount(), sent);
        var after = await home.SpendAsync(from, Day(2026, 4, 10), -NewAmount(), sent);

        // Its words alone say it, so a person is shown it first.
        Assert.Empty(after.TransferAccountId);
        var asked = Assert.Single((await home.GetAsync<ListLearntTransfersResponse>("/prospera/v1/transfers:learnt")).Routes, r => r.FromAccountId == from.Id);
        Assert.Equal((1, 1, after.Id), (asked.Count, asked.WaitingCount, Assert.Single(asked.Waiting).Id));
        await LinkSureAsync(home, oneSide: true);
        after = await home.ReadAsync(after);
        Assert.Empty((await home.ReadAsync(covered)).TransferAccountId);
        Assert.Equal((to.Id, "", TransferLinker.Prospera, "goes there every time, last on 10 Mar"), (after.TransferAccountId, after.TransferTransactionId, after.LinkedBy, after.LinkedReason));
    }

    [Fact]
    public async Task The_page_counts_links_and_undoes_them_together()
    {
        await using var factory = fixture.OnNewDatabase();
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, factory, subject);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var category = await home.AddCategoryAsync();
        // "Confirm all" teaches without going on by itself, so what it taught is there to be asked for.
        var known = await PairAsync(home, from, to, 1, 5, NewAmount());
        await home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Two pairs that nothing looked at when they came.
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            foreach (var cents in new[] { NewAmount(), NewAmount() })
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
                    VALUES (gen_random_uuid(), {Guid.Parse(from.Id)}, DATE '2026-01-20', {-cents}, {sent}, {sent.ToUpperInvariant()}, 'None', '', 1),
                        (gen_random_uuid(), {Guid.Parse(to.Id)}, DATE '2026-01-20', {cents}, 'Deposit', 'DEPOSIT', 'None', '', 1)
                    """, Ct);
            }
        }

        var route = Assert.Single((await home.GetAsync<ListLearntTransfersResponse>("/prospera/v1/transfers:learnt")).Routes);
        Assert.Equal((from.Id, to.Id, 2, 0), (route.FromAccountId, route.ToAccountId, route.Count, route.WaitingCount));
        using var browser = await ProsperaFixture.PageClientAsync(factory, subject);
        var html = await browser.ReadPageAsync("/prospera/transfers");
        Assert.Contains("Link the 2 Prospera is sure of", html);

        using var linked = await browser.SendAsync(Pages.FormRequest(html, "/prospera/transfers/link-sure"), Ct);
        Assert.StartsWith("/prospera/transfers?sure=2&lot=", linked.Headers.Location!.OriginalString);
        Assert.Equal(2, (await home.TransactionsAsync(from)).Count(t => t.LinkedBy == TransferLinker.Prospera));
        html = await browser.ReadPageAsync(linked.Headers.Location.OriginalString);
        Assert.Contains("Prospera linked 2 transfers", html);
        Assert.DoesNotContain("Prospera is sure of", html);
        // It can still be undone once that page is left.
        var lots = await browser.ReadPageAsync("/prospera/transfers?show=linked");
        Assert.Contains(linked.Headers.Location.OriginalString.Split("lot=")[1], lots);
        Assert.Matches(@"When you asked for all it was sure of, \d+ \w+ \d{4}, \d+:\d\d", lots);

        using var undone = await browser.SendAsync(Pages.FormRequest(html, "/prospera/transfers/undo-lot"), Ct);
        Assert.Equal(HttpStatusCode.Redirect, undone.StatusCode);
        Assert.Equal("/prospera/transfers?undone=2", undone.Headers.Location!.OriginalString);
        Assert.Equal(1, (await home.TransactionsAsync(from)).Count(t => t.TransferAccountId.Length > 0));
        Assert.NotEmpty((await home.ReadAsync(known.Paid)).TransferTransactionId);
        // Neither are those made again, nor listed to undo.
        Assert.DoesNotContain("id=\"lots\"", await browser.ReadPageAsync("/prospera/transfers?show=linked"));
        Assert.Equal((0, ""), await LinkSureAsync(home) is var lot ? (lot.Count, lot.Token) : default);
    }

    [Fact]
    public async Task What_changed_since_is_left_when_a_lot_is_undone()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var (first, second) = (await PairAsync(home, from, to, 1, 5, NewAmount()), await PairAsync(home, from, to, 1, 6, NewAmount()));
        var confirmed = await PairAsync(home, from, to, 2, 3, NewAmount());
        var token = (await LinkAsync(home, confirmed.Paid, confirmed.Received)).Followed.Token;
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{first.Paid.Id}:unlinkTransfer", new UnlinkTransferRequest());
        await LinkAsync(home, first.Paid, first.Received);

        Assert.Equal(1, await UndoAsync(home, token));

        Assert.Equal(TransferLinker.Person, (await home.ReadAsync(first.Paid)).LinkedBy);
        Assert.Empty((await home.ReadAsync(second.Paid)).TransferAccountId);
        Assert.NotEmpty((await home.ReadAsync(confirmed.Paid)).TransferTransactionId);
        Assert.Equal(0, await UndoAsync(home, token));
    }

    /// <summary>What a person says of one, for the others too: money from Sam into the joint account, whose own account isn't here.</summary>
    [Fact]
    public async Task Money_from_a_persons_account_that_is_not_here_is_theirs_and_waits_for_its_file()
    {
        await using var factory = fixture.OnNewDatabase();
        var subject = ProsperaFixture.NewSubject();
        using var home = await CreateAsync(fixture, factory, subject);
        var joint = await home.AddAsync(home.NewJointAccount());
        var category = await home.AddCategoryAsync();
        var (today, paid) = (DateOnly.FromDateTime(DateTime.UtcNow), new List<Transaction>());
        Google.Type.Date On(int daysAgo) => Day(today.AddDays(-daysAgo).Year, today.AddDays(-daysAgo).Month, today.AddDays(-daysAgo).Day);
        var amounts = new List<long>();
        foreach (var ago in new[] { 60, 40, 20 })
        {
            amounts.Add(NewAmount());
            paid.Add(await home.SpendAsync(joint, On(ago), amounts[^1], "Sam house"));
        }

        var sorted = await home.SpendAsync(joint, On(30), NewAmount(), "Sam house", category.Id);
        var other = await home.SpendAsync(joint, On(30), NewAmount(), "Interest");
        using var browser = await ProsperaFixture.PageClientAsync(factory, subject);
        var address = $"/prospera/transactions/{paid[^1].Id}/transfer";
        var html = await browser.ReadPageAsync(address);
        Assert.Contains($"{home.Sam.DisplayName}'s account, not in Prospera yet", WebUtility.HtmlDecode(html));
        Assert.Contains("2 others that say the same", html);

        using var marked = await browser.SendAsync(Pages.FormRequest(html, address, ("account_id", $"person:{home.Sam.Id}"), ("alike", "true")), Ct);

        Assert.Equal(HttpStatusCode.Redirect, marked.StatusCode);
        Assert.Contains("alike=2&lot=", marked.Headers.Location!.OriginalString);
        var account = Assert.Single((await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts, a => a.OnlyAName);
        Assert.Equal((home.Sam.Id, 0L, today.AddDays(-60)), (Assert.Single(account.Owners).PersonId, account.OpeningBalanceCents, new DateOnly(account.OpeningDate.Year, account.OpeningDate.Month, account.OpeningDate.Day)));
        foreach (var row in paid)
        {
            // Only the one that was answered is the person's word, and teaches.
            var read = await home.ReadAsync(row);
            Assert.Equal((account.Id, "", row == paid[^1] ? TransferLinker.Person : TransferLinker.Prospera), (read.TransferAccountId, read.TransferTransactionId, read.LinkedBy));
        }

        Assert.Empty((await home.ReadAsync(sorted)).TransferAccountId);
        Assert.Empty((await home.ReadAsync(other)).TransferAccountId);
        // It counts as put in, and nothing says that an account which is only a name is late or short.
        var budget = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE budgets SET start_week = {today.AddDays(-91 - (((int)today.DayOfWeek + 6) % 7))}", Ct);
        }

        var lines = (await home.GetAsync<ListBudgetLinesResponse>($"/prospera/v1/budgets/{budget.Id}/lines?view=BUDGET_VIEW_MONTH&date.year={today.AddDays(-20).Year}&date.month={today.AddDays(-20).Month}&date.day={today.AddDays(-20).Day}")).Lines;
        Assert.Equal(LineKind.ContributionIn, lines.Single(l => l.TransactionId == paid[^1].Id).Kind);
        Assert.Empty((await home.GetAsync<ListMissingSidesResponse>("/prospera/v1/transfers:missing")).Missing);

        // One answer isn't enough to take the next by its words alone, and another person's answer finds the same account.
        amounts.Add(NewAmount());
        paid.Add(await home.SpendAsync(joint, On(5), amounts[^1], "Sam house"));
        Assert.Empty(paid[^1].TransferAccountId);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid[^1].Id}:markTransfer", new MarkTransferToAccountRequest { PersonId = home.Sam.Id });
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{other.Id}:markTransfer", new MarkTransferToAccountRequest { PersonId = home.Sam.Id });
        Assert.Equal(account.Id, (await home.ReadAsync(other)).TransferAccountId);

        // Their file comes later, and every side that waited has its other.
        var text = string.Concat(paid.Zip(amounts).Select(p => FormattableString.Invariant($"{p.First.Date.Day:00}/{p.First.Date.Month:00}/{p.First.Date.Year},{-p.Second / 100m:0.00},House money\n")));
        var draft = await home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = Google.Protobuf.ByteString.CopyFromUtf8("Date,Amount,Description\n" + text) });
        var done = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        Assert.Equal(4, done.LinkedCount);
        foreach (var row in paid) Assert.NotEmpty((await home.ReadAsync(row)).TransferTransactionId);
        Assert.False((await home.AccountAsync(account.Id)).OnlyAName);
    }

    [Fact]
    public async Task What_was_marked_before_the_records_of_an_account_that_was_only_a_name_is_not_missing()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var joint = await home.AddAsync(home.NewJointAccount());
        // The oldest transaction there is isn't one of Sam's, and an older one still comes after the account began.
        await home.SpendAsync(joint, Day(2026, 3, 2), -NewAmount(), "Groceries");
        var paid = await home.SpendAsync(joint, Day(2026, 4, 10), NewAmount(), "Sam house");
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid.Id}:markTransfer", new MarkTransferToAccountRequest { PersonId = home.Sam.Id });
        await home.SpendAsync(joint, Day(2026, 1, 20), -NewAmount(), "Groceries");
        var theirs = Assert.Single((await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts, a => a.OnlyAName);

        await home.SpendAsync(theirs, Day(2026, 5, 10), -NewAmount(), "Fuel");
        Assert.Empty((await home.GetAsync<ListMissingSidesResponse>("/prospera/v1/transfers:missing")).Missing);

        // From where their records begin, one without its other side is.
        var later = await home.SpendAsync(joint, Day(2026, 5, 20), NewAmount(), "Sam house");
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{later.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = theirs.Id });
        Assert.Equal(later.Id, Assert.Single((await home.GetAsync<ListMissingSidesResponse>("/prospera/v1/transfers:missing")).Missing).TransactionId);
    }

    /// <summary>$650 a week from Sam's account that isn't here: $390 of it recurs and $260 is sent by hand. None of it can leave a balance nobody knows.</summary>
    [Fact]
    public async Task A_forecast_takes_money_from_an_account_that_is_not_here_as_from_outside()
    {
        var today = new DateOnly(2026, 12, 28);
        await using var factory = fixture.OnNewDatabase(today);
        using var home = await CreateAsync(fixture, factory);
        var joint = await home.AddAsync(home.NewJointAccount(opening: 1_000_00));
        for (var day = new DateOnly(2026, 9, 30); day < today; day = day.AddDays(7))
        {
            var sent = await home.SpendAsync(joint, Day(day.Year, day.Month, day.Day), 260_00, "Sam extra");
            await home.PostAsync<Transaction>($"/prospera/v1/transactions/{sent.Id}:markTransfer", new MarkTransferToAccountRequest { PersonId = home.Sam.Id });
        }

        await home.SpendAsync(joint, Day(2026, 12, 27), -1);
        var sams = Assert.Single((await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts, a => a.OnlyAName);
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Sam house", Kind = RecurringKind.Transfer, AccountId = sams.Id, OtherAccountId = joint.Id, AmountCents = -390_00, Frequency = Frequency.Weekly, FirstDue = Day(2026, 9, 30), MatchText = "Sam house",
        });
        for (var day = new DateOnly(2026, 9, 30); day < today; day = day.AddDays(7)) Assert.Equal(sams.Id, (await home.SpendAsync(joint, Day(day.Year, day.Month, day.Day), 390_00, "Sam house")).TransferAccountId);

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

        Assert.DoesNotContain(run.Accounts, a => a.Id == sams.Id);
        Assert.Equal(260_00, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.TransfersFromHistory && g.WeeklyCents > 0).WeeklyCents);
        Assert.Contains(run.Gaps, g => g.Name == "Sam house" && g.Message.Contains("taken as money from outside", StringComparison.Ordinal));
        // January has four Mondays and four Wednesdays.
        Assert.Equal(4 * (260_00 + 390_00), run.Points[2].MoneyInCents);
        Assert.DoesNotContain(run.Warnings, w => w.Kind == ForecastWarningKind.Shortfall && w.AccountId == sams.Id);
    }

    [Fact]
    public async Task The_others_are_left_where_the_account_has_records_without_them_and_undone_together()
    {
        using var home = await CreateAsync(fixture);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        await home.SpendAsync(to, Day(2026, 1, 1), -NewAmount(), "Opening day");
        await home.SpendAsync(to, Day(2026, 3, 1), -NewAmount(), "Lunch");
        var covered = await home.SpendAsync(from, Day(2026, 2, 1), -NewAmount(), sent);
        var later = await home.SpendAsync(from, Day(2026, 4, 1), -NewAmount(), sent);
        var said = await home.SpendAsync(from, Day(2026, 5, 1), -NewAmount(), sent);
        Assert.Equal([later.Id, covered.Id], (await home.GetAsync<ListAlikeTransactionsResponse>($"/prospera/v1/transactions/{said.Id}/alike")).Transactions.Select(t => t.Id));
        Assert.Equal([later.Id], (await home.GetAsync<ListAlikeTransactionsResponse>($"/prospera/v1/transactions/{said.Id}/alike?account_id={to.Id}")).Transactions.Select(t => t.Id));

        var answer = await home.PostAsync<MarkTransferToAccountResponse>($"/prospera/v1/transactions/{said.Id}:markTransfers", new MarkTransferToAccountRequest { AccountId = to.Id, Alike = true });

        Assert.Equal((1, 1), (answer.Followed.Count, answer.Followed.WaitingCount));
        Assert.Empty((await home.ReadAsync(covered)).TransferAccountId);
        Assert.Equal(to.Id, (await home.ReadAsync(later)).TransferAccountId);
        Assert.Equal(1, await UndoAsync(home, answer.Followed.Token));
        Assert.Empty((await home.ReadAsync(later)).TransferAccountId);
        Assert.Equal(to.Id, (await home.ReadAsync(said)).TransferAccountId);

        // It was said of the wrong account, so it can be said again of another.
        var right = await home.AddAsync();
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{said.Id}:unlinkTransfer", new UnlinkTransferRequest());
        answer = await home.PostAsync<MarkTransferToAccountResponse>($"/prospera/v1/transactions/{said.Id}:markTransfers", new MarkTransferToAccountRequest { AccountId = right.Id, Alike = true });
        Assert.Equal(2, answer.Followed.Count);
        Assert.Equal(right.Id, (await home.ReadAsync(later)).TransferAccountId);
    }

    [Fact]
    public async Task What_was_there_before_waits_for_someone_to_ask_and_what_arrives_can_be_undone_together()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var (old, known) = (await PairAsync(home, from, to, 1, 3, NewAmount()), await PairAsync(home, from, to, 1, 9, NewAmount()));
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = known.Paid.Id, InId = known.Received.Id, OnlyThese = true });

        var next = await PairAsync(home, from, to, 2, 9, NewAmount());

        Assert.Empty((await home.ReadAsync(old.Paid)).TransferTransactionId);
        Assert.Equal(next.Received.Id, (await home.ReadAsync(next.Paid)).TransferTransactionId);
        var lot = Assert.Single((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots);
        Assert.Equal((1, 0, LinkedLotOrigin.Arrived), (lot.Count, lot.WaitingCount, lot.Origin));
        Assert.Equal(1, await UndoAsync(home, lot.Token));
        Assert.Empty((await home.ReadAsync(next.Paid)).TransferTransactionId);
        Assert.Empty((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots);
    }

    [Fact]
    public async Task A_marked_side_is_not_given_what_always_came_from_another_account()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (everyday, robins, rainy) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        async Task ConfirmAsync(Account from, string paid, string got, int day)
        {
            var cents = NewAmount();
            await LinkAsync(home, await home.SpendAsync(from, Day(2026, 1, day), -cents, paid), await home.SpendAsync(rainy, Day(2026, 1, day), cents, got));
        }

        await ConfirmAsync(everyday, "To rainy", "From everyday", 5);
        await ConfirmAsync(robins, "Rainy please", "From robin", 7);
        var cents = NewAmount();
        // Here before the mark, so nothing takes it as it arrives.
        var other = await home.SpendAsync(rainy, Day(2026, 2, 5), cents, "From robin");
        var marked = await home.SpendAsync(everyday, Day(2026, 2, 5), -cents, "To rainy");
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{marked.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = rainy.Id });

        await LinkSureAsync(home);
        await ConfirmAsync(everyday, "To rainy", "From everyday", 9);

        Assert.Empty((await home.ReadAsync(other)).TransferAccountId);
        marked = await home.ReadAsync(marked);
        Assert.Equal((rainy.Id, ""), (marked.TransferAccountId, marked.TransferTransactionId));
    }

    [Fact]
    public async Task Once_a_person_joins_a_marked_side_to_plain_words_the_next_is_completed_by_itself()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (first, second, to) = (await home.AddAsync(), await home.AddAsync(), await home.AddAsync(AccountKind.Savings));
        var known = await PairAsync(home, first, to, 1, 5, NewAmount(), "One way");
        await LinkAsync(home, known.Paid, known.Received);

        // "Deposit" has only ever come from the first account, so a person says it can come from this one too.
        var marked = await MarkAsync("2026-02-05");
        var came = await home.SpendAsync(to, Day(2026, 2, 5), -marked.AmountCents, "Deposit");
        Assert.Empty(came.TransferTransactionId);
        await LinkAsync(home, marked, came);
        Assert.Equal(marked.Id, (await home.ReadAsync(came)).TransferTransactionId);

        var next = await MarkAsync("2026-03-05");
        Assert.Equal(next.Id, (await home.SpendAsync(to, Day(2026, 3, 5), -next.AmountCents, "Deposit")).TransferTransactionId);

        async Task<Transaction> MarkAsync(string on)
        {
            var day = DateOnly.Parse(on, System.Globalization.CultureInfo.InvariantCulture);
            var paid = await home.SpendAsync(second, Day(day.Year, day.Month, day.Day), -NewAmount(), "Other way");
            await home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = to.Id });
            return paid;
        }
    }

    [Fact]
    public async Task A_persons_mark_waits_again_when_what_came_for_it_is_undone_and_what_came_teaches_nothing()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var cents = NewAmount();
        var marked = await home.SpendAsync(from, Day(2026, 1, 5), -cents, sent);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{marked.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = to.Id });
        var came = await home.SpendAsync(to, Day(2026, 1, 5), cents, "Salary Acme");
        Assert.Equal(marked.Id, came.TransferTransactionId);

        // Pay isn't a transfer because one of it came on the day for one.
        var (gift, pay) = (await home.SpendAsync(from, Day(2026, 2, 5), -NewAmount(), "Mia"), (Transaction?)null);
        pay = await home.SpendAsync(to, Day(2026, 2, 5), -gift.AmountCents, "Salary Acme");
        Assert.Empty(pay.TransferTransactionId);

        var lot = Assert.Single((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots);
        Assert.Equal(1, await UndoAsync(home, lot.Token));
        marked = await home.ReadAsync(marked);
        Assert.Equal((to.Id, "", TransferLinker.Person), (marked.TransferAccountId, marked.TransferTransactionId, marked.LinkedBy));
        Assert.Empty((await home.ReadAsync(came)).TransferAccountId);
    }

    [Theory]
    [InlineData("Transfer to 8001", false)]
    [InlineData("Transfer to 3333", true)]
    [Setting("prospera.mark_one_side")]
    public async Task Another_number_is_another_place_and_a_bill_is_no_transfer(string words, bool goes)
    {
        await using var factory = fixture.OnNewDatabase(chosen: ("Prospera:Transfers:MarkOneSide", "true"));
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        for (var month = 1; month <= 3; month++)
        {
            var sent = await home.SpendAsync(from, Day(2026, month, 10), -NewAmount(), "Transfer to 3333");
            if (sent.TransferAccountId.Length == 0) await home.PostAsync<Transaction>($"/prospera/v1/transactions/{sent.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = to.Id });
        }

        Assert.Equal(goes ? to.Id : "", (await home.SpendAsync(from, Day(2026, 4, 10), -NewAmount(), words)).TransferAccountId);

        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Rent", Kind = RecurringKind.Bill, AccountId = from.Id, AmountCents = -500_00, CategoryId = (await home.AddCategoryAsync()).Id, Frequency = Frequency.Monthly, FirstDue = Day(2026, 5, 10), MatchText = "Transfer to 3333",
        });
        await home.SpendAsync(from, Day(2026, 5, 10), -500_00, "Transfer to 3333");
        Assert.Empty((await home.SpendAsync(from, Day(2026, 5, 20), -NewAmount(), "Transfer to 3333")).TransferAccountId);
    }

    [Fact]
    [Setting("prospera.link_both_sides")]
    public async Task Off_links_nothing_by_itself_but_what_someone_marked()
    {
        await using var factory = fixture.OnNewDatabase(chosen: ("Prospera:Transfers:LinkBothSides", "false"));
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Savings", Kind = RecurringKind.Transfer, AccountId = from.Id, OtherAccountId = to.Id, AmountCents = 77_00, Frequency = Frequency.Monthly, FirstDue = Day(2026, 4, 10), MatchText = "Put away",
        });
        var known = await PairAsync(home, from, to, 1, 9, NewAmount());
        Assert.Equal(0, (await LinkAsync(home, known.Paid, known.Received)).Followed?.Count ?? 0);

        var (next, due) = (await PairAsync(home, from, to, 2, 9, NewAmount()), await PairAsync(home, from, to, 4, 10, 77_00, "Put away"));
        Assert.Empty((await home.ReadAsync(next.Paid)).TransferAccountId);
        Assert.Empty((await home.ReadAsync(due.Paid)).TransferAccountId);

        var marked = await home.SpendAsync(from, Day(2026, 3, 9), -5_55, "Anything");
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{marked.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = to.Id });
        Assert.Equal(marked.Id, (await home.SpendAsync(to, Day(2026, 3, 9), 5_55, "Deposit")).TransferTransactionId);
        // Asked, it does.
        Assert.True((await LinkSureAsync(home)).Count >= 1);
        Assert.NotEmpty((await home.ReadAsync(next.Paid)).TransferTransactionId);
    }

    /// <summary>An older version of Prospera knows nothing of lots, and leaves the lot's id on what a person links with it.</summary>
    [Fact]
    public async Task A_persons_own_link_is_never_a_lots_to_undo_whatever_an_older_version_left()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var known = await PairAsync(home, from, to, 1, 9, NewAmount());
        await LinkAsync(home, known.Paid, known.Received);
        var next = await PairAsync(home, from, to, 2, 9, NewAmount());
        var token = Assert.Single((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots).Token;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync($"UPDATE transactions SET linked_by = 'Person' WHERE link_lot_id IS NOT NULL", Ct);
        }

        Assert.Empty((await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots")).Lots);
        Assert.Equal(0, await UndoAsync(home, token));
        Assert.Equal(next.Received.Id, (await home.ReadAsync(next.Paid)).TransferTransactionId);
    }

    [Fact]
    public async Task Every_lot_can_be_found_however_old()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        var known = await PairAsync(home, from, to, 1, 1, NewAmount());
        await LinkAsync(home, known.Paid, known.Received);
        for (var day = 1; day <= 12; day++) await PairAsync(home, from, to, 2, day, NewAmount());

        var first = await home.GetAsync<ListLinkedLotsResponse>("/prospera/v1/transfers:lots");
        var second = await home.GetAsync<ListLinkedLotsResponse>($"/prospera/v1/transfers:lots?page_token={first.NextPageToken}");

        Assert.Equal((10, 2, ""), (first.Lots.Count, second.Lots.Count, second.NextPageToken));
        Assert.Equal(12, first.Lots.Concat(second.Lots).Select(l => l.Token).Distinct().Count());
    }

    [Theory]
    [InlineData("1-999999999")]
    [InlineData("")]
    [InlineData("0198c5a0-0000-7000-8000-000000000001")]
    public async Task Only_a_lot_can_be_undone(string token)
    {
        using var home = await CreateAsync(fixture);
        using var refused = await home.Client.PostAsync("/prospera/v1/transfers:undoLot", new StringContent($"{{\"token\":\"{token}\"}}", System.Text.Encoding.UTF8, "application/json"), Ct);
        Assert.True(refused.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, refused.StatusCode.ToString());
    }

    [Fact]
    public async Task Thousands_are_found_quickly_without_statistics()
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var (from, to) = (await home.AddAsync(), await home.AddAsync());
        await home.SpendAsync(from, Day(2026, 1, 5), -7, sent + " 90001");
        await home.SpendAsync(to, Day(2026, 1, 5), 7, "Deposit 90001");
        await home.PostAsync<LinkUnambiguousTransfersResponse>("/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        await home.GetAsync<ListLearntTransfersResponse>("/prospera/v1/transfers:learnt");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Foyer.Tests.TheApp.AsTheOwner(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>(), scope.ServiceProvider, "prospera");
        await db.Database.ExecuteSqlAsync($"ALTER TABLE transactions SET (autovacuum_enabled = false)", Ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), CASE side WHEN 0 THEN {Guid.Parse(from.Id)} ELSE {Guid.Parse(to.Id)} END, DATE '2024-01-02' + i % 700,
                CASE WHEN side = 0 THEN -(100000 + i) WHEN i < 400 THEN 100000 + i ELSE 900000 + i END,
                CASE WHEN side = 0 THEN {sent}::text || ' ' ELSE 'Deposit ' END || i, CASE WHEN side = 0 THEN {sent.ToUpperInvariant()}::text || ' ' ELSE 'DEPOSIT ' END || i, 'None', '', 1
            FROM generate_series(0, 3999) i, generate_series(0, 1) side
            """, Ct);

        var watch = Stopwatch.StartNew();
        Assert.Equal(400, (await home.GetAsync<ListLearntTransfersResponse>("/prospera/v1/transfers:learnt")).Routes.Sum(r => r.Count));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"listing took {watch.Elapsed.TotalSeconds:0.0} s");
        watch.Restart();
        Assert.Equal(400, (await LinkSureAsync(home)).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"linking took {watch.Elapsed.TotalSeconds:0.0} s");
    }
}
