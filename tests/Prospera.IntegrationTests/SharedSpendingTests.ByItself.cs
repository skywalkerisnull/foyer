using System.Net.Http.Json;
using System.Text;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// However near or far a home has Prospera look, it links and settles nothing by itself that it would usually ask about. Nobody would see that it did, and spending or a debt would be hidden.
/// </summary>
public partial class SharedSpendingTests
{
    private static async Task ChooseAsync(Month month, params (string Setting, int Value)[] chosen)
    {
        foreach (var (setting, value) in chosen) (await month.Home.Client.PutAsJsonAsync("/v1/settings/prospera." + setting, new { value = $"{value}" }, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<Import> ImportAsync(Month month, Account account, params (DateOnly On, long Cents, string Text)[] rows)
    {
        var text = new StringBuilder("Date,Amount,Description\n");
        foreach (var (on, cents, what) in rows) text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{on:dd/MM/yyyy},{cents / 100m:0.00},{what}\n");
        var draft = await month.Home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFromUtf8(text.ToString()) });
        return await month.Home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    /// <summary>$500 is due to savings on the 15th. $420 with the same words left on the 3rd, for somewhere else.</summary>
    [Fact]
    public async Task A_payment_that_only_the_homes_wider_rules_know_isnt_marked()
    {
        await using var month = await MonthAsync();
        var savings = await month.Home.AddAsync(month.Home.NewJointAccount(AccountKind.Savings));
        await month.Scene.ItemAsync("Save", RecurringKind.Transfer, month.Scene.Everyday, -500_00, Day(2026, 12, 15), other: savings);
        await ChooseAsync(month, ("match_before", 14), ("match_amount", 20));

        var done = await ImportAsync(month, month.Scene.Everyday, (new(2026, 12, 3), -420_00, "Save to Mia"));

        Assert.Equal((0, 0), (done.LinkedCount, done.WaitingCount));
        Assert.Empty(Assert.Single(await month.Home.TransactionsAsync(month.Scene.Everyday), t => t.AmountCents == -420_00).TransferAccountId);
        // What is usually marked still is.
        Assert.Equal(1, (await ImportAsync(month, month.Scene.Everyday, (new(2026, 12, 15), -500_00, "Save as ever"))).WaitingCount);
    }

    /// <summary>The 1st's never arrived, and the 15th's did.</summary>
    [Fact]
    public async Task A_side_that_waits_isnt_given_the_next_payment_however_long_money_may_take()
    {
        await using var month = await MonthAsync();
        await ChooseAsync(month, ("transfer_waits", 20));
        var sent = await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, 1), -300_00, "Card");
        await month.Home.PostAsync<Transaction>($"/prospera/v1/transactions/{sent.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = month.SamCard.Id });

        var done = await ImportAsync(month, month.SamCard, (new(2026, 12, 15), 300_00, "Payment"));

        Assert.Equal(0, done.LinkedCount);
        Assert.Empty((await month.Home.ReadAsync(sent)).TransferTransactionId);
        // It's offered to a person, which is what the setting is for.
        Assert.Single((await month.Home.GetAsync<ListOtherHalvesResponse>($"/prospera/v1/transactions/{sent.Id}/otherHalves")).Transactions);
    }

    /// <summary>$84.30 was paid on the 20th, and bought on the 9th and on the 18th. Looking back 7 days finds only one of them.</summary>
    [Fact]
    public async Task A_payment_isnt_settled_when_only_the_shorter_days_hide_another_purchase()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        await ChooseAsync(month, ("settle_before", 7));
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 9), -84_30, "Fuel");
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 18), -84_30, "Fuel");

        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 20), 84_30);

        var payments = await month.Api.ListCardPaymentsAsync(ct: Ct);
        Assert.Empty(payments.Settled);
        Assert.Equal(1, payments.WaitingCount);
    }

    private static readonly (string Setting, int Tight, int Loose)[] Bounds =
    [
        ("match_before", 0, 14), ("match_loan_before", 0, 14), ("match_after", 0, 6), ("match_amount", 0, 20), ("transfer_apart", 2, 6), ("transfer_waits", 7, 20), ("settle_before", 7, 28),
    ];

    /// <summary>An invented household, the same each time, in a home that chose nothing, in one with every setting at its tightest, and in one with each at its loosest.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task At_its_tightest_and_its_loosest_nothing_is_hidden_that_isnt_usually(int seed)
    {
        var usual = await ByItselfAsync(seed, []);
        Assert.NotEmpty(usual);
        foreach (var chosen in new[] { Bounds.Select(b => (b.Setting, b.Tight)).ToArray(), [.. Bounds.Select(b => (b.Setting, b.Loose))] })
        {
            var more = (await ByItselfAsync(seed, chosen)).Except(usual).Order().ToList();
            Assert.True(more.Count == 0, $"With {string.Join(", ", chosen)}, also:\n{string.Join('\n', more)}");
        }
    }

    /// <summary>What Prospera did by itself in that household: which transactions it took for transfers, and what it settled.</summary>
    private async Task<HashSet<string>> ByItselfAsync(int seed, (string Setting, int Value)[] chosen)
    {
        await using var month = await MonthAsync();
        var (home, joint, first) = (month.Home, month.Scene.Everyday, new DateOnly(2026, 11, 23));
        var savings = await home.AddAsync(home.NewJointAccount(AccountKind.Savings));
        (string Name, Account Account)[] accounts = [("joint", joint), ("savings", savings), ("Sam's card", month.SamCard), ("Alex's card", month.AlexCard)];
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        await ChooseAsync(month, chosen);
        await month.Scene.ItemAsync("Save", RecurringKind.Transfer, joint, -500_00, Day(2026, 11, 27), Frequency.Fortnightly, savings);
        // What people say comes first, so that it's the same whatever Prospera does after it.
        foreach (var (to, sent, got) in new[] { (savings, "TO SAVINGS", "FROM JOINT"), (month.SamCard, "TO VISA", "PAYMENT THANKS") })
        {
            var (paid, arrived) = (await home.SpendAsync(joint, Day(2026, 11, 14), -77_00, sent), await home.SpendAsync(to, Day(2026, 11, 14), 77_00, got));
            if ((await home.ReadAsync(paid)).TransferAccountId.Length == 0) await month.Api.LinkTransferAsync(new() { OutId = paid.Id, InId = arrived.Id }, Ct);
        }

        var random = new Random(seed);
        long[] sums = [60_00, 84_30, 129_95, 420_00, 500_00];
        long Sum() => sums[random.Next(sums.Length)];
        var rows = new Dictionary<(int Account, DateOnly On, long Cents), string>();
        var waits = new List<(DateOnly On, long Cents)>();
        for (var d = 0; d < 32; d++)
        {
            var on = first.AddDays(d);
            if (d % 14 == 4)
            {
                Add(0, on.AddDays(-random.Next(5)), -500_00, "SAVE");
                Add(1, on.AddDays(random.Next(3)), 500_00, "FROM JOINT");
            }

            if (random.Next(6) == 0) Add(0, on, -Sum(), random.Next(2) == 0 ? "SAVE" : "TO MIA");
            if (random.Next(5) == 0) Move(1, on, Sum(), "TO SAVINGS", "FROM JOINT");
            if (random.Next(4) == 0) Move(2, on, Sum(), "TO VISA", "PAYMENT THANKS");
            if (random.Next(9) == 0) Move(3, on, Sum(), "BPAY", "PAYMENT THANKS");
            if (random.Next(7) == 0) Add(random.Next(1, 4), on, Sum(), "REFUND SHOP");
            if (random.Next(2) == 0) Add(random.Next(2, 4), on, -Sum(), "SHOP");
            if (random.Next(3) == 0) Add(random.Next(2, 4), on, -random.Next(5_00, 90_00), "CAFE");
            if (random.Next(10) == 0) waits.Add((on, Sum()));
        }

        foreach (var (on, cents) in waits)
        {
            if (!rows.TryAdd((0, on, -cents), "CARD")) continue;
            var row = await home.SpendAsync(joint, Day(on.Year, on.Month, on.Day), -cents, "CARD");
            await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = month.SamCard.Id });
        }

        // Each account's file comes when it comes, a fortnight or so at a time.
        var files = rows.Where(r => r.Value != "CARD").GroupBy(r => (r.Key.Account, Part: (r.Key.On.DayNumber - first.DayNumber + 5) / 13)).OrderBy(g => g.Key.Part).ThenBy(_ => random.Next()).ToList();
        foreach (var file in files) await ImportAsync(month, accounts[file.Key.Account].Account, [.. file.OrderBy(r => r.Key.On).ThenBy(r => r.Key.Cents).Select(r => (r.Key.On, r.Key.Cents, r.Value))]);

        var (did, names) = (new HashSet<string>(), accounts.ToDictionary(a => a.Account.Id, a => a.Name));
        var said = new Dictionary<string, string>();
        foreach (var (name, account) in accounts)
        {
            foreach (var row in (await home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&page_size=300")).Transactions)
            {
                said[row.Id] = $"{name} {row.Date.Day}/{row.Date.Month} {row.AmountCents} {row.Description}";
                if (row.LinkedBy == TransferLinker.Prospera) did.Add($"{said[row.Id]} is a transfer with {names[row.TransferAccountId]}");
            }
        }

        foreach (var payment in (await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled.Where(p => p.How == SettledHow.Prospera))
        {
            did.Add($"{said[payment.Id]} was for {string.Join(" and ", payment.Purchases.Select(p => said[p.TransactionId]).Order())}");
        }

        return did;

        // One of a kind, so that a row is known by what it is.
        void Add(int account, DateOnly on, long cents, string text)
        {
            if (on >= first && on <= new DateOnly(2026, 12, 25)) rows.TryAdd((account, on, cents), text);
        }

        void Move(int to, DateOnly on, long cents, string sent, string got)
        {
            Add(0, on, -cents, sent);
            if (random.Next(5) > 0) Add(to, on.AddDays(random.Next(random.Next(4) == 0 ? 16 : 4)), cents, got);
        }
    }
}
