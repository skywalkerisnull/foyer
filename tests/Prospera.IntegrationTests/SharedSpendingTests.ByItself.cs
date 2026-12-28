using System.Net.Http.Json;
using System.Text;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// However near or far a home has Prospera look, what it links, marks and settles by itself is what it usually would. The rest is only suggested.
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

    /// <summary>
    /// $1,000.00 was owed and paid, and $960.00 of it arrived. Then $84.30 was owed and paid. The same was also bought on the card, by chance. Where $40.00 counts as a fee it is still owed, so the
    /// second payment no longer looks like exactly what was.
    /// </summary>
    [Theory]
    [InlineData("transfer_fee", 33)]
    [InlineData("transfer_fee", 17)]
    public async Task A_payment_of_what_is_usually_owed_is_asked_about_whatever_counts_as_a_fee(string setting, int value)
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        await ChooseAsync(month, (setting, value));
        // $80.00 was owed when it started.
        await OweAsync(month, Day(2026, 12, 1), 920_00);
        await MarkAsync(month, await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, 2), -1000_00, "Card"), month.SamCard);
        await MarkAsync(month, await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 3), 960_00, "Payment"), month.Scene.Everyday);
        await OweAsync(month, Day(2026, 12, 8), 84_30);
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 7), -84_30, "Shoes");

        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 10), 84_30);

        Assert.Empty((await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled);
    }

    private static Task<Transaction> MarkAsync(Month month, Transaction row, Account other) =>
        month.Home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = other.Id });

    /// <summary>Sam buys something for the household, not on the card.</summary>
    private static async Task OweAsync(Month month, Google.Type.Date on, long cents) =>
        await month.Api.SetForAsync(new() { Ids = { (await month.Home.SpendAsync(month.SamEveryday, on, -cents, "For us")).Id }, ForBudgetId = BudgetScene.Joint }, Ct);

    /// <summary>$300 left on the 1st and arrived on the 6th, further apart than usual.</summary>
    [Fact]
    public async Task What_only_the_homes_wider_rules_find_is_suggested_and_linked_by_hand()
    {
        await using var month = await MonthAsync();
        await ChooseAsync(month, ("transfer_apart", 6));
        await ImportAsync(month, month.Scene.Everyday, (new(2026, 12, 1), -300_00, "TO VISA"));

        Assert.Equal(0, (await ImportAsync(month, month.SamCard, (new(2026, 12, 6), 300_00, "PAYMENT THANKS"))).LinkedCount);

        var found = Assert.Single(await month.Api.ListTransferSuggestionsAsync(Ct));
        Assert.False(found.Unambiguous);
        using (var browser = await BrowserAsync(month)) Assert.Contains("The two are 5 days apart, which is more than usual.", await browser.GetStringAsync("/prospera/transfers", Ct), StringComparison.Ordinal);
        Assert.Equal(0, await month.Api.LinkUnambiguousTransfersAsync(Ct));
        await month.Api.LinkTransferAsync(new() { OutId = found.Outgoing.Id, InId = found.Incoming.Id }, Ct);
        // From then on it teaches as any that a person confirmed.
        await ImportAsync(month, month.Scene.Everyday, (new(2026, 12, 14), -310_00, "TO VISA"));
        Assert.Equal(1, (await ImportAsync(month, month.SamCard, (new(2026, 12, 15), 310_00, "PAYMENT THANKS"))).LinkedCount);
    }

    /// <summary>
    /// $500 goes to savings each fortnight, and its words were confirmed three times. Two left within a week, one arrived between them and one after. With card payments covering 28 days, which
    /// has nothing to do with them, exactly the same is marked and linked.
    /// </summary>
    [Fact]
    public async Task A_setting_for_card_payments_changes_no_mark()
    {
        var usual = await DoneAsync([]);

        Assert.NotEmpty(usual);
        Assert.Equal(usual, await DoneAsync([("settle_before", 28)]));

        async Task<IReadOnlyList<string>> DoneAsync((string, int)[] chosen)
        {
            var from = new DateOnly(2026, 11, 11);
            await using var month = await MonthAsync();
            var savings = await SavingAsync(month, chosen, from.AddDays(2), 3);
            await ImportAsync(month, savings, (from.AddDays(26), 500_00, "FROM JOINT"));
            await ImportAsync(month, month.Scene.Everyday, (from.AddDays(22), -500_00, "SAVE"), (from.AddDays(28), -500_00, "SAVE"));
            await ImportAsync(month, savings, (from.AddDays(34), 500_00, "FROM JOINT"));
            await ImportAsync(month, month.Scene.Everyday, (from.AddDays(44), -500_00, "SAVE"));
            return await DidAsync(month, ("joint", month.Scene.Everyday), ("savings", savings));
        }
    }

    private static readonly (string Setting, int Tight, int Loose)[] Bounds =
    [
        ("match_before", 0, 14), ("match_loan_before", 0, 14), ("match_after", 0, 6), ("match_amount", 0, 20), ("transfer_apart", 2, 6), ("transfer_waits", 7, 20), ("settle_before", 7, 28), ("transfer_fee", 66, 17),
    ];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Seed, int Times), Lazy<Task<IReadOnlyList<string>>>> UsuallyDone = new();

    /// <summary>An invented household, the same each time, whose words people confirmed so many times: in a home that chose nothing, in one with every setting at its tightest, and in one with each at its loosest.</summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(21, 3)]
    public async Task At_its_tightest_and_its_loosest_the_same_is_done_by_itself_as_usual(int seed, int times) =>
        await SameAsync(seed, times, [.. Bounds.Select(b => (b.Setting, b.Tight))], [.. Bounds.Select(b => (b.Setting, b.Loose))]);

    /// <summary>One household for each setting. PROSPERA_HOUSEHOLDS=14, say, tries that many for each, with words confirmed once and three times, by hand after a change to what is linked or settled.</summary>
    public static TheoryData<string, int, int> EachAlone =>
        [.. from bound in Bounds
            from house in int.TryParse(Environment.GetEnvironmentVariable("PROSPERA_HOUSEHOLDS"), out var many) ? Enumerable.Range(11, many).SelectMany(s => new[] { (Seed: s, Times: 1), (Seed: s, Times: 3) }) : [(Seed: 21, Times: 3)]
            select (bound.Setting, house.Seed, house.Times)];

    /// <summary>One at a time: with all of them at once, one can hide what another does.</summary>
    [Theory]
    [MemberData(nameof(EachAlone))]
    public async Task With_any_one_of_them_changed_the_same_is_done_by_itself_as_usual(string setting, int seed, int times)
    {
        var (_, tight, loose) = Bounds.Single(b => b.Setting == setting);
        await SameAsync(seed, times, [(setting, tight)], [(setting, loose)]);
    }

    private async Task SameAsync(int seed, int times, params (string Setting, int Value)[][] choices)
    {
        var usual = await UsuallyDone.GetOrAdd((seed, times), _ => new(() => ByItselfAsync(seed, times, []))).Value;
        Assert.NotEmpty(usual);
        foreach (var chosen in choices)
        {
            var now = await ByItselfAsync(seed, times, chosen);
            Assert.True(usual.SequenceEqual(now), $"With {string.Join(", ", chosen)}, also:\n{string.Join('\n', now.Except(usual))}\nand no longer:\n{string.Join('\n', usual.Except(now))}");
        }
    }

    /// <summary>A month with savings that $500 goes to each fortnight, and with words that people confirmed so many times, before anything else comes.</summary>
    private static async Task<Account> SavingAsync(Month month, (string Setting, int Value)[] chosen, DateOnly due, int times)
    {
        var (home, joint) = (month.Home, month.Scene.Everyday);
        var savings = await home.AddAsync(home.NewJointAccount(AccountKind.Savings));
        await month.TurnOnAsync(month.Choice(Day(2026, 11, 23)));
        await ChooseAsync(month, chosen);
        await month.Scene.ItemAsync("Save", RecurringKind.Transfer, joint, -500_00, Day(due.Year, due.Month, due.Day), Frequency.Fortnightly, savings);
        // What people say comes first, so that it's the same whatever Prospera does after it.
        foreach (var (to, sent, got) in new[] { (savings, "TO SAVINGS", "FROM JOINT"), (month.SamCard, "TO VISA", "PAYMENT THANKS") })
        {
            var (paid, arrived) = (await home.SpendAsync(joint, Day(2026, 11, 9), -77_00, sent), await home.SpendAsync(to, Day(2026, 11, 9), 77_00, got));
            if ((await home.ReadAsync(paid)).TransferAccountId.Length == 0) await month.Api.LinkTransferAsync(new() { OutId = paid.Id, InId = arrived.Id }, Ct);
            for (var i = 1; i < times; i++)
            {
                await MarkAsync(month, await home.SpendAsync(joint, Day(2026, 11, 9), -(77_00 + i), sent), to);
                await MarkAsync(month, await home.SpendAsync(to, Day(2026, 11, 9), 78_00 + i, got), joint);
            }
        }

        return savings;
    }

    /// <summary>What Prospera did by itself in that household.</summary>
    private async Task<IReadOnlyList<string>> ByItselfAsync(int seed, int times, (string Setting, int Value)[] chosen)
    {
        await using var month = await MonthAsync();
        var (home, joint, first) = (month.Home, month.Scene.Everyday, new DateOnly(2026, 11, 23));
        var savings = await SavingAsync(month, chosen, new(2026, 11, 27), times);
        (string Name, Account Account)[] accounts = [("joint", joint), ("savings", savings), ("Sam's card", month.SamCard), ("Alex's card", month.AlexCard)];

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
            await MarkAsync(month, row, month.SamCard);
        }

        // Some of it arrives a little short, and some is owed for what isn't on a card.
        foreach (var (on, cents) in waits.Where((_, i) => i % 2 == 0))
        {
            var (day, less) = (on.AddDays(random.Next(4)), cents * 96 / 100);
            if (day <= new DateOnly(2026, 12, 25) && rows.TryAdd((2, day, less), "CARD")) await MarkAsync(month, await home.SpendAsync(month.SamCard, Day(day.Year, day.Month, day.Day), less, "CARD"), joint);
        }

        for (var i = 0; i < 4; i++) await OweAsync(month, Day(2026, 12, 1 + random.Next(20)), Sum());

        // Each account's file comes when it comes, a fortnight or so at a time.
        var files = rows.Where(r => r.Value != "CARD").GroupBy(r => (r.Key.Account, Part: (r.Key.On.DayNumber - first.DayNumber + 5) / 13)).OrderBy(g => g.Key.Part).ThenBy(_ => random.Next()).ToList();
        foreach (var file in files) await ImportAsync(month, accounts[file.Key.Account].Account, [.. file.OrderBy(r => r.Key.On).ThenBy(r => r.Key.Cents).Select(r => (r.Key.On, r.Key.Cents, r.Value))]);

        return await DidAsync(month, accounts);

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

    /// <summary>What Prospera did by itself: which transactions it took for transfers and why, and what it settled.</summary>
    private static async Task<IReadOnlyList<string>> DidAsync(Month month, params (string Name, Account Account)[] accounts)
    {
        var (did, said, names) = (new List<string>(), new Dictionary<string, string>(), accounts.ToDictionary(a => a.Account.Id, a => a.Name));
        foreach (var (name, account) in accounts)
        {
            foreach (var row in (await month.Home.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}&page_size=300")).Transactions)
            {
                said[row.Id] = $"{name} {row.Date.Day}/{row.Date.Month} {row.AmountCents} {row.Description}";
                if (row.LinkedBy == TransferLinker.Prospera) did.Add($"{said[row.Id]} is a transfer with {names[row.TransferAccountId]}, {(row.TransferTransactionId.Length > 0 ? "linked" : "waiting")}: {row.LinkedReason}");
            }
        }

        foreach (var payment in (await month.Api.ListCardPaymentsAsync(ct: Ct)).Settled.Where(p => p.How == SettledHow.Prospera))
        {
            did.Add($"{said[payment.Id]} was for {string.Join(" and ", payment.Purchases.Select(p => said[p.TransactionId]).Order())}");
        }

        return [.. did.Order(StringComparer.Ordinal)];
    }
}
