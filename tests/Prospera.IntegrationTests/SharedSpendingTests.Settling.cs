using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// One payment from the joint account for several purchases on a card of one's own. On Sam's card are $86.20, $64.90, $61.37, $18.50, $42.00 and $129.95, and
/// only the first three come to the $212.47 that arrives on 11 December.
/// </summary>
public partial class SharedSpendingTests
{
    private const long Paid = 212_47;

    private sealed record Bill(Month Month, List<Transaction> Purchases, Transaction Payment) : IAsyncDisposable
    {
        public ProsperaApiClient Api => Month.Api;
        public string[] First3 => [.. Purchases.Take(3).Select(p => p.Id)];
        public async Task<CardPayment> ReadAsync(bool older = false) => await Api.GetCardPaymentAsync(Payment.Id, older, Ct);
        public ValueTask DisposeAsync() => Month.DisposeAsync();
    }

    private async Task<Bill> BillAsync(params (int Day, long Cents, string What)[] more)
    {
        var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        var bought = new List<Transaction>();
        foreach (var (day, cents, what) in new[] { (1, 86_20L, "Grocer"), (3, 64_90, "Chemist"), (4, 61_37, "Fuel"), (5, 18_50, "Lunch"), (7, 42_00, "Books"), (9, 129_95, "Shoes") }.Concat(more))
        {
            bought.Add(await month.Home.SpendAsync(month.SamCard, Day(2026, 12, day), -cents, what));
        }

        var paid = await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), Paid);
        return new(month, bought, paid.Incoming);
    }

    private static async Task<SettlePurchasesResponse> SettleAsync(Bill bill, params string[] ids) =>
        await bill.Api.SettlePurchasesAsync(new() { Id = bill.Payment.Id, Version = (await bill.ReadAsync()).Version, TransactionIds = { ids } }, Ct);

    [Fact]
    public async Task The_only_purchases_that_come_to_a_payment_are_settled_by_it()
    {
        await using var bill = await BillAsync();

        var payments = await bill.Api.ListCardPaymentsAsync(ct: Ct);

        var settled = Assert.Single(payments.Settled);
        Assert.Equal((SettledHow.Prospera, BudgetScene.Joint, 0), (settled.How, settled.ForBudgetId, payments.WaitingCount));
        Assert.Equal(bill.First3, settled.Purchases.Select(p => p.TransactionId));
        var row = await bill.Month.Home.ReadAsync(bill.Purchases[0]);
        Assert.Equal((BudgetScene.Joint, ForReason.Payment, bill.Payment.Id), (row.CountsForBudgetId, row.ForReason, row.SettledById));
        // $80.00 before it started was tapped Household; the three are bought for the household and paid back by the same payment.
        Assert.Equal(80_00, await OwedToAsync(bill.Month, bill.Month.Sam));
        // The household spent them, once: Sam doesn't.
        var joint = await bill.Month.Scene.MonthAsync(date: Day(2026, 12, 15));
        Assert.Equal(Paid, joint.UnsortedCents);
        Assert.Equal(0, joint.ContributionsInActualCents);
        Assert.Equal(18_50 + 42_00 + 129_95, (await bill.Month.Scene.MonthAsync(bill.Month.Sam, Day(2026, 12, 15))).UnsortedCents);
        Assert.Contains(await bill.Month.Home.ChangesAsync(bill.Payment.Id), c => c.Action == "settled");
    }

    [Fact, Foyer.Tests.Setting("prospera.settle_before"), Foyer.Tests.Setting("prospera.settle_older"), Foyer.Tests.Setting("prospera.settle_after")]
    public async Task Purchases_are_looked_for_as_many_days_away_as_chosen()
    {
        await using var bill = await BillAsync((15, 7_77, "Kiosk"));
        await bill.Api.UndoSettlingAsync(bill.Payment.Id, Ct);
        // The first of the three is 10 days before the payment.
        Assert.Equal(1, (await bill.ReadAsync()).SetCount);

        await ChooseAsync("settle_before", "9");

        Assert.Equal(0, (await bill.ReadAsync()).SetCount);
        Assert.DoesNotContain(bill.Purchases[0].Id, await OlderAsync(older: false));

        // Four days after it, so only once that is chosen. Older ones are asked for by a person.
        Assert.Contains(bill.Purchases[0].Id, await OlderAsync());
        Assert.DoesNotContain(bill.Purchases[^1].Id, await OlderAsync());
        await ChooseAsync("settle_after", "4");
        Assert.Contains(bill.Purchases[^1].Id, await OlderAsync());

        // Sharing began 30 days before this one, and it says when what was bought before that is left out.
        var later = (await bill.Month.Scene.TransferAsync(bill.Month.Scene.Everyday, bill.Month.SamCard, Day(2026, 12, 23), 5_55)).Incoming.Id;
        Assert.NotNull((await bill.Api.GetCardPaymentAsync(later, true, Ct)).NothingBefore);
        await ChooseAsync("settle_older", "30");
        Assert.Null((await bill.Api.GetCardPaymentAsync(later, true, Ct)).NothingBefore);

        async Task ChooseAsync(string setting, string value) => (await bill.Month.Home.Client.PutAsJsonAsync("/v1/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();
        async Task<string[]> OlderAsync(bool older = true) => [.. (await bill.ReadAsync(older)).Purchases.Select(p => p.TransactionId)];
    }

    [Fact]
    public async Task Undone_it_stays_undone_and_a_person_can_choose_others()
    {
        await using var bill = await BillAsync();
        await bill.Api.UndoSettlingAsync(bill.Payment.Id, Ct);

        // Something new on the card has every payment near it looked at again.
        await bill.Month.Home.SpendAsync(bill.Month.SamCard, Day(2026, 12, 10), -7_77, "Kiosk");
        var waiting = Assert.Single((await bill.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);
        Assert.Equal((1, true, SettledHow.Unspecified), (waiting.SetCount, waiting.AllSearched, waiting.How));
        var counted = await bill.Api.ListCardPaymentsAsync(countOnly: true, Ct);
        // Which one it is, so that Foyer's bell knows a new one from one somebody cleared.
        Assert.Equal((1, bill.Payment.Id), (counted.WaitingCount, counted.NewestWaitingId));
        Assert.Equal(bill.Month.Sam, (await bill.Month.Home.ReadAsync(bill.Purchases[0])).CountsForBudgetId);

        Assert.Equal(2, (await SettleAsync(bill, bill.Purchases[1].Id, bill.Purchases[5].Id)).Count);

        var settled = Assert.Single((await bill.Api.ListCardPaymentsAsync(ct: Ct)).Settled);
        Assert.Equal((SettledHow.Person, 194_85), (settled.How, settled.Purchases.Sum(p => p.Cents)));
        await bill.Api.UndoSettlingAsync(bill.Payment.Id, Ct);
        await SettleAsync(bill);
        Assert.Equal(SettledHow.None, (await bill.ReadAsync()).How);
        Assert.Equal(0, (await bill.Api.ListCardPaymentsAsync(ct: Ct)).WaitingCount);
    }

    /// <summary>$148.10 and $64.37 come to it as well.</summary>
    [Fact]
    public async Task With_two_ways_to_the_total_a_person_chooses()
    {
        await using var bill = await BillAsync((6, 148_10, "Garden"), (6, 64_37, "Pet shop"));

        var waiting = Assert.Single((await bill.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);

        Assert.Equal((2, true), (waiting.SetCount, waiting.AllSearched));
        // Nothing was bought between those two, so they come first.
        Assert.Equal([bill.Purchases[6].Id, bill.Purchases[7].Id], waiting.Sets[0].TransactionIds.OrderBy(id => id == bill.Purchases[7].Id));
        Assert.Equal(bill.Month.Sam, (await bill.Month.Home.ReadAsync(bill.Purchases[0])).CountsForBudgetId);
        await SettleAsync(bill, [.. waiting.Sets[0].TransactionIds]);
        Assert.Equal(BudgetScene.Joint, (await bill.Month.Home.ReadAsync(bill.Purchases[6])).CountsForBudgetId);
    }

    [Fact]
    public async Task Two_people_at_once_settle_a_payment_once_and_no_purchase_twice()
    {
        await using var bill = await BillAsync((6, 148_10, "Garden"), (6, 64_37, "Pet shop"));
        // A second payment, which could be for the same.
        var other = await bill.Month.Scene.TransferAsync(bill.Month.Scene.Everyday, bill.Month.SamCard, Day(2026, 12, 12), 300_00);
        var version = (await bill.ReadAsync()).Version;
        var second = (await bill.Api.GetCardPaymentAsync(other.Incoming.Id, false, Ct)).Version;

        async Task<bool> TryAsync(string payment, uint at, params string[] ids)
        {
            try
            {
                await bill.Api.SettlePurchasesAsync(new() { Id = payment, Version = at, TransactionIds = { ids } }, Ct);
                return true;
            }
            catch (Exception e) when (e is ApiStaleException or ApiPreconditionException)
            {
                return false;
            }
        }

        var done = await Task.WhenAll(TryAsync(bill.Payment.Id, version, bill.First3), TryAsync(bill.Payment.Id, version, bill.Purchases[6].Id, bill.Purchases[7].Id),
            TryAsync(other.Incoming.Id, second, bill.First3), TryAsync(other.Incoming.Id, second, bill.Purchases[6].Id));

        Assert.InRange(done.Count(d => d), 1, 2);
        Assert.False(done[0] && done[1]);
        Assert.False(done[2] && done[3]);
        var settled = (await bill.Api.ListCardPaymentsAsync(ct: Ct)).Settled.SelectMany(p => p.Purchases).Select(p => p.TransactionId).ToList();
        Assert.Equal(settled.Distinct().Count(), settled.Count);
    }

    [Fact]
    public async Task What_changes_a_payment_or_its_purchases_takes_it_back()
    {
        await using var bill = await BillAsync();
        var (home, purchase) = (bill.Month.Home, await bill.Month.Home.ReadAsync(bill.Purchases[0]));

        // Another amount isn't the sum any more.
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/prospera/v1/transactions/{purchase.Id}", new UpdateTransactionRequest
        {
            Version = purchase.Version, Date = purchase.Date, AmountCents = -90_00, Description = purchase.Description,
        });
        Assert.Equal(SettledHow.Unspecified, (await bill.ReadAsync()).How);
        Assert.Empty((await home.ReadAsync(bill.Purchases[1])).SettledById);

        // Deleting one does the same, and so does parting the transfer.
        await SettleAsync(bill, bill.Purchases[1].Id, bill.Purchases[2].Id);
        using var gone = await home.DeleteRawAsync($"/prospera/v1/transactions/{bill.Purchases[1].Id}");
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        Assert.Empty((await home.ReadAsync(bill.Purchases[2])).SettledById);
        await SettleAsync(bill, bill.Purchases[2].Id);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{bill.Payment.Id}:unlinkTransfer", new UnlinkTransferRequest());
        Assert.Empty((await home.ReadAsync(bill.Purchases[2])).SettledById);
        await Assert.ThrowsAsync<Foyer.ApiNotFoundException>(() => bill.ReadAsync());
    }

    /// <summary>The card's file comes first, and the joint account's a day later. $100.00 of a purchase was refunded, so $230.00 less $100.00 and $12.34 was paid.</summary>
    [Fact]
    public async Task Imported_in_either_order_and_with_a_refund_it_is_settled()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        // They were linked by hand before, so Prospera links the next.
        var (left, arrived) = (await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 11, 24), -31_13, "Transfer to card"), await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 24), 31_13, "Payment received"));
        var before = (await month.Api.LinkTransferAsync(new() { OutId = left.Id, InId = arrived.Id }, Ct)).Incoming;
        await month.Api.SettlePurchasesAsync(new() { Id = before.Id, Version = before.Version }, Ct);
        var cards = await FileAsync(month.SamCard, "03/12/2026,-230.00,Shoes", "05/12/2026,100.00,Shoes refund", "06/12/2026,-12.34,Bakery", "07/12/2026,-55.55,Books", "11/12/2026,142.34,Payment received");
        Assert.Equal(1, (await month.Api.ListCardPaymentsAsync(ct: Ct)).SettledCount);
        var file = await FileAsync(month.Scene.Everyday, "10/12/2026,-142.34,Transfer to card");

        var settled = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled, p => p.How == SettledHow.Prospera);
        Assert.Equal([230_00, -100_00, 12_34], settled.Purchases.Select(p => p.Cents));

        // Without the joint account's file it is a payment still, waiting for its other side.
        await month.Home.RemoveImportAsync(file);
        Assert.Equal(3, (await month.Home.TransactionsAsync(month.SamCard)).Count(t => t.SettledById == settled.Id));
        await month.Home.RemoveImportAsync(cards);
        Assert.DoesNotContain((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled, p => p.How == SettledHow.Prospera);

        async Task<Import> FileAsync(Account account, params string[] rows)
        {
            var draft = await month.Home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
            {
                AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n" + string.Join('\n', rows) + "\n"),
            });
            return await month.Home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        }
    }

    /// <summary>$100.00 was split: $70.00 of groceries, and $30.00 that is Sam's. $70.00 and $42.00 come to $112.00.</summary>
    [Fact]
    public async Task Only_the_parts_that_can_be_for_the_payer_count()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        var hobby = await month.Home.AddCategoryAsync();
        var split = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 2), -100_00, "Market");
        await month.Home.PostAsync<Transaction>($"/prospera/v1/transactions/{split.Id}:split", new SplitTransactionRequest
        {
            Version = split.Version,
            Parts = { new SplitPart { CategoryId = month.Groceries.Id, AmountCents = -70_00 }, new SplitPart { CategoryId = hobby.Id, AmountCents = -30_00, ForBudgetId = month.Sam } },
        });
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3), -42_00, "Books");
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 112_00);

        var settled = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled);

        Assert.Equal([70_00, 42_00], settled.Purchases.Select(p => p.Cents));
        // Following the joint account's money, the card has only what was its own.
        var card = Assert.Single((await month.Home.GetAsync<GetFlowResponse>($"/prospera/v1/flow?date.year=2026&date.month=12&date.day=20&accountId={month.Scene.Everyday.Id}")).Followed.Cards, c => c.AccountId == month.SamCard.Id);
        Assert.Equal((112_00, 112_00), (card.PaidCents, card.MatchedCents));
        // And in November, $30.00 of lunches, and $80.00 of fuel from before it started.
        Assert.Equal(-140_00, Spending(await LinesAsync(month, month.Sam)));
    }

    /// <summary>$80.37 is owed to Sam from before. The $80.37 that arrives is all of it, so lunch for $80.37 last week only happens to be the same.</summary>
    [Fact]
    public async Task What_pays_back_exactly_all_that_was_owed_is_left_to_a_person()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 80_37));
        var lunch = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 7), -80_37, "Long lunch");
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 80_37);

        Assert.Empty((await month.Home.ReadAsync(lunch)).SettledById);
        Assert.Equal(SettleDoubt.WasOwed, Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting).Doubt);
    }

    /// <summary>Forty-one purchases are more than are tried, so the one that fits isn't known to be the only one.</summary>
    [Fact]
    public async Task A_search_that_was_cut_short_settles_nothing()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        for (var i = 0; i < 41; i++) await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 1 + (i % 10)), -(1000_00 + i), "Tiles " + i.ToString(CultureInfo.InvariantCulture));
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 1000_25);

        var waiting = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);

        Assert.Equal((1, false), (waiting.SetCount, waiting.AllSearched));
    }

    [Fact]
    public async Task What_a_person_said_wins_over_the_payment()
    {
        await using var bill = await BillAsync();
        await bill.Api.SetForAsync(new() { Ids = { bill.Purchases[0].Id }, ForBudgetId = bill.Month.Sam }, Ct);

        Assert.Equal(bill.Month.Sam, (await bill.Month.Home.ReadAsync(bill.Purchases[0])).CountsForBudgetId);
        // $80.00 and the other two purchases are $206.27, so the payment is $6.20 more than was owed.
        Assert.Equal(0, await OwedToAsync(bill.Month, bill.Month.Sam));
    }

    [Fact]
    public async Task The_pages_show_the_ways_and_take_a_choice_without_scripts()
    {
        await using var bill = await BillAsync((6, 148_10, "Garden"), (6, 64_37, "Pet shop"));
        using var browser = await BrowserAsync(bill.Month);
        var address = $"/prospera/settle/payments/{bill.Payment.Id}";

        Assert.Contains("1 card payment waits for you to say what it paid for", Pages.Words(await browser.ReadPageAsync("/prospera/attention")));
        Assert.Contains("1 card payment waits for you to say what it paid for", Pages.Words(await browser.ReadPageAsync("/prospera/settle")));
        Assert.Contains(address, await browser.ReadPageAsync("/prospera/settle"));
        var page = await browser.ReadPageAsync(address);
        Assert.Contains("2 sets of purchases come to exactly this", Pages.Words(page));

        // Adding up saves nothing.
        using var ticked = Pages.FormRequest(page, address + "/choose", ("ids", bill.Purchases[0].Id), ("ids", bill.Purchases[1].Id));
        ticked.RequestUri = new(address + "/count", UriKind.Relative);
        using var counted = await browser.SendAsync(ticked, Ct);
        Assert.Contains("$151.10 of $212.47, $61.37 to go", Pages.Words(await counted.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(1, (await bill.Api.ListCardPaymentsAsync(ct: Ct)).WaitingCount);

        using var chosen = await browser.SendAsync(Pages.FormRequest(page, address + "/choose", [.. bill.First3.Select(id => ("ids", id))]), Ct);
        Assert.Equal("/prospera/settle#waiting", chosen.Headers.Location?.ToString());
        var words = Pages.Words(await browser.ReadPageAsync("/prospera/settle"));
        Assert.Contains("$86.20 Grocer", words);
        Assert.Contains("Chosen by hand.", words);

        using var undone = await browser.SendFormAsync("/prospera/settle", address + "/undo");
        Assert.Equal("/prospera/settle", undone.Headers.Location?.ToString());
        using var none = await browser.SendFormAsync(address, address + "/none");
        Assert.Contains("Not for particular purchases.", Pages.Words(await browser.ReadPageAsync("/prospera/settle")));
    }

    /// <summary>It starts on 23 November, when the household owed Sam this much.</summary>
    private static SharingChoice Owing(Month month, long cents)
    {
        var choice = month.Choice(Day(2026, 11, 23));
        choice.Opening.Add(new OwedAmount { BudgetId = month.Sam, Cents = cents });
        return choice;
    }

    /// <summary>A payment from the joint account that leaves on one day and reaches Sam's card on another.</summary>
    private static async Task<Transaction> PaidAsync(Month month, int left, int arrived, long cents)
    {
        var (took, gave) = (await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, left), -cents, "To card"), await month.Home.SpendAsync(month.SamCard, Day(2026, 12, arrived), cents, "From joint"));
        return (await month.Api.LinkTransferAsync(new() { OutId = took.Id, InId = gave.Id }, Ct)).Incoming;
    }

    private static async Task SettleAsync(Month month, Transaction payment, params Transaction[] purchases)
    {
        var now = await month.Api.GetCardPaymentAsync(payment.Id, true, Ct);
        if (now.How != SettledHow.Unspecified)
        {
            await month.Api.UndoSettlingAsync(payment.Id, Ct);
            now = await month.Api.GetCardPaymentAsync(payment.Id, true, Ct);
        }

        await month.Api.SettlePurchasesAsync(new() { Id = payment.Id, Version = now.Version, TransactionIds = { purchases.Select(p => p.Id) } }, Ct);
    }

    /// <summary>
    /// $120.00 leaves on Friday 11 December and reaches the card on Monday. It was for $80.00 of the 9th and $40.00 of the 14th. Then $150.00 leaves on the
    /// 14th and arrives on the 15th, for $150.00 bought on the 17th.
    /// </summary>
    [Fact]
    public async Task What_was_bought_after_a_payment_left_is_paid_back_by_it()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var (first, second) = (await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 9), -80_00, "Fuel"), await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 14), -40_00, "Chemist"));
        await SettleAsync(month, await PaidAsync(month, 11, 14, 120_00), first, second);

        Assert.Equal(0, await OwedToAsync(month, month.Sam));
        Assert.Equal(0, (await month.Scene.MonthAsync(date: Day(2026, 12, 15))).ContributionsInActualCents);

        var later = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 17), -150_00, "Tyres");
        await SettleAsync(month, await PaidAsync(month, 14, 15, 150_00), later);

        Assert.Equal(0, await OwedToAsync(month, month.Sam));
        Assert.Equal(0, (await month.Scene.MonthAsync(date: Day(2026, 12, 15))).ContributionsInActualCents);
        Assert.Equal((0, 0, -270_00, 0), With(await month.Scene.MonthAsync(date: Day(2026, 12, 15)), month.Sam) with { PaidBy = 0 });
    }

    /// <summary>
    /// $128.35 and $71.65 come to a round $200.00. Of whole dollars, $59.00 and $47.00 come to $106.00, but from $84.80 to $127.20 there are 43 amounts of whole
    /// dollars, and $31.00 and $59.00, $83.00 and $31.00 are two others that can be made: one in 21.
    /// </summary>
    [Theory]
    [InlineData(SettleDoubt.RoundAmount, 200_00L, 128_35L, 71_65L)]
    [InlineData(SettleDoubt.Chance, 106_00L, 59_00L, 47_00L, 31_00L, 83_00L)]
    public async Task One_set_that_may_fit_by_chance_is_confirmed_from_the_list(SettleDoubt doubt, long paid, params long[] bought)
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var purchases = new List<Transaction>();
        foreach (var (i, cents) in bought.Index()) purchases.Add(await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3 + i), -cents, $"Shop {(char)('A' + i)}"));
        var payment = (await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), paid)).Incoming;

        var waiting = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);
        Assert.Equal((1, doubt), (waiting.SetCount, waiting.Doubt));
        using var browser = await BrowserAsync(month);
        var page = await browser.ReadPageAsync("/prospera/settle");
        Assert.Contains("Prospera asks because", Pages.Words(page));

        using var confirmed = await browser.SendAsync(Pages.FormRequest(page, $"/prospera/settle/payments/{payment.Id}/suggestion"), Ct);

        Assert.Equal("/prospera/settle#waiting", confirmed.Headers.Location?.ToString());
        Assert.Equal([purchases[0].Id, purchases[1].Id], Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled).Purchases.Select(p => p.TransactionId));
    }

    /// <summary>$351.37 less the $250.00 that Sam paid is the joint account's $101.37, but the $250.00 is no refund. Later it is linked to Sam's own account.</summary>
    [Fact]
    public async Task A_payment_that_isnt_linked_yet_is_no_refund()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        // Linked by hand once, so Prospera links the next.
        var before = (await month.Home.SpendAsync(month.SamEveryday, Day(2026, 11, 24), -31_13, "Card payoff"), await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 24), 31_13, "Payment received"));
        await month.Api.LinkTransferAsync(new() { OutId = before.Item1.Id, InId = before.Item2.Id }, Ct);
        var bought = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3), -351_37, "Tyres");
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 4), -62_00, "Books");
        var own = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 7), 250_00, "Payment received");
        var payment = (await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 101_37)).Incoming;

        var waiting = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);
        Assert.Equal((1, SettleDoubt.UnsureRefund), (waiting.SetCount, waiting.Doubt));

        // Someone takes it for a refund all the same. When its other side comes in, it was a payment, and the set isn't one.
        await SettleAsync(month, payment, bought, own);
        await month.Home.SpendAsync(month.SamEveryday, Day(2026, 12, 7), -250_00, "Card payoff");
        Assert.Equal(month.SamEveryday.Id, (await month.Home.ReadAsync(own)).TransferAccountId);
        Assert.Empty((await month.Home.ReadAsync(bought)).SettledById);
        Assert.Equal(SettledHow.Unspecified, (await month.Api.GetCardPaymentAsync(payment.Id, false, Ct)).How);
    }

    /// <summary>The payment is on the card and said to come from the joint account, whose side comes later with a category, so that a person has to link them.</summary>
    [Fact]
    public async Task What_a_person_said_of_a_waiting_payment_holds_when_its_other_side_is_linked()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var purchases = new List<Transaction>();
        foreach (var (cents, what) in new[] { (86_20L, "Grocer"), (64_91, "Chemist"), (18_50, "Lunch") }) purchases.Add(await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 8), -cents, what));
        foreach (var chosen in new[] { false, true })
        {
            var payment = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 11), 151_11, "Payment");
            await month.Api.MarkTransferToAccountAsync(new() { TransactionId = payment.Id, AccountId = month.Scene.Everyday.Id }, Ct);
            Assert.Equal(SettledHow.Prospera, (await month.Api.GetCardPaymentAsync(payment.Id, false, Ct)).How);
            await month.Api.UndoSettlingAsync(payment.Id, Ct);
            if (chosen) await SettleAsync(month, payment, purchases[2]);
            var other = await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, 11), -151_11, "Payment", month.Groceries.Id);

            await month.Api.LinkTransferAsync(new() { OutId = other.Id, InId = payment.Id }, Ct);

            var after = await month.Api.GetCardPaymentAsync(payment.Id, false, Ct);
            Assert.Equal(chosen ? SettledHow.Person : SettledHow.Unspecified, after.How);
            if (chosen) Assert.Equal(purchases[2].Id, Assert.Single(after.Purchases).TransactionId);
            else
            {
                Assert.Equal(SettleDoubt.Undone, after.Doubt);
                await month.Api.UnlinkTransferAsync(payment.Id, Ct);
                foreach (var row in new[] { other, payment }) (await month.Home.DeleteRawAsync($"/prospera/v1/transactions/{row.Id}")).Dispose();
            }
        }
    }

    /// <summary>What was bought on 20 November is from before it started. The same amount a week later is the only one that fits, and isn't settled without asking.</summary>
    [Fact]
    public async Task What_was_bought_before_the_start_isnt_offered()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var early = await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 20), -71_37, "Tools");
        var payment = (await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 1), 71_37)).Incoming;

        var alone = await month.Api.GetCardPaymentAsync(payment.Id, true, Ct);
        Assert.Empty(alone.Purchases);
        Assert.Equal(Day(2026, 11, 23), alone.NothingBefore);
        await Assert.ThrowsAsync<ApiPreconditionException>(() => SettleAsync(month, payment, early));
        using var browser = await BrowserAsync(month);
        Assert.Contains("What was bought before 23 Nov 2026, when shared spending started, isn't here.", Pages.Words(await browser.ReadPageAsync($"/prospera/settle/payments/{payment.Id}")));

        await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 27), -71_37, "Paint");
        var waiting = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);
        Assert.Equal((1, SettleDoubt.BeforeStart), (waiting.SetCount, waiting.Doubt));
    }

    /// <summary>
    /// $120.00 leaves on 11 December and settles $80.00 of the 9th and $40.00 of the 14th. The card has it on the 14th, or on the 12th. Wherever it starts, that is paid.
    /// </summary>
    [Theory]
    [InlineData(14)]
    [InlineData(12)]
    public async Task Moving_the_start_into_a_settling_and_back_owes_nothing_twice(int arrived)
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var (first, second) = (await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 9), -80_00, "Fuel"), await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 14), -40_00, "Chemist"));
        await SettleAsync(month, await PaidAsync(month, 11, arrived, 120_00), first, second);
        Assert.Equal(0, await OwedToAsync(month, month.Sam));

        var preview = await month.Api.PreviewSharingAsync(month.Choice(Day(2026, 12, 14)), Ct);
        Assert.Equal(0, preview.Opening.Where(o => o.BudgetId == month.Sam).Sum(o => o.Cents));
        await month.TurnOnAsync(month.Choice(Day(2026, 12, 14)));
        Assert.Equal(0, await OwedToAsync(month, month.Sam));
        // It is still listed, and can be undone.
        Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled);

        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        Assert.Equal(0, await OwedToAsync(month, month.Sam));
        Assert.Equal(BudgetScene.Joint, (await month.Home.ReadAsync(second)).CountsForBudgetId);
    }

    /// <summary>
    /// The same $120.00, and $50.00 of the 10th for the household. $240.00 was bought by the 13th, and $80.00 of the payment was for that. Of the $160.00 left the
    /// newest are the $50.00, $80.00 for the household and Sam's own $30.00. It isn't $120.00, as if the 14th's $40.00 had paid older ones too.
    /// </summary>
    [Theory]
    [InlineData(14)]
    [InlineData(12)]
    public async Task The_cards_say_the_same_in_the_middle_of_a_settling(int arrived)
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        var (first, second) = (await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 9), -80_00, "Fuel"), await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 14), -40_00, "Chemist"));
        var unpaid = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 10), -50_00, "Plumber");
        await month.Api.SetForAsync(new() { Ids = { unpaid.Id }, ForBudgetId = BudgetScene.Joint }, Ct);
        await SettleAsync(month, await PaidAsync(month, 11, arrived, 120_00), first, second);
        Assert.Equal(50_00, await OwedToAsync(month, month.Sam));

        await month.TurnOnAsync(month.Choice(Day(2026, 12, 14)));
        Assert.Equal(50_00, await OwedToAsync(month, month.Sam));

        // With that start chosen already, it goes by the cards.
        Assert.Equal(130_00, Assert.Single((await month.Api.PreviewSharingAsync(month.Choice(Day(2026, 12, 14)), Ct)).Opening, o => o.BudgetId == month.Sam).Cents);
    }

    /// <summary>It starts on 30 November. $71.37 left on the 27th and reaches the card on the 30th, when something for $71.37 is bought: it was for what was owed before.</summary>
    [Fact]
    public async Task A_payment_that_left_before_the_start_settles_nothing()
    {
        await using var month = await MonthAsync();
        var choice = month.Choice(Day(2026, 11, 30));
        choice.Opening.Add(new OwedAmount { BudgetId = month.Sam, Cents = 0 });
        await month.TurnOnAsync(choice);
        var bought = await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 30), -71_37, "Paint");
        var (took, gave) = (await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 11, 27), -71_37, "To card"), await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 30), 71_37, "From joint"));

        await month.Api.LinkTransferAsync(new() { OutId = took.Id, InId = gave.Id }, Ct);

        Assert.Empty((await month.Home.ReadAsync(bought)).SettledById);
        Assert.Equal(0, (await month.Api.ListCardPaymentsAsync(ct: Ct)).WaitingCount);
        await Assert.ThrowsAsync<Foyer.ApiNotFoundException>(() => month.Api.GetCardPaymentAsync(gave.Id, false, Ct));
        Assert.Equal(0, await OwedToAsync(month, month.Sam));
    }

    /// <summary>$351.37 and a $20.00 late payment fee, less the $270.00 Sam paid, is the joint account's $101.37. "Payment" is no shop's name.</summary>
    [Fact]
    public async Task A_payment_after_a_late_payment_fee_is_no_refund()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(Owing(month, 0));
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3), -351_37, "Tyres");
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 4), -20_00, "Late payment fee");
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 7), 270_00, "Payment received");
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 101_37);

        var waiting = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);

        Assert.Equal((1, SettleDoubt.UnsureRefund), (waiting.SetCount, waiting.Doubt));
    }

    /// <summary>Each week for three years groceries go on Sam's card and are paid from the joint account. This week asks how many payments wait.</summary>
    [Fact]
    public async Task Years_of_payments_take_no_more_queries_than_a_few()
    {
        await using var month = await MonthAsync();
        var joint = (await month.Api.ListBudgetsAsync(Ct)).Single(b => b.Id == BudgetScene.Joint);
        await month.Api.UpdateBudgetAsync(new() { Id = joint.Id, StartWeek = Day(2024, 1, 1), Version = joint.Version }, Ct);
        await month.TurnOnAsync(month.Choice(Day(2024, 1, 1)));
        var (card, from, groceries) = (Guid.Parse(month.SamCard.Id), Guid.Parse(month.Scene.Everyday.Id), Guid.Parse(month.Groceries.Id));
        var database = await fixture.WithDatabaseAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, category_id, categorised_by, note, occurrence)
                SELECT gen_random_uuid(), {card}, DATE '2024-01-02' + 7 * i, -(5037 + i), 'Week ' || i, 'WEEK ' || i, {groceries}, 'Person', '', 1 FROM generate_series(0, 154) i
                """, Ct);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, transfer_account_id, categorised_by, note, occurrence)
                SELECT gen_random_uuid(), {card}, DATE '2024-01-04' + 7 * i, 5037 + i, 'Paid ' || i, 'PAID ' || i, {from}, 'None', '', 1 FROM generate_series(0, 154) i
                """, Ct);
            return db.Database.GetDbConnection().Database;
        }, month.Scene.Host);

        using var queries = new QueryCount(database);
        var payments = await month.Api.ListCardPaymentsAsync(countOnly: true, Ct);

        Assert.Equal(0, payments.WaitingCount);
        Assert.InRange(queries.Count, 1, 40);
    }

    /// <summary>Counts what Entity Framework sends to one database.</summary>
    private sealed class QueryCount : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string database;
        private readonly List<IDisposable> subscriptions = [];
        private int count;

        public QueryCount(string database)
        {
            this.database = database;
            subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }

        public int Count => count;

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name) subscriptions.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == RelationalEventId.CommandExecuted.Name && value.Value is CommandExecutedEventData { Command.Connection.Database: var on } && on == database) Interlocked.Increment(ref count);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() => subscriptions.ForEach(s => s.Dispose());
    }
}
