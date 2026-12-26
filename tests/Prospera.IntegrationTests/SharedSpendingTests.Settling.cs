using System.Globalization;
using System.Net;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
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

    [Fact]
    public async Task Undone_it_stays_undone_and_a_person_can_choose_others()
    {
        await using var bill = await BillAsync();
        await bill.Api.UndoSettlingAsync(bill.Payment.Id, Ct);

        // Something new on the card has every payment near it looked at again.
        await bill.Month.Home.SpendAsync(bill.Month.SamCard, Day(2026, 12, 10), -7_77, "Kiosk");
        var waiting = Assert.Single((await bill.Api.ListCardPaymentsAsync(ct: Ct)).Waiting);
        Assert.Equal((1, true, SettledHow.Unspecified), (waiting.SetCount, waiting.AllSearched, waiting.How));
        Assert.Equal(1, (await bill.Api.ListCardPaymentsAsync(countOnly: true, Ct)).WaitingCount);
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
        await home.Client.CallAsync<Transaction>(HttpMethod.Patch, $"/v1/transactions/{purchase.Id}", new UpdateTransactionRequest
        {
            Version = purchase.Version, Date = purchase.Date, AmountCents = -90_00, Description = purchase.Description,
        });
        Assert.Equal(SettledHow.Unspecified, (await bill.ReadAsync()).How);
        Assert.Empty((await home.ReadAsync(bill.Purchases[1])).SettledById);

        // Deleting one does the same, and so does parting the transfer.
        await SettleAsync(bill, bill.Purchases[1].Id, bill.Purchases[2].Id);
        using var gone = await home.DeleteRawAsync($"/v1/transactions/{bill.Purchases[1].Id}");
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        Assert.Empty((await home.ReadAsync(bill.Purchases[2])).SettledById);
        await SettleAsync(bill, bill.Purchases[2].Id);
        await home.PostAsync<Transaction>($"/v1/transactions/{bill.Payment.Id}:unlinkTransfer", new UnlinkTransferRequest());
        Assert.Empty((await home.ReadAsync(bill.Purchases[2])).SettledById);
        await Assert.ThrowsAsync<ApiNotFoundException>(() => bill.ReadAsync());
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
            var draft = await month.Home.PostAsync<Import>("/v1/imports", new StartImportRequest
            {
                AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8("Date,Amount,Description\n" + string.Join('\n', rows) + "\n"),
            });
            return await month.Home.PostAsync<Import>($"/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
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
        await month.Home.PostAsync<Transaction>($"/v1/transactions/{split.Id}:split", new SplitTransactionRequest
        {
            Version = split.Version,
            Parts = { new SplitPart { CategoryId = month.Groceries.Id, AmountCents = -70_00 }, new SplitPart { CategoryId = hobby.Id, AmountCents = -30_00, ForBudgetId = month.Sam } },
        });
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3), -42_00, "Books");
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 112_00);

        var settled = Assert.Single((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled);

        Assert.Equal([70_00, 42_00], settled.Purchases.Select(p => p.Cents));
        // And in November, $30.00 of lunches, and $80.00 of fuel from before it started.
        Assert.Equal(-140_00, Spending(await LinesAsync(month, month.Sam)));
    }

    /// <summary>$80.00 of older fuel is owed to Sam. The $80.00 that arrives is all of it, so lunch for $80.00 last week only happens to be the same.</summary>
    [Fact]
    public async Task What_pays_back_exactly_all_that_was_owed_is_left_to_a_person()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var lunch = await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 7), -80_00, "Long lunch");
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 11), 80_00);

        Assert.Empty((await month.Home.ReadAsync(lunch)).SettledById);
        Assert.Equal(1, (await month.Api.ListCardPaymentsAsync(ct: Ct)).WaitingCount);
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
        var address = $"/settle/payments/{bill.Payment.Id}";

        Assert.Contains("1 card payment waits for you to say what it paid for.", Pages.Words(await browser.ReadPageAsync("/week")));
        Assert.Contains(address, await browser.ReadPageAsync("/settle"));
        var page = await browser.ReadPageAsync(address);
        Assert.Contains("2 sets of purchases come to exactly this", Pages.Words(page));

        // Adding up saves nothing.
        using var ticked = Pages.FormRequest(page, address + "/choose", ("ids", bill.Purchases[0].Id), ("ids", bill.Purchases[1].Id));
        ticked.RequestUri = new(address + "/count", UriKind.Relative);
        using var counted = await browser.SendAsync(ticked, Ct);
        Assert.Contains("$151.10 of $212.47, $61.37 to go", Pages.Words(await counted.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(1, (await bill.Api.ListCardPaymentsAsync(ct: Ct)).WaitingCount);

        using var chosen = await browser.SendAsync(Pages.FormRequest(page, address + "/choose", [.. bill.First3.Select(id => ("ids", id))]), Ct);
        Assert.Equal("/settle", chosen.Headers.Location?.ToString());
        var words = Pages.Words(await browser.ReadPageAsync("/settle"));
        Assert.Contains("$86.20 Grocer", words);
        Assert.Contains("Chosen by hand.", words);

        using var undone = await browser.SendFormAsync("/settle", address + "/undo");
        Assert.Equal("/settle", undone.Headers.Location?.ToString());
        using var none = await browser.SendFormAsync(address, address + "/none");
        Assert.Contains("Not for particular purchases.", Pages.Words(await browser.ReadPageAsync("/settle")));
    }
}
